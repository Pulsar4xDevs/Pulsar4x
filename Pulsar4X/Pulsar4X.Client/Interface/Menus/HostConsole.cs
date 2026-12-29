using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// The host's console for the server this client started: status, where to connect, slots and who is connected,
/// tokens (masked, show/copy), Join, the time rules, the browser UI (status, addresses, start/stop, join codes, the server's
/// recent output), Stop server. Deliberately blank of game content: it only knows the process, the
/// lobby (slot names, claimed flags) and the tokens file. Space Master (Reveal, Edit, Observe) opens in its own window (HostSmWindow) only
/// after the players approved, so this console shows nothing about the game while SM is closed.
/// </summary>
public class HostConsole : UniquePulsarGuiWindow<HostConsole>
{
    private bool _showTokens;
    private bool _confirmStop;
    private bool _confirmReveal;
    private DateTime? _smWindowOpenedFor;
    private int _stepIndex = 2;
    private int _smChoice;          // SmConsentChoice (None, Percent, All)
    private int _smPercent = 75;
    private string _smEmptyWait = "1h";
    private string? _smError;
    private string? _clockMessage;
    private HostTimeRulesDraft? _timeDraft;
    private string? _timeMessage;
    private HostWebDraft? _webDraft;
    private string? _webMessage;
    private bool _webBusy;
    private bool _followLog = true;
    private string _newcomerName = "";
    private string? _newcomerMessage;
    private bool _newcomerBusy;
    private string? _ticket;
    private string? _ticketMessage;

    private HostConsole() { }

    internal static HostConsole GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<HostConsole>(out var window)) return window;
        return _uiState.AddUniqueWindow(new HostConsole());
    }

    internal override void Display()
    {
        var session = HostingUi.Session(_uiState);

        // Auto-join runs even while the console is closed.
        if (session.AutoJoinPending && session.BuildView() is { } pendingView)
        {
            if (pendingView.Status == HostServerStatus.Running)
            {
                session.AutoJoinPending = false;
                var slot = HostConsoleModel.PickAutoJoinSlot(pendingView.Slots, session.Record?.HostFactionId);
                if (slot == null)
                {
                    session.JoinError = "Auto-join: your starting faction is not an open slot. Pick a slot below.";
                    SetActive(true);
                }
                else if (Join(session, slot))
                    return;
            }
            else if (pendingView.Status == HostServerStatus.Stopped)
                session.AutoJoinPending = false;
        }

        // The SM window opens when the console enters an SM session (and only then).
        if (session.Reveal is { Stage: SmRevealStage.Entered, EnteredAtUtc: { } enteredAt } && _smWindowOpenedFor != enteredAt)
        {
            _smWindowOpenedFor = enteredAt;
            HostSmWindow.GetInstance().Show();
        }

        if (!IsActive) return;
        var view = session.BuildView();

        ImGui.SetNextWindowSize(new Vector2(640, 0), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Host Console", ref IsActive, ImGuiWindowFlags.None);
        if (!w.Visible) return;

        if (view == null || session.Record is not { } record)
        {
            ImGui.TextUnformatted("No server is running.");
            if (session.StopStatus.Message is { } stopMessage) PlainText.Wrapped(stopMessage);
            if (ImGui.Button("Close")) IsActive = false;
            return;
        }

        DrawStatus(view, record);
        ImGui.Separator();
        DrawAddresses(view);
        ImGui.Separator();
        DrawSlots(session, view, record);
        ImGui.Separator();
        DrawNewEmpires(session, view);
        DrawClock(session, view);
        ImGui.Separator();
        DrawTimeRules(session, view);
        ImGui.Separator();
        DrawWebServer(session, view);
        ImGui.Separator();
        DrawSpaceMaster(session, view);
        ImGui.Separator();
        DrawFooter(session, view, record);
    }

    private void DrawStatus(HostConsoleView view, HostedServerRecord record)
    {
        var colour = view.Status switch
        {
            HostServerStatus.Running => new Vector4(0.4f, 1f, 0.4f, 1f),
            HostServerStatus.Starting => new Vector4(1f, 0.85f, 0.3f, 1f),
            _ => new Vector4(1f, 0.4f, 0.4f, 1f),
        };
        ImGui.TextUnformatted("Status:");
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, colour);
        ImGui.TextUnformatted(view.StatusText);
        ImGui.PopStyleColor();
        if (view.GameName != null) ImGui.TextUnformatted("Game: " + view.GameName);
        PlainText.Disabled($"Save: {System.IO.Path.GetFileName(record.SavePath)}   pid {record.Pid}   started {record.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        ImGui.TextDisabled("The server keeps running if you close the game; reopen this console from the main menu.");
        foreach (var problem in view.Problems)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(problem);
            ImGui.PopStyleColor();
        }
    }

    private static void DrawAddresses(HostConsoleView view)
    {
        DisplayHelpers.Header("WHERE TO CONNECT");
        if (ImGui.BeginTable("hostAddresses", 3, ImGuiTableFlags.SizingFixedFit))
        {
            int i = 0;
            foreach (var line in view.Addresses)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(line.Label);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(line.Endpoint);
                if (line.Note != null)
                {
                    ImGui.SameLine();
                    PlainText.Disabled("(" + line.Note + ")");
                }
                ImGui.TableNextColumn();
                if (line.Endpoint.Length > 0 && !line.Endpoint.StartsWith("(", StringComparison.Ordinal)
                    && ImGui.SmallButton("Copy##addr" + i))
                    ImGui.SetClipboardText(line.Endpoint);
                i++;
            }
            ImGui.EndTable();
        }
    }

    private void DrawSlots(HostingSession session, HostConsoleView view, HostedServerRecord record)
    {
        DisplayHelpers.Header("PLAYERS");
        ImGui.TextUnformatted($"{view.ConnectedPlayers} of {view.Slots.Count} slot(s) connected");
        ImGui.Checkbox("Show tokens", ref _showTokens);
        string inviteAddress = view.Addresses.FirstOrDefault(a => a.Label == "LAN")?.Endpoint is { } lan && !lan.StartsWith("(", StringComparison.Ordinal)
            ? lan[..lan.LastIndexOf(':')]
            : HostAddresses.JoinAddress(record.Bind);

        if (ImGui.BeginTable("hostSlots", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Faction");
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("Connected");
            ImGui.TableSetupColumn("Token");
            ImGui.TableSetupColumn("");
            ImGui.TableHeadersRow();
            foreach (var slot in view.Slots)
            {
                ImGui.PushID(slot.FactionId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.FactionId.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.IsHostFaction ? HostDisplayText.Safe(slot.Name) + " (you)" : HostDisplayText.Safe(slot.Name));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.Claimed
                    ? (string.IsNullOrEmpty(slot.PlayerName) ? "yes" : HostDisplayText.Safe(slot.PlayerName)) + (view.Web != null ? (slot.InBrowser ? " (browser)" : " (desktop)") : "")
                    : "-");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(HostTokens.Display(slot.Token, _showTokens));
                ImGui.TableNextColumn();
                if (slot.Token != null)
                {
                    if (ImGui.SmallButton("Copy token")) ImGui.SetClipboardText(slot.Token);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Give each player only their own slot's token.");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Copy invite"))
                        ImGui.SetClipboardText(HostTokens.Invite(inviteAddress, record.Port, slot.FactionId, slot.Name, slot.Token));
                    ImGui.SameLine();
                    bool webUp = view.Web?.State == Pulsar4X.Api.Net.AdminWebState.Running;
                    ImGui.BeginDisabled(!webUp);
                    if (ImGui.SmallButton("Join code")) MakeJoinCode(session, slot.FactionId);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(webUp
                            ? "A one-time code for the browser UI, copied for you: the player types it in place of the token. It works once, within 15 minutes, and never shows the token."
                            : "Start the browser UI first.");
                    ImGui.SameLine();
                    if (!view.CanJoin) ImGui.BeginDisabled();
                    if (ImGui.SmallButton(slot.Claimed ? "Rejoin" : "Join"))
                    {
                        if (Join(session, slot)) { ImGui.PopID(); ImGui.EndTable(); return; }
                    }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(slot.Claimed
                            ? "Join this slot on this computer. Its current connection is replaced."
                            : "Join this slot on this computer.");
                    if (!view.CanJoin) ImGui.EndDisabled();
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (session.JoinError != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(session.JoinError);
            ImGui.PopStyleColor();
        }
        if (_ticketMessage != null)
        {
            PlainText.Wrapped(_ticketMessage);
            if (_ticket != null)
            {
                ImGui.TextUnformatted("Join code: " + HostTokens.Display(_ticket, _showTokens));
                ImGui.SameLine();
                if (ImGui.SmallButton("Copy code")) ImGui.SetClipboardText(_ticket);
            }
        }

        // A newcomer's faction, founded by the host for a player who is not here yet; its token shows up in the list above.
        ImGui.BeginDisabled(!view.TimeControlsEnabled || _newcomerBusy);
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##newcomer", "the new faction's name", ref _newcomerName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Add newcomer faction")) AddNewcomer(session);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip("Founds a new player's faction in a free star system, further from the others the more advanced they are. Its slot and token then appear above.");
        if (_newcomerBusy) ImGui.TextDisabled("Founding the faction (this can take a while)...");
        else if (_newcomerMessage != null) PlainText.Wrapped(_newcomerMessage);
    }

    // A waiting request's chosen system (by request id), and the last answer from the server.
    private readonly System.Collections.Generic.Dictionary<string, int> _placeChoice = new();
    private string? _placeMessage;

    /// <summary>Host-only and the new-empire rules, a way to watch the game, and the requests waiting for the host to place them.</summary>
    private void DrawNewEmpires(HostingSession session, HostConsoleView view)
    {
        if (session.AdminSnapshot.NewEmpires is not { } empires) return;
        var policy = empires.Policy;
        if (policy.HostOnly)
        {
            ImGui.TextUnformatted("Host only: you play no empire. Every human faction above is a seat for players.");
            if (session.Reveal is { Stage: SmRevealStage.Idle } flow)
            {
                bool running = view.Status == HostServerStatus.Running;
                ImGui.BeginDisabled(flow.DisabledReason(running, view.SmSession, DateTime.UtcNow) != null);
                if (ImGui.Button("Watch the game (whole map)"))
                    _ = flow.RequestAsync(running, view.SmThreshold?.TimeoutSeconds ?? 60, DateTime.UtcNow, nameof(Pulsar4X.Api.SmActionKind.Observe), view.SmSession);
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip("Opens Space Master Observe: every faction and system, read-only, while the clock runs.\nIn a host-only game it needs no vote; the players see it in the SM log.");
            }
        }
        ImGui.TextUnformatted(!policy.Enabled ? "New empires: off."
            : "New empires: on, " + policy.Spawn switch
            {
                Pulsar4X.Api.NewEmpireSpawn.Premades => $"in pre-made starts (then a new home system), up to {policy.Premades} set aside",
                Pulsar4X.Api.NewEmpireSpawn.Host => $"placed by you (the game chooses after {policy.HostTimeoutSeconds} s, or when no console is open)",
                _ => "in a new home system far from the others",
            } + (policy.AllowMidGame ? ", also mid-game." : ", only before the clock first runs."));

        foreach (var pending in empires.Pending)
        {
            ImGui.PushID(pending.Id);
            int left = Math.Max(0, (int)Math.Ceiling((pending.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            ImGui.TextUnformatted($"\"{HostDisplayText.Safe(pending.Name)}\"" + (pending.PlayerName is { } who ? $" ({HostDisplayText.Safe(who)})" : "")
                + $" asks for a new empire. {left} s left.");
            var names = pending.Choices.Select(c => HostDisplayText.Safe(c.Name)).ToArray();
            int pick = _placeChoice.TryGetValue(pending.Id, out int p) ? Math.Clamp(p, 0, Math.Max(0, names.Length - 1)) : 0;
            ImGui.SetNextItemWidth(220);
            if (names.Length > 0 && ImGui.Combo("##place", ref pick, names, names.Length)) _placeChoice[pending.Id] = pick;
            ImGui.SameLine();
            if (ImGui.Button("Place here") && names.Length > 0) PlaceEmpire(session, pending.Id, pending.Choices[pick].SystemId);
            ImGui.SameLine();
            if (ImGui.Button("Let the game choose")) PlaceEmpire(session, pending.Id, null);
            ImGui.PopID();
        }
        if (_placeMessage != null) PlainText.Wrapped(_placeMessage);
        ImGui.Separator();
    }

    private void PlaceEmpire(HostingSession session, string requestId, string? systemId)
    {
        var admin = session.Admin;
        _placeMessage = "Placing the empire...";
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var r = await admin.PlaceNewEmpireAsync(requestId, systemId).ConfigureAwait(false);
            _placeMessage = r.Success ? "Placed. The new faction's slot appears above in a moment." : r.Reason ?? "The empire could not be placed.";
        });
    }

    private void MakeJoinCode(HostingSession session, int factionId)
    {
        _ticketMessage = "Asking the server for a join code...";
        _ticket = null;
        var admin = session.Admin;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var r = await admin.GetJoinTicketAsync(factionId).ConfigureAwait(false);
            if (r is { Success: true, Ticket: { } ticket })
            {
                _ticket = ticket;
                _copyNext = ticket;
                _ticketMessage = $"Join code for faction {factionId} copied. It works once, until {r.ExpiresUtc?.ToLocalTime():HH:mm}: the player picks the faction in the browser UI and types it as the token.";
            }
            else _ticketMessage = r.Reason ?? "No join code.";
        });
    }

    // The clipboard belongs to the UI thread: a code that arrived in the background is copied on the next frame.
    private string? _copyNext;

    private void AddNewcomer(HostingSession session)
    {
        string name = _newcomerName.Trim();
        if (name.Length == 0) { _newcomerMessage = "Give the new faction a name."; return; }
        _newcomerBusy = true;
        _newcomerMessage = null;
        var admin = session.Admin;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var r = await admin.AddNewcomerAsync(name).ConfigureAwait(false);
                _newcomerMessage = r.Success
                    ? $"Founded faction {r.FactionId}. Its slot and token appear in the list in a moment."
                    : r.Reason ?? "The faction could not be founded.";
                if (r.Success) _newcomerName = "";
            }
            finally { _newcomerBusy = false; }
        });
    }

    private void DrawTimeRules(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("TIME RULES");
        if (view.TimePolicy is not { } policy)
        {
            PlainText.Disabled(view.TimeControlsEnabled ? "Reading the time rules..." : "The time rules show once the admin channel is connected.");
            return;
        }
        var current = HostTimeRules.FromPolicy(policy);
        ImGui.TextUnformatted(current.DescribeMode());
        PlainText.Disabled("Event halts: " + current.Trigger switch
            {
                Pulsar4X.Api.HaltTrigger.Majority => "a majority of players",
                Pulsar4X.Api.HaltTrigger.Host => "the host's only",
                _ => "any player's",
            }
            + (current.Response == Pulsar4X.Api.HaltResponse.Slowdown ? $", slow to x{current.SlowdownFactor:0.##} for {current.SlowdownSeconds} s" : ", pause")
            + (current.GuestsMayPause ? "; other players may pause" : "; only the host pauses")
            + (current.MaxPauseMinutes is { } m ? $"; max pause {m} min" : "; no max pause"));

        if (!ImGui.TreeNode("Change the time rules##timeRules")) return;
        _timeDraft ??= HostTimeRulesDraft.From(current);
        ImGui.BeginDisabled(!view.TimeControlsEnabled);
        TimeRulesPanel.Draw(_timeDraft);
        var rules = _timeDraft.Build();
        string? problem = rules.Validate();
        ImGui.BeginDisabled(problem != null);
        if (ImGui.Button("Apply now"))
        {
            var admin = session.Admin;
            var send = rules.ToPolicy(policy);
            _timeMessage = "Applying...";
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var r = await admin.SetTimePolicyAsync(send).ConfigureAwait(false);
                _timeMessage = r.Success ? "Applied. Every player was told the new rules." : r.Reason;
                if (r.Success) await session.RefreshAdminAsync().ConfigureAwait(false);
            });
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip(problem ?? "Takes effect at once on the running server, and is saved with the game.");
        ImGui.SameLine();
        if (ImGui.Button("Reset to the server's")) { _timeDraft = HostTimeRulesDraft.From(current); _timeMessage = null; }
        ImGui.EndDisabled();
        if (problem != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(problem);
            ImGui.PopStyleColor();
        }
        if (_timeMessage != null) PlainText.Wrapped(_timeMessage);
        ImGui.TreePop();
    }

    private void DrawWebServer(HostingSession session, HostConsoleView view)
    {
        if (_copyNext is { } copy) { ImGui.SetClipboardText(copy); _copyNext = null; }
        DisplayHelpers.Header("BROWSER UI (WEB SERVER)");
        if (view.Web is not { } web)
        {
            PlainText.Disabled(view.TimeControlsEnabled ? "Reading the web server's state..." : "The web server shows once the admin channel is connected.");
            return;
        }
        var colour = web.State switch
        {
            Pulsar4X.Api.Net.AdminWebState.Running => new Vector4(0.4f, 1f, 0.4f, 1f),
            Pulsar4X.Api.Net.AdminWebState.Starting => new Vector4(1f, 0.85f, 0.3f, 1f),
            Pulsar4X.Api.Net.AdminWebState.Error => new Vector4(1f, 0.4f, 0.4f, 1f),
            _ => new Vector4(0.7f, 0.7f, 0.7f, 1f),
        };
        ImGui.TextUnformatted("Web server:");
        ImGui.SameLine();
        PlainText.Colored(colour, web.StateText);
        ImGui.SameLine();
        PlainText.Disabled($"bind {HostDisplayText.Safe(web.Settings.Bind)}, port {web.Port ?? web.Settings.Port}"
            + (web.Settings.Newcomers ? ", newcomers welcome" : ", no newcomers"));
        if (web.Error != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(HostDisplayText.Safe(web.Error));
            ImGui.PopStyleColor();
        }
        for (int i = 0; i < web.Urls.Count; i++)
        {
            var url = web.Urls[i];
            ImGui.PushID("weburl" + i);
            ImGui.TextUnformatted(url.Label + ":");
            ImGui.SameLine();
            ImGui.TextUnformatted(url.Url);
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy URL")) ImGui.SetClipboardText(url.Url);
            ImGui.SameLine();
            if (ImGui.SmallButton("Open in browser")) _webMessage = HostWebUrls.OpenInBrowser(url.Url);
            ImGui.PopID();
        }
        ImGui.TextUnformatted(web.Browsers.Count == 1 ? "1 browser connected" : $"{web.Browsers.Count} browsers connected");

        bool running = web.State == Pulsar4X.Api.Net.AdminWebState.Running;
        ImGui.BeginDisabled(!view.TimeControlsEnabled || _webBusy);
        if (!running && ImGui.Button("Start web server")) ControlWeb(session, Pulsar4X.Api.Net.AdminWebAction.Start, web.Settings);
        if (running && ImGui.Button("Stop web server")) ControlWeb(session, Pulsar4X.Api.Net.AdminWebAction.Stop, null);
        if (running && ImGui.IsItemHovered()) ImGui.SetTooltip("The game keeps running; browser players are dropped until it starts again.");
        ImGui.SameLine();
        if (running && ImGui.Button("Restart")) ControlWeb(session, Pulsar4X.Api.Net.AdminWebAction.Restart, web.Settings);
        ImGui.EndDisabled();
        if (_webBusy) { ImGui.SameLine(); ImGui.TextDisabled("Working..."); }

        if (ImGui.TreeNode("Web server settings##webSettings"))
        {
            _webDraft ??= HostWebDraft.From(web.Settings);
            WebSettingsPanel.Draw(_webDraft);
            var settings = _webDraft.TryBuild(web.Settings, out var webError);
            ImGui.BeginDisabled(settings == null || !view.TimeControlsEnabled || _webBusy);
            if (ImGui.Button(running ? "Restart with these settings" : "Start with these settings"))
                ControlWeb(session, running ? Pulsar4X.Api.Net.AdminWebAction.Restart : Pulsar4X.Api.Net.AdminWebAction.Start, settings);
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Reset to the server's##web")) _webDraft = HostWebDraft.From(web.Settings);
            if (webError != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
                PlainText.Wrapped(webError);
                ImGui.PopStyleColor();
            }
            ImGui.TreePop();
        }
        if (_webMessage != null) PlainText.Wrapped(_webMessage);

        if (ImGui.TreeNode($"Server log ({web.Log.Count} recent lines)##serverLog"))
        {
            ImGui.Checkbox("Follow the newest line", ref _followLog);
            if (ImGui.BeginChild("serverLogLines", new Vector2(0, 160), ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar))
            {
                foreach (var line in web.Log)
                {
                    string text = line.Utc.ToLocalTime().ToString("HH:mm:ss") + "  " + HostDisplayText.Safe(line.Text);
                    if (line.IsError) PlainText.Colored(new Vector4(1f, 0.4f, 0.4f, 1f), text);
                    else ImGui.TextUnformatted(text);
                }
                if (_followLog) ImGui.SetScrollHereY(1f);
            }
            ImGui.EndChild();
            ImGui.TreePop();
        }
    }

    private void ControlWeb(HostingSession session, Pulsar4X.Api.Net.AdminWebAction action, Pulsar4X.Api.Net.AdminWebSettings? settings)
    {
        _webBusy = true;
        _webMessage = null;
        var admin = session.Admin;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var r = await admin.ControlWebAsync(new Pulsar4X.Api.Net.AdminWebControlRequest(action, settings)).ConfigureAwait(false);
                _webMessage = r.Success ? null : r.Reason;
                if (r.Success) _webDraft = null;   // shows what now runs
                await session.RefreshAdminAsync().ConfigureAwait(false);
            }
            finally { _webBusy = false; }
        });
    }

    private void DrawClock(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("CLOCK");
        if (view.Clock is { } clock)
        {
            ImGui.TextUnformatted($"Game time: {clock.GameTimeUtc:yyyy-MM-dd HH:mm}   {(clock.Running ? "running" : "paused")}"
                + (clock.PausedByVote ? " (waiting for players to be ready)" : "")
                + $"   step {HostClockSteps.Describe(clock.Step)}");
        }
        else if (view.TimeControlsEnabled)
            ImGui.TextDisabled("Reading the clock...");

        var smClock = view.SmClock ?? SmClockUi.Normal;
        if (smClock.Banner != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, smClock.Held ? new Vector4(1f, 0.85f, 0.3f, 1f) : new Vector4(0.5f, 0.85f, 1f, 1f));
            PlainText.Wrapped(smClock.Banner);
            ImGui.PopStyleColor();
        }
        if (!view.TimeControlsEnabled) ImGui.BeginDisabled();
        if (ImGui.Button("Pause")) RunClock(session, new HostClockRequest(HostClockAction.Pause));
        ImGui.SameLine();
        // Reveal and Edit hold the clock: the server refuses Resume and Step (and says so); Pause and Set step still work.
        ImGui.BeginDisabled(!smClock.ResumeEnabled);
        if (ImGui.Button("Resume")) RunClock(session, new HostClockRequest(HostClockAction.Resume));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip(smClock.ResumeReason ?? "Starts the clock, and overrides waiting for players to be ready.");
        ImGui.SameLine();
        ImGui.BeginDisabled(!smClock.StepEnabled);
        if (ImGui.Button("Step once")) RunClock(session, new HostClockRequest(HostClockAction.StepOnce));
        ImGui.EndDisabled();
        if (!smClock.StepEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) PlainText.Tooltip(smClock.ResumeReason);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        var labels = new string[HostClockSteps.Options.Length];
        for (int i = 0; i < labels.Length; i++) labels[i] = HostClockSteps.Options[i].Label;
        ImGui.Combo("##step", ref _stepIndex, labels, labels.Length);
        ImGui.SameLine();
        if (ImGui.Button("Set step"))
            RunClock(session, new HostClockRequest(HostClockAction.SetStep, HostClockSteps.Options[_stepIndex].Step));
        if (!view.TimeControlsEnabled) ImGui.EndDisabled();

        if (view.TimeControlsReason != null)
            PlainText.Disabled(view.TimeControlsReason);
        if (_clockMessage != null) PlainText.Wrapped(_clockMessage);
    }

    private void RunClock(HostingSession session, HostClockRequest request)
    {
        _clockMessage = null;
        var admin = session.Admin;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var result = await admin.ControlClockAsync(request).ConfigureAwait(false);
            _clockMessage = result.Success ? null : result.Reason;
        });
    }

    private void DrawSpaceMaster(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("SPACE MASTER");
        if (view.SmThreshold is { } threshold)
            ImGui.TextUnformatted($"Consent needed: {threshold.Describe()}   (vote lasts {threshold.TimeoutSeconds} s; empty-server wait {threshold.DescribeWait()}; no answer, or leaving before voting, counts as no; a yes stays yes)");
        else
            ImGui.TextDisabled("Consent threshold: not read yet.");

        // Change the threshold (applies to the next vote, and is announced to the players and logged).
        ImGui.BeginDisabled(!view.TimeControlsEnabled);
        string[] choices = { "No vote", "Percent of players", "Every player" };
        ImGui.SetNextItemWidth(170);
        ImGui.Combo("##smchoice", ref _smChoice, choices, choices.Length);
        if (_smChoice == (int)SmConsentChoice.Percent)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            ImGui.InputInt("%##smpercent", ref _smPercent);
        }
        ImGui.SetNextItemWidth(80);
        ImGui.InputText("Empty-server wait##smwait", ref _smEmptyWait, 32);
        ImGui.SameLine();
        if (ImGui.Button("Apply##sm"))
        {
            if (!HostSettings.TryParseEmptyWait(_smEmptyWait, out int wait) || wait < 0 || wait > HostSettings.MaxEmptyServerWaitSeconds)
                _smError = "The empty-server SM wait must be 0, a number of seconds, or a duration such as 1h, 30m or 5s (up to 7 days).";
            else
            {
                var t = _smChoice switch
                {
                    (int)SmConsentChoice.Percent => new SmConsentThreshold(SmConsentThresholdKind.Percent, _smPercent, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                    (int)SmConsentChoice.All => new SmConsentThreshold(SmConsentThresholdKind.All, 0, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                    _ => new SmConsentThreshold(SmConsentThresholdKind.None, 0, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                };
                _smError = t.Kind == SmConsentThresholdKind.Percent && t.Percent is < 1 or > 100
                    ? "The percentage must be between 1 and 100."
                    : null;
                if (_smError == null)
                {
                    var admin = session.Admin;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var r = await admin.SetSmConsentThresholdAsync(t).ConfigureAwait(false);
                        _smError = r.Success ? null : r.Reason;
                    });
                }
            }
        }
        ImGui.EndDisabled();
        if (_smError != null) PlainText.Wrapped(_smError);

        DrawReveal(session, view);

        var log = view.SmLog;
        if (log is { Count: > 0 } && ImGui.TreeNode($"SM log ({log.Count})##smlog"))
        {
            DrawSmLog(log);
            ImGui.TreePop();
        }
        else if (log is not { Count: > 0 })
            ImGui.TextDisabled("SM log: nothing yet. Every request, vote and entry is logged here and shown to all players (who and what kind of action only). The console also reads it from the admin channel.");
    }

    /// <summary>Who plus action kind, newest first. Never names or places: the server's log carries neither.</summary>
    internal static void DrawSmLog(System.Collections.Generic.IReadOnlyList<SmLogEntry> log)
    {
        if (!ImGui.BeginTable("smLogTable", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn("Time");
        ImGui.TableSetupColumn("Who");
        ImGui.TableSetupColumn("Action");
        ImGui.TableHeadersRow();
        for (int i = log.Count - 1; i >= 0; i--)
        {
            var e = log[i];
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Utc.ToLocalTime().ToString("HH:mm:ss"));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Who);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.ActionKind);
        }
        ImGui.EndTable();
    }

    private void DrawReveal(HostingSession session, HostConsoleView view)
    {
        var flow = session.Reveal;
        if (flow == null) return;
        ImGui.Spacing();
        bool serverRunning = view.Status == HostServerStatus.Running;
        string? why = flow.DisabledReason(serverRunning, view.SmSession, DateTime.UtcNow);
        bool idle = flow.Stage == SmRevealStage.Idle;
        ImGui.TextUnformatted("Open a Space Master session (the players are asked first):");
        foreach (var (kind, label, summary) in SmSessionRules.Kinds)
        {
            ImGui.BeginDisabled(why != null);
            if (ImGui.Button(label + "...##smkind" + (int)kind))
            {
                int timeout = view.SmThreshold?.TimeoutSeconds ?? 60;
                _ = flow.RequestAsync(serverRunning, timeout, DateTime.UtcNow, kind.ToString(), view.SmSession);
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) PlainText.Tooltip(summary);
            ImGui.SameLine();
        }
        ImGui.NewLine();
        if (why != null && idle)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.3f, 1f));
            PlainText.Wrapped("Space Master is not available right now. " + why);
            ImGui.PopStyleColor();
        }

        var activeKind = SmSessionRules.Label(flow.Kind);
        switch (flow.Stage)
        {
            case SmRevealStage.WaitingForPlayers:
                var waitLeft = flow.VoteEndsUtc is { } waitEnd ? Math.Max(0, (int)Math.Ceiling((waitEnd.ToUniversalTime() - DateTime.UtcNow).TotalSeconds)) : 0;
                var until = flow.VoteEndsUtc?.ToLocalTime();
                ImGui.TextUnformatted(until != null
                    ? $"{activeKind}: waiting for players until {until:HH:mm} ({waitLeft} s left). The request passes if nobody connects."
                    : $"{activeKind}: waiting for players. The request passes if nobody connects.");
                ImGui.SameLine();
                if (ImGui.SmallButton("Cancel request")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.Requesting:
                var left = flow.VoteEndsUtc is { } end ? Math.Max(0, (int)Math.Ceiling((end.ToUniversalTime() - DateTime.UtcNow).TotalSeconds)) : 0;
                // While pending, tallies are hidden: show "N of M have answered", not yes/no counts.
                string answered = flow.CurrentVote is { } vote ? SmPromptModel.AnsweredLine(vote) + ". " : "";
                ImGui.TextUnformatted($"{activeKind}: {answered}waiting for the players' votes... {left} s");
                ImGui.SameLine();
                if (ImGui.SmallButton("Cancel request")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.AwaitingConfirm:
                PlainText.Wrapped(SmSessionRules.HoldsClock(flow.Kind)
                    ? $"{activeKind} approved. Opening it pauses the game for everyone until you leave, shows every faction's information in a separate window, and is logged for everyone."
                    : $"{activeKind} approved. The game keeps running. It shows every faction's information (read-only) in a separate window, and is logged for everyone.");
                if (flow.CurrentVote is { } decided && !decided.TalliesHidden
                    && decided.State is Pulsar4X.Api.SmVoteState.Approved or Pulsar4X.Api.SmVoteState.ApprovedEmptyServer
                    && SmPromptModel.Result(decided) is { } tallies)
                    ImGui.TextUnformatted(tallies);
                if (flow.EnterRetryable)
                {
                    PlainText.Wrapped(flow.Message ?? SmRevealFlow.EnterDidNotStopInTime);
                    if (ImGui.Button("Retry")) _ = flow.ConfirmAsync();
                }
                else if (ImGui.Button("Open SM window")) _ = flow.ConfirmAsync();
                ImGui.SameLine();
                if (ImGui.Button("Not now")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.Entered:
                ImGui.TextUnformatted($"In an SM session ({activeKind}).");
                ImGui.SameLine();
                if (ImGui.Button("Show SM window")) HostSmWindow.GetInstance().Show();
                ImGui.SameLine();
                if (ImGui.Button("Leave SM")) _ = flow.LeaveAsync();
                break;
        }
        if (flow.Message != null && flow.Stage == SmRevealStage.Idle) PlainText.Wrapped(flow.Message);
    }

    private void DrawFooter(HostingSession session, HostConsoleView view, HostedServerRecord record)
    {
        var stop = session.StopStatus;
        if (stop.InProgress)
        {
            ImGui.TextUnformatted(stop.Message);
            return;
        }
        if (view.Status == HostServerStatus.Stopped)
        {
            if (ImGui.Button("Dismiss")) { session.Dismiss(); IsActive = false; }
            ImGui.SameLine();
        }
        else if (!_confirmStop)
        {
            if (!view.CanStop) ImGui.BeginDisabled();
            if (ImGui.Button("Stop Server...")) _confirmStop = true;
            if (!view.CanStop) ImGui.EndDisabled();
            ImGui.SameLine();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.3f, 1f));
            PlainText.Wrapped(HostStopPlan.Warning(session.Admin.IsSupported, System.IO.Path.GetFileName(record.SavePath), force: false, windows: OperatingSystem.IsWindows()));
            ImGui.PopStyleColor();
            if (ImGui.Button("Stop Server")) { session.BeginStop(); _confirmStop = false; }
            ImGui.SameLine();
            if (ImGui.Button("Keep Running")) _confirmStop = false;
            ImGui.SameLine();
        }
        if (ImGui.Button("Close")) IsActive = false;
        if (stop.Phase == HostStopPhase.Failed)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(stop.Message);
            ImGui.PopStyleColor();
            if (stop.CanForce && ImGui.Button("Stop without saving")) session.BeginStop(force: true);
        }
    }

    /// <summary>Joins <paramref name="slot"/> through the normal multiplayer path on this computer's address. True when
    /// the game UI came up (every window, this one included, was reset by the join).</summary>
    private bool Join(HostingSession session, HostConsoleSlot slot)
    {
        session.JoinError = null;
        if (_uiState.Lifecycle == null || session.Record is not { } record || slot.Token == null) return false;
        var result = _uiState.Lifecycle.JoinServer(new JoinServerRequest(
            HostAddresses.JoinAddress(record.Bind), record.Port, slot.FactionId, slot.Token,
            string.IsNullOrWhiteSpace(record.PlayerName) ? "Host" : record.PlayerName));
        if (!result.Success || result.Activation == null)
        {
            session.JoinError = result.Error ?? "Could not join.";
            SetActive(true);
            return false;
        }
        _uiState.ActivateGameUI(result.Activation);
        return true;
    }
}
