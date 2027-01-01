using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// A light monitor for a server found running on this computer that the Host Console cannot attach to (no admin channel,
/// such as a <c>--web-demo</c>): it reads the server's own public endpoints in the background, <c>/api/admin/status</c> and
/// <c>/api/lobby</c> on the browser UI's port, else the TCP lobby on the game port, and shows the clock, the players and
/// the process. It never joins a faction.
/// </summary>
public class RunningServerWindow : UniquePulsarGuiWindow<RunningServerWindow>
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private RunningServer? _server;
    private CancellationTokenSource? _poll;
    private readonly object _gate = new();
    private MonitorReading _reading = MonitorReading.None;

    private RunningServerWindow() { }

    internal static RunningServerWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<RunningServerWindow>(out var window)) return window;
        return _uiState.AddUniqueWindow(new RunningServerWindow());
    }

    /// <summary>What the last poll read. Fields are null when that source did not answer.</summary>
    private sealed record MonitorReading(DateTime? AtUtc, bool Alive, string? Source, string? GameName, DateTime? GameDate, bool? ClockRunning,
        bool? Paused, IReadOnlyList<string> Players, IReadOnlyList<LobbySlot> Slots, bool WebAnswers, string? Problem)
    {
        public static readonly MonitorReading None = new(null, true, null, null, null, null, null, Array.Empty<string>(), Array.Empty<LobbySlot>(), false, null);
    }

    internal void Open(RunningServer server)
    {
        _poll?.Cancel();
        _server = server;
        lock (_gate) _reading = MonitorReading.None;
        var cts = new CancellationTokenSource();
        _poll = cts;
        var lobbyProbe = _uiState.Lifecycle;
        _ = Task.Run(() => PollLoop(server.Record, lobbyProbe, cts.Token));
        SetActive(true);
    }

    private async Task PollLoop(ServerDiscoveryRecord r, IGameLifecycle? lifecycle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            MonitorReading reading;
            try { reading = await Read(r, lifecycle).ConfigureAwait(false); }
            catch (Exception e) { reading = MonitorReading.None with { AtUtc = DateTime.UtcNow, Problem = e.Message }; }
            lock (_gate) _reading = reading;
            if (!reading.Alive) return;
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
            catch (TaskCanceledException) { return; }
        }
    }

    private static async Task<MonitorReading> Read(ServerDiscoveryRecord r, IGameLifecycle? lifecycle)
    {
        var record = RunningServerControl.ToHostedRecord(r);
        bool alive = ServerProcessManager.IsRunning(record);
        if (!alive) return MonitorReading.None with { AtUtc = DateTime.UtcNow, Alive = false };

        string? gameName = null, source = null;
        DateTime? date = null;
        bool? running = null, paused = null;
        var players = new List<string>();
        var slots = new List<LobbySlot>();
        bool web = false;

        if (r.WebPort is > 0 and var webPort)
        {
            string host = ServerDiscovery.LocalHost(r.WebBind ?? "127.0.0.1");
            string root = $"http://{(host == "localhost" ? "127.0.0.1" : host)}:{webPort}";
            if (await GetJson(root + "/api/admin/status").ConfigureAwait(false) is { } status)
            {
                web = true;
                source = "/api/admin/status";
                var s = status.RootElement;
                gameName = Str(s, "GameName");
                if (s.TryGetProperty("GameDate", out var gd) && gd.TryGetDateTime(out var d)) date = d;
                if (s.TryGetProperty("IsRunning", out var ir) && ir.ValueKind is JsonValueKind.True or JsonValueKind.False) running = ir.GetBoolean();
                if (s.TryGetProperty("Pause", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("IsPaused", out var ip)
                    && ip.ValueKind is JsonValueKind.True or JsonValueKind.False) paused = ip.GetBoolean();
                if (s.TryGetProperty("Seats", out var seats) && seats.ValueKind == JsonValueKind.Array)
                    foreach (var seat in seats.EnumerateArray())
                        if (Str(seat, "Status") != "free")   // an empty seat
                            players.Add($"{Str(seat, "PlayerName") ?? "?"} — {Str(seat, "FactionName") ?? "?"} ({Str(seat, "Client") ?? "?"}, {Str(seat, "Status") ?? "?"})");
                status.Dispose();
            }
            if (await GetJson(root + "/api/lobby").ConfigureAwait(false) is { } lobby)
            {
                web = true;
                source ??= "/api/lobby";
                gameName ??= Str(lobby.RootElement, "GameName");
                slots.AddRange(Slots(lobby.RootElement));
                lobby.Dispose();
            }
        }
        if (!web && r.GamePort > 0 && lifecycle != null)
        {
            try
            {
                var lobby = await lifecycle.GetLobbyAsync(HostAddresses.JoinAddress(r.Bind), r.GamePort).ConfigureAwait(false);
                if (lobby != null)
                {
                    source = "game port lobby";
                    gameName = lobby.GameName;
                    slots.AddRange(lobby.Slots);
                }
            }
            catch (Exception) { }
        }
        string? problem = source == null
            ? (r.WebPort is > 0 ? "The browser UI does not answer." : r.GamePort > 0 ? "The game port does not answer." : null)
            : null;
        return new MonitorReading(DateTime.UtcNow, true, source, gameName, date, running, paused, players, slots, web, problem);
    }

    private static async Task<JsonDocument?> GetJson(string url)
    {
        try
        {
            using var response = await Http.GetAsync(url).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            return await JsonDocument.ParseAsync(body).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or System.IO.IOException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<LobbySlot> Slots(JsonElement lobby)
    {
        if (!lobby.TryGetProperty("Slots", out var slots) || slots.ValueKind != JsonValueKind.Array) yield break;
        foreach (var s in slots.EnumerateArray())
        {
            int id = s.TryGetProperty("FactionId", out var f) && f.TryGetInt32(out var fid) ? fid : 0;
            bool claimed = s.TryGetProperty("Claimed", out var c) && c.ValueKind == JsonValueKind.True;
            yield return new LobbySlot(id, Str(s, "Name") ?? "?", claimed, Str(s, "PlayerName"));
        }
    }

    internal override void Display()
    {
        if (!IsActive)
        {
            if (_poll != null) { _poll.Cancel(); _poll = null; }
            return;
        }
        if (_server is not { } server) { IsActive = false; return; }
        var r = server.Record;
        MonitorReading reading;
        lock (_gate) reading = _reading;

        var viewport = new Vector2(_uiState.ViewPort.Size.Width, _uiState.ViewPort.Size.Height);
        ImGui.SetNextWindowPos(viewport / 2f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(560f, 0f), ImGuiCond.Appearing);
        using var w = Window.Scope("Running server###running-server-monitor", ref IsActive, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize);
        if (!w.Visible) return;
        Kit.PushBody();

        ImGui.TextUnformatted(r.DisplayName + (r.WebDemo ? "  (web demo)" : ""));
        ImGui.TextUnformatted(r.Address);
        if (RunningServerText.BuildWarning(r.Version, AssemblyInfo.GetDisplayVersion(), server.RebuiltSinceStart) is { } warning)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Kit.Warning);
            ImGui.TextUnformatted(warning);
            ImGui.PopStyleColor();
        }
        ImGui.Separator();

        if (!reading.Alive)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Kit.Danger);
            ImGui.TextUnformatted("The server is no longer running.");
            ImGui.PopStyleColor();
        }
        else if (reading.AtUtc == null)
            ImGui.TextUnformatted("Reading the server...");
        else if (reading.Source == null)
        {
            ImGui.PushTextWrapPos(540f);
            ImGui.TextUnformatted((reading.Problem ?? "Nothing to read.") + " Monitoring needs the browser UI (--web-port) or the admin channel (--admin-file); "
                + "the process is shown below.");
            ImGui.PopTextWrapPos();
        }
        else
        {
            ImGui.TextUnformatted("Alive, up " + RunningServerText.Uptime(DateTime.UtcNow - (r.ProcessStartUtc ?? r.StartedUtc)));
            if (reading.GameName != null) ImGui.TextUnformatted("Game: " + reading.GameName);
            if (reading.GameDate is { } date) ImGui.TextUnformatted("Game date: " + date.ToString("yyyy-MM-dd HH:mm:ss"));
            if (reading.Paused is { } paused || reading.ClockRunning != null)
                ImGui.TextUnformatted("Clock: " + (reading.Paused == true ? "paused" : reading.ClockRunning == true ? "running" : "stopped"));
            ImGui.TextUnformatted("Browser UI: " + (r.WebUrl == null ? "not served" : reading.WebAnswers ? "answering at " + r.WebUrl : "not answering"));
            if (reading.Players.Count > 0)
            {
                ImGui.TextUnformatted($"Connected players ({reading.Players.Count}):");
                foreach (var p in reading.Players)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextUnformatted(p);
                }
            }
            else if (reading.Slots.Count > 0)
            {
                ImGui.TextUnformatted("Slots:");
                foreach (var s in reading.Slots)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextUnformatted($"{s.Name}: {(s.Claimed ? "taken" + (s.PlayerName != null ? " by " + s.PlayerName : "") : "open")}");
                }
            }
            else ImGui.TextUnformatted("No players connected.");
            Kit.Small($"Read from {reading.Source}, {(int)(DateTime.UtcNow - reading.AtUtc.Value).TotalSeconds} s ago");
        }

        ImGui.Separator();
        Kit.Small($"pid {r.Pid}  ·  build {r.Version ?? "unknown"}{(r.FromProcessScan ? "  ·  found by its command line" : "")}");
        ImGui.PushTextWrapPos(540f);
        Kit.Small("Program: " + (r.ViaDotnet ? (r.ExecutablePath ?? "dotnet") + " " + r.EntryAssembly : r.ExecutablePath ?? "?"));
        Kit.Small("Arguments: " + (r.Args.Count == 0 ? "(none)" : string.Join(" ", r.Args)));
        if (r.WorkingDirectory != null) Kit.Small("Folder: " + r.WorkingDirectory);
        ImGui.PopTextWrapPos();

        if (r.WebUrl != null)
        {
            if (Kit.Button("Open in browser##rsm-open", Kit.Tone.Secondary, Kit.Glyph.Globe)) RunningServerControl.OpenInBrowser(r.WebUrl);
            ImGui.SameLine();
        }
        if (Kit.Button("Close##rsm-close", Kit.Tone.Ghost)) IsActive = false;
        Kit.PopFont();
    }
}
