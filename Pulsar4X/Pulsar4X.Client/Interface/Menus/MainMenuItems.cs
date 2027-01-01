using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Feedback;
using Pulsar4X.Client.Interface.Menus;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The main menu, in two forms. With no game loaded it is the title screen: a starfield with a pulsar turning on the
    /// right, the name, and a column of choices led by Continue (the latest save, named, with how long ago it was saved).
    /// In a game (Esc, or the strip's menu button) it is a card over the dimmed game, led by Resume, with when the game was
    /// last saved beside Save, and Exit asking a second click. See docs/design/ui-main-menu.md.
    /// </summary>
    public class MainMenuItems : UniquePulsarGuiWindow<MainMenuItems>
    {
        string _quickstartError = "";

        /// <summary>The newest save, read at most every two seconds rather than every frame.</summary>
        (string Name, DateTime Written)? _latest;
        double _latestReadAt = -10;

        /// <summary>Cached user-space faction profiles and the currently selected / last-played profile.</summary>
        List<FactionProfileSummary> _profiles = new();
        FactionProfileSummary? _activeProfile;
        bool _explicitNoProfile;
        double _profilesReadAt = -10;
        Vector2 _quickstartPopupPos;

        /// <summary>Frame of the first Exit click in a game; a second click within a few seconds quits.</summary>
        double _exitArmedAt = -10;

        const float ColumnWidth = 460f;

        private MainMenuItems()
        {
            _flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse;
        }

        internal static MainMenuItems GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<MainMenuItems>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new MainMenuItems());
        }

        internal override void Display()
        {
            if (!IsActive)
            {
                _exitArmedAt = -10;
                return;
            }

            // A hosted server an earlier run left going: say so once, and offer reattach / stop / leave it.
            if (_uiState.GameSettings.ShowMultiplayer && Hosting.HostingUi.TakeStartupExisting(_uiState) is { } existingServer)
                ExistingServerWindow.GetInstance().Show(existingServer, ExistingServerWindow.StartupMessage(existingServer));

            // A dialog opened from here (a failed load reopens both) is drawn alone; the menu shows again once it closes.
            if (LoadGame.GetInstance().GetActive())
                return;

            ReadLatestSave();
            ReadProfiles();
            var work = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(work.Pos);
            ImGui.SetNextWindowSize(work.Size);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            using (var w = Window.Scope("###main-menu", ref IsActive, _flags))
            {
                ImGui.PopStyleVar(2);
                if (!w.Visible) return;
                if (ImGui.IsWindowAppearing())
                    ImGui.SetWindowFocus();
                Kit.PushBody();
                if (_uiState.IsGameLoaded)
                    InGame(work.Pos, work.Size);
                else
                    TitleScreen(work.Pos, work.Size);
                Kit.PopFont();
            }
        }

        // ---- Title screen -----------------------------------------------------------------------------------------------

        private void TitleScreen(Vector2 origin, Vector2 size)
        {
            var dl = ImGui.GetWindowDrawList();
            float t = (float)ImGui.GetTime();
            Backdrop(dl, origin, size, t);

            // The pulsar, right of centre, behind nothing.
            Pulsar(dl, origin + new Vector2(size.X * 0.68f, size.Y * 0.46f), MathF.Min(size.X, size.Y) * 0.42f, t);

            // The column of choices, left, centred top to bottom.
            float x = origin.X + MathF.Max(64, size.X * 0.09f);
            bool multiplayer = _uiState.GameSettings.ShowMultiplayer;
            bool hasServer = multiplayer && Hosting.HostingUi.HasServer(_uiState);
            float columnHeight = 560 + (multiplayer ? 2 * (RowHeight + 6) : 0) + (hasServer ? RowHeight + 6 : 0);
            float y = origin.Y + MathF.Max(48, (size.Y - columnHeight) * 0.5f);

            Wordmark(dl, new Vector2(x, y), 72f);
            y += 86;
            Kit.TextAt(new Vector2(x + 4, y), "Build a company, then an empire, across real orbits.", Kit.Muted, Kit.TitlePx);
            y += 48;

            // Servers already running on this computer (one started by hand, perhaps an old build): a card each, right of the column.
            if (multiplayer)
                RunningServerCards(origin, size, new Vector2(x + ColumnWidth + 48, y));

            // Continue: the one most players want, as a large card naming the save.
            if (_latest is { } latest)
            {
                if (HeroRow("menu-continue", new Vector2(x, y), Kit.Glyph.Play, "Continue", $"{latest.Name}  ·  saved {Ago(latest.Written)}"))
                {
                    var load = LoadGame.GetInstance();
                    load.LoadLatest(onShown: () => SetActive(false), onFailed: () => load.SetActive(true));
                }
                y += 84 + 14;
            }

            if (Row("menu-new", new Vector2(x, y), Kit.Glyph.Plus, "New game", "Choose the scenario, your company and the galaxy", _latest == null)
                || _uiState.debugnewgame)
            {
                _quickstartError = "";
                NewGameMenu.GetInstance().SetActive(true);
                IsActive = false;
            }
            y += RowHeight + 6;
            QuickstartSplitRow(new Vector2(x, y));
            DrawQuickstartProfilePopup();
            y += RowHeight + 6;
            if (Row("menu-load", new Vector2(x, y), Kit.Glyph.Box, "Load game", _latest == null ? "No saves yet" : "Pick any save", enabled: _latest != null))
            {
                LoadGame.GetInstance().ToggleActive();
                SetActive(false);
            }
            y += RowHeight + 6;

            // Multiplayer: host a save as a server, join someone else's, or get back to the server this client started.
            if (multiplayer)
            {
                if (Row("menu-host-save", new Vector2(x, y), Kit.Glyph.Globe, "Host a save", "Start a multiplayer server on a save"))
                {
                    HostSaveWindow.GetInstance().Open();
                    SetActive(false);
                }
                y += RowHeight + 6;
                if (Row("menu-join", new Vector2(x, y), Kit.Glyph.Person, "Join server", "Join a multiplayer game on another machine"))
                {
                    JoinServer.GetInstance().ToggleActive();
                    SetActive(false);
                }
                y += RowHeight + 6;
            }
            if (hasServer)
            {
                if (Row("menu-host-console", new Vector2(x, y), Kit.Glyph.Globe, "Host console", "The multiplayer server this client started"))
                {
                    // The server this client started, even from an earlier run (it outlives the client).
                    if (Hosting.HostingUi.EnsureAttached(_uiState))
                    {
                        HostConsole.GetInstance().SetActive(true);
                        SetActive(false);
                    }
                }
                y += RowHeight + 6;
            }
            y += 16;

            if (_quickstartError.Length > 0)
            {
                Kit.TextFit(new Vector2(x, y - 14), _quickstartError, ColumnWidth, Kit.Danger, Kit.SmallPx);
                y += 10;
            }

            // The quiet links: feedback, the community, quit.
            float lx = x;
            if (Link("menu-feedback", new Vector2(lx, y), Kit.Glyph.Chat, "Send feedback", "F8", out float w1))
            {
                FeedbackWindow.GetInstance().RequestOpenInGame();
                SetActive(false);
            }
            lx += w1 + 8;
            // Settings before a game exists too, so options such as Experimental > Multiplayer can be switched on from here.
            if (Link("menu-settings", new Vector2(lx, y), Kit.Glyph.Gear, "Settings", "", out float wSettings))
            {
                SettingsWindow.GetInstance().OpenFromTitle();
                SetActive(false);
            }
            lx += wSettings + 8;
            if (Link("menu-discord", new Vector2(lx, y), Kit.Glyph.Person, "Discord", "", out float w2))
                OpenDiscord();
            lx += w2 + 8;
            if (Link("menu-exit", new Vector2(lx, y), Kit.Glyph.Cross, "Exit", "", out _))
                Exit();

            string version = "Version " + AssemblyInfo.GetDisplayVersion();
            Kit.TextAt(origin + new Vector2(size.X - Kit.Measure(version, Kit.SmallPx).X - 24, size.Y - 30), version, Kit.Faint, Kit.SmallPx);
        }

        // ---- Running servers ------------------------------------------------------------------------------------------------

        /// <summary>The card asking to confirm a Stop or Restart: its pid and which.</summary>
        (int Pid, bool Restart)? _serverConfirm;

        /// <summary>The server this client hosted, started again by a card's Restart: adopted on the UI thread.</summary>
        volatile Hosting.HostedServerRecord? _adoptRestarted;

        const float ServerCardWidth = 440f;

        /// <summary>
        /// A card for each Pulsar4X server running on this computer (found by <see cref="Hosting.RunningServerScan"/>, rescanned every
        /// few seconds in the background): its name, address, uptime, pid and a warning when it is not this client's build, with
        /// Monitor, Open in browser, Stop and Restart. Drawn from <paramref name="pos"/> down, in the room right of the menu column.
        /// </summary>
        private void RunningServerCards(Vector2 origin, Vector2 size, Vector2 pos)
        {
            var list = Hosting.HostingUi.RunningServers;
            list.RefreshIfDue();
            if (_adoptRestarted is { } adopt)
            {
                _adoptRestarted = null;
                Hosting.HostingUi.Session(_uiState).Adopt(adopt);
            }
            var servers = list.Servers;
            if (servers.Count == 0) return;

            float width = MathF.Min(ServerCardWidth, origin.X + size.X - pos.X - 32);
            if (width < 300) return;   // no room beside the column (a very narrow window)
            var session = Hosting.HostingUi.Session(_uiState);
            string clientVersion = AssemblyInfo.GetDisplayVersion();
            float y = pos.Y;
            float bottom = origin.Y + size.Y - 48;
            Kit.TextAt(new Vector2(pos.X + 4, y), servers.Count == 1 ? "RUNNING ON THIS COMPUTER" : $"RUNNING ON THIS COMPUTER ({servers.Count})", Kit.Faint, Kit.SmallPx);
            y += 22;
            int shown = 0;
            foreach (var server in servers)
            {
                float h = ServerCardHeight(server, session, list, clientVersion);
                if (y + h > bottom && shown > 0)
                {
                    Kit.TextAt(new Vector2(pos.X + 4, y), $"and {servers.Count - shown} more", Kit.Faint, Kit.SmallPx);
                    break;
                }
                ServerCard(server, new Vector2(pos.X, y), width, h, session, list, clientVersion);
                y += h + 10;
                shown++;
            }
        }

        /// <summary>The card's build warning. None yet for a server found by its process in its first 30 s: a new build writes
        /// its discovery file only once it has loaded the game.</summary>
        private static string? ServerWarning(Hosting.RunningServer server, string clientVersion)
            => server.Record.FromProcessScan && DateTime.UtcNow - (server.Record.ProcessStartUtc ?? server.Record.StartedUtc) < TimeSpan.FromSeconds(30)
                ? null
                : Hosting.RunningServerText.BuildWarning(server.Record.Version, clientVersion, server.RebuiltSinceStart);

        /// <summary>The card's status line: this client's own Stop in progress, or the card's Stop / Restart.</summary>
        private static (string Text, bool Failed)? ServerCardStatus(Hosting.RunningServer server, Hosting.HostingSession session, Hosting.RunningServerList list)
        {
            if (session.Record?.Pid == server.Record.Pid && session.StopStatus is { Phase: not Hosting.HostStopPhase.Idle } stop)
                return (stop.Message ?? "", stop.Phase == Hosting.HostStopPhase.Failed);
            if (list.ActionFor(server.Record.Pid) is { } action)
                return (action.Message, action.Failed);
            return null;
        }

        private float ServerCardHeight(Hosting.RunningServer server, Hosting.HostingSession session, Hosting.RunningServerList list, string clientVersion)
            => 76 + (ServerWarning(server, clientVersion) != null ? 20 : 0) + (ServerCardStatus(server, session, list) != null ? 20 : 0)
               + (_serverConfirm?.Pid == server.Record.Pid ? 20 : 0) + 40;

        private void ServerCard(Hosting.RunningServer server, Vector2 pos, float width, float height, Hosting.HostingSession session,
            Hosting.RunningServerList list, string clientVersion)
        {
            var r = server.Record;
            var dl = ImGui.GetWindowDrawList();
            var max = pos + new Vector2(width, height);
            string? warning = ServerWarning(server, clientVersion);
            bool own = session.Record?.Pid == r.Pid;
            var status = ServerCardStatus(server, session, list);
            bool busy = list.ActionFor(r.Pid) is { InProgress: true } || own && session.StopStatus.InProgress;

            dl.AddRectFilled(pos, max, Kit.U32(Kit.Alpha(Kit.Surface, 0.88f)), 12f);
            dl.AddRect(pos, max, Kit.U32(warning != null ? Kit.Alpha(Kit.Warning, 0.55f) : Kit.Line), 12f, ImDrawFlags.None, 1f);
            var tile = pos + new Vector2(12, 12);
            dl.AddRectFilled(tile, tile + new Vector2(32), Kit.U32(Kit.Alpha(Kit.Teal, 0.18f)), 9f);
            Kit.DrawGlyph(dl, Kit.Glyph.Globe, tile + new Vector2(16), 15, Kit.U32(Kit.Teal));

            // The name, and tags after it: web demo, this client's own server.
            float textX = pos.X + 58, room = width - 58 - 14;
            var tags = new List<string>();
            if (r.WebDemo) tags.Add("WEB DEMO");
            if (own) tags.Add("HOSTED HERE");
            float tagsW = tags.Sum(t => Kit.Measure(t, 10.5f).X + 14 + 6);
            string name = r.DisplayName;
            float nameW = MathF.Min(Kit.Measure(name, Kit.BodyPx + 2).X, room - tagsW);
            Kit.TextFit(new Vector2(textX, pos.Y + 9), name, nameW, Kit.Text, Kit.BodyPx + 2);
            float tx = textX + nameW + 8;
            foreach (var tag in tags)
            {
                var ts = Kit.Measure(tag, 10.5f);
                var tmin = new Vector2(tx, pos.Y + 12);
                dl.AddRectFilled(tmin, tmin + new Vector2(ts.X + 12, 17), Kit.U32(Kit.Alpha(Kit.Accent, 0.16f)), 8f);
                Kit.TextAt(tmin + new Vector2(6, (17 - ts.Y) * 0.5f), tag, Kit.Accent, 10.5f);
                tx += ts.X + 12 + 6;
            }
            Kit.TextFit(new Vector2(textX, pos.Y + 32), r.Address, room, Kit.Muted, Kit.SmallPx);
            string uptime = Hosting.RunningServerText.Uptime(DateTime.UtcNow - (r.ProcessStartUtc ?? r.StartedUtc));
            // "1.0.0+77287ba6d": the commit cut to nine characters, as git shows it.
            string build = r.Version is { } v ? "build " + (v.IndexOf('+') is var plus and >= 0 && v.Length > plus + 10 ? v[..(plus + 10)] : v) : "build unknown";
            Kit.TextFit(new Vector2(textX, pos.Y + 52), $"up {uptime}  ·  pid {r.Pid}  ·  {build}", room, Kit.Faint, Kit.SmallPx);
            float y = pos.Y + 76;
            if (warning != null)
            {
                Kit.DrawGlyph(dl, Kit.Glyph.Warning, new Vector2(pos.X + 20, y + 7), 12, Kit.U32(Kit.Warning));
                Kit.TextFit(new Vector2(pos.X + 34, y), warning, width - 34 - 14, Kit.Warning, Kit.SmallPx);
                y += 20;
            }
            if (status is { } st)
            {
                Kit.TextFit(new Vector2(pos.X + 14, y), st.Text, width - 28, st.Failed ? Kit.Danger : Kit.Muted, Kit.SmallPx);
                y += 20;
            }

            ImGui.SetCursorScreenPos(new Vector2(pos.X + 12, y + 4));
            string id = r.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_serverConfirm is { } confirm && confirm.Pid == r.Pid)
            {
                string question = confirm.Restart
                    ? "Stop it (it saves first if it has a save file) and start it again with the same arguments?"
                    : "Stop it? It saves first if it has a save file; if it does not exit, it is killed.";
                Kit.TextFit(new Vector2(pos.X + 14, y), question, width - 28, Kit.Warning, Kit.SmallPx);
                ImGui.SetCursorScreenPos(new Vector2(pos.X + 12, y + 24));
                if (Kit.Button((confirm.Restart ? "Restart" : "Stop") + "##rs-yes-" + id, Kit.Tone.Danger, height: 28, px: Kit.SmallPx + 1))
                {
                    _serverConfirm = null;
                    if (confirm.Restart) Restart(server, session, list, own);
                    else if (own) session.BeginStop();
                    else list.Run(r.Pid, "Stop", progress => Hosting.RunningServerControl.StopAsync(r, progress));
                }
                ImGui.SameLine();
                if (Kit.Button("Keep running##rs-no-" + id, Kit.Tone.Ghost, height: 28, px: Kit.SmallPx + 1))
                    _serverConfirm = null;
                return;
            }

            if (Kit.Button("Monitor##rs-mon-" + id, Kit.Tone.Secondary, Kit.Glyph.Scan, height: 28, px: Kit.SmallPx + 1))
                Monitor(server, session);
            if (ImGui.IsItemHovered())
                Kit.Tip(own || Hosting.RunningServerControl.Handoff(r) != null ? "Open its Host Console" : "Watch its clock and players (it has no admin channel)");
            if (r.WebUrl is { } url)
            {
                ImGui.SameLine();
                if (Kit.Button("Open in browser##rs-web-" + id, Kit.Tone.Secondary, Kit.Glyph.Globe, height: 28, px: Kit.SmallPx + 1))
                    Hosting.RunningServerControl.OpenInBrowser(url);
            }
            ImGui.SameLine();
            if (Kit.Button("Stop##rs-stop-" + id, Kit.Tone.Ghost, Kit.Glyph.Cross, height: 28, enabled: !busy, px: Kit.SmallPx + 1))
                _serverConfirm = (r.Pid, false);
            ImGui.SameLine();
            if (Kit.Button("Restart##rs-restart-" + id, Kit.Tone.Ghost, Kit.Glyph.Recycle, height: 28, enabled: !busy, px: Kit.SmallPx + 1))
                _serverConfirm = (r.Pid, true);
            Kit.Tip(warning != null ? "Start it again on the build it was started from (picks up a rebuild)" : "Stop it and start it again with the same arguments");
        }

        /// <summary>Monitor: the Host Console when this client hosts the server or can attach to its admin channel, else the light monitor.</summary>
        private void Monitor(Hosting.RunningServer server, Hosting.HostingSession session)
        {
            var r = server.Record;
            var mine = session.ExistingServer();
            if (mine?.Pid == r.Pid)
            {
                if (Hosting.HostingUi.EnsureAttached(_uiState))
                {
                    HostConsole.GetInstance().SetActive(true);
                    SetActive(false);
                    return;
                }
            }
            else if (mine == null && Hosting.RunningServerControl.Handoff(r) != null)
            {
                session.Attach(Hosting.RunningServerControl.ToHostedRecord(r));
                HostConsole.GetInstance().SetActive(true);
                SetActive(false);
                return;
            }
            RunningServerWindow.GetInstance().Open(server);
            SetActive(false);
        }

        /// <summary>Restart in the background. The server this client hosts keeps its record (and its log) under the new pid.</summary>
        private void Restart(Hosting.RunningServer server, Hosting.HostingSession session, Hosting.RunningServerList list, bool own)
        {
            var r = server.Record;
            var ownRecord = own ? session.Record : null;
            string log = ownRecord?.LogPath ?? Path.Combine(session.HostingDirectory, "restarted-server.log");
            list.Run(r.Pid, "Restart", async progress =>
            {
                var result = await Hosting.RunningServerControl.RestartAsync(r, log, progress).ConfigureAwait(false);
                if (result.Started is { } process)
                {
                    if (ownRecord != null)
                        _adoptRestarted = ownRecord with
                        {
                            Pid = process.Id,
                            ProcessStartUtc = Hosting.ServerProcessManager.Probe(process.Id).StartUtc,
                            StartedUtc = DateTime.UtcNow,
                            LogPath = log,
                        };
                    process.Dispose();
                }
                return (result.Ok, result.Message);
            });
        }

        /// <summary>A deep-space gradient and a field of stars that twinkle slowly. The same stars every frame.</summary>
        private static void Backdrop(ImDrawListPtr dl, Vector2 origin, Vector2 size, float t)
        {
            var top = new Vector4(0.035f, 0.045f, 0.075f, 1f);
            var bottom = new Vector4(0.015f, 0.018f, 0.030f, 1f);
            dl.AddRectFilledMultiColor(origin, origin + size, Kit.U32(top), Kit.U32(top), Kit.U32(bottom), Kit.U32(bottom));

            uint seed = 2166136261;
            for (int i = 0; i < 420; i++)
            {
                float fx = Rand(ref seed), fy = Rand(ref seed), fs = Rand(ref seed), fp = Rand(ref seed);
                var p = origin + new Vector2(fx * size.X, fy * size.Y);
                float bright = 0.25f + 0.55f * fs * fs;
                bright *= 0.75f + 0.25f * MathF.Sin(t * (0.6f + fp * 1.4f) + fp * 40f);
                var tint = fp < 0.15f ? new Vector4(0.75f, 0.85f, 1f, bright) : fp > 0.92f ? new Vector4(1f, 0.85f, 0.7f, bright) : new Vector4(1f, 1f, 1f, bright);
                float r = fs > 0.93f ? 1.6f : fs > 0.7f ? 1.1f : 0.7f;
                dl.AddCircleFilled(p, r, Kit.U32(tint), 6);
            }

            static float Rand(ref uint s)
            {
                s ^= s << 13;
                s ^= s >> 17;
                s ^= s << 5;
                return (s & 0xFFFFFF) / (float)0x1000000;
            }
        }

        /// <summary>
        /// A neutron star: a soft halo, faint orbit rings, a bright core and two beams sweeping round like a lighthouse.
        /// </summary>
        private static void Pulsar(ImDrawListPtr dl, Vector2 c, float radius, float t)
        {
            // Halo: layered discs, each fainter and wider.
            for (int i = 12; i >= 1; i--)
            {
                float f = i / 12f;
                dl.AddCircleFilled(c, radius * 0.55f * f, Kit.U32(Kit.Alpha(Kit.Accent, 0.022f * (1.2f - f))), 64);
            }

            // Orbit rings, tilted ellipses, one with a small body on it.
            for (int i = 0; i < 3; i++)
            {
                float r = radius * (0.42f + i * 0.2f);
                dl.AddEllipse(c, new Vector2(r, r * 0.34f), Kit.U32(Kit.Alpha(Kit.Line, 0.9f - i * 0.2f)), -0.22f, 96, 1f);
            }
            {
                float r = radius * 0.62f;
                float a = t * 0.12f;
                var local = new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r * 0.34f);
                float rot = -0.22f;
                var body = c + new Vector2(local.X * MathF.Cos(rot) - local.Y * MathF.Sin(rot), local.X * MathF.Sin(rot) + local.Y * MathF.Cos(rot));
                dl.AddCircleFilled(body, 5f, Kit.U32(Kit.Alpha(Kit.Teal, 0.9f)), 16);
                dl.AddCircleFilled(body, 9f, Kit.U32(Kit.Alpha(Kit.Teal, 0.15f)), 16);
            }

            // Two opposite beams, sweeping: each a cone cut into short pieces, widening and fading outwards.
            float sweep = t * 0.35f;
            float pulse = 0.75f + 0.25f * MathF.Sin(t * 5.2f);
            const int pieces = 40;
            for (int side = 0; side < 2; side++)
            {
                float a = sweep + side * MathF.PI;
                var dir = new Vector2(MathF.Cos(a), MathF.Sin(a) * 0.55f);
                var across = Vector2.Normalize(new Vector2(-dir.Y, dir.X));
                float len = radius * 1.3f;
                for (int layer = 0; layer < 2; layer++)
                {
                    float spread = layer == 0 ? 0.11f : 0.035f;
                    float strength = layer == 0 ? 0.10f : 0.22f;
                    for (int j = 0; j < pieces; j++)
                    {
                        float f0 = j / (float)pieces, f1 = (j + 1) / (float)pieces;
                        float alpha = strength * pulse * MathF.Pow(1 - f0, 1.6f);
                        var p0 = c + dir * len * f0;
                        var p1 = c + dir * len * f1;
                        float w0 = 2f + len * f0 * spread, w1 = 2f + len * f1 * spread;
                        dl.AddQuadFilled(p0 - across * w0, p1 - across * w1, p1 + across * w1, p0 + across * w0,
                            Kit.U32(new Vector4(0.62f, 0.78f, 1f, alpha)));
                    }
                }
            }

            // The core: a white point inside blue glow.
            dl.AddCircleFilled(c, 22f, Kit.U32(Kit.Alpha(Kit.Accent, 0.18f * pulse)), 32);
            dl.AddCircleFilled(c, 11f, Kit.U32(new Vector4(0.7f, 0.82f, 1f, 0.55f)), 24);
            dl.AddCircleFilled(c, 5f, Kit.U32(new Vector4(1f, 1f, 1f, 1f)), 16);
        }

        /// <summary>"PULSAR 4X" in wide-tracked capitals with a soft blue glow behind them.</summary>
        private static void Wordmark(ImDrawListPtr dl, Vector2 pos, float px)
        {
            const string word = "PULSAR";
            float tracking = px * 0.08f;
            void Draw(Vector2 at, Vector4 colour)
            {
                float x = at.X;
                foreach (char ch in word)
                {
                    string s = ch.ToString();
                    dl.AddText(Styles.MediumFont, px, new Vector2(x, at.Y), Kit.U32(colour), s);
                    x += Kit.Measure(s, px).X + tracking;
                }
            }
            for (int i = 0; i < 6; i++)
            {
                float a = i * MathF.PI / 3;
                Draw(pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 3f, Kit.Alpha(Kit.Accent, 0.12f));
            }
            Draw(pos, Kit.Text);
            float width = word.Sum(ch => Kit.Measure(ch.ToString(), px).X + tracking);
            // "4X" set apart in the accent, on the same baseline.
            dl.AddText(Styles.MediumFont, px, pos + new Vector2(width + px * 0.18f, 0), Kit.U32(Kit.Accent), "4X");
        }

        // ---- In a game ----------------------------------------------------------------------------------------------------

        private void InGame(Vector2 origin, Vector2 size)
        {
            var dl = ImGui.GetWindowDrawList();
            // The game stays visible, dimmed; a click outside the card is Resume.
            dl.AddRectFilled(origin, origin + size, Kit.U32(new Vector4(0.01f, 0.012f, 0.02f, 0.72f)));

            var galaxy = _uiState.GameClient?.Galaxy;
            var devTools = _uiState.DevTools.Where(d => d.Placement == DevToolPlacement.MainMenu).ToList();
            float cardW = ColumnWidth + 48;
            bool multiplayer = _uiState.GameSettings.ShowMultiplayer;
            bool hasServer = multiplayer && Hosting.HostingUi.HasServer(_uiState);
            int mpRows = hasServer ? 3 : multiplayer ? 2 : 0;
            float cardH = 24 + 74 + (RowHeight + 6) * 3 + RowHeight + 16 + devTools.Count * (SmallRowHeight + 4) + 16 + 16 + SmallRowHeight * (3 + mpRows) + 18
                + (_quickstartError.Length > 0 ? 22 : 0);
            var cardPos = origin + (size - new Vector2(cardW, cardH)) * 0.5f;
            var cardMax = cardPos + new Vector2(cardW, cardH);

            ImGui.SetCursorScreenPos(origin);
            ImGui.SetNextItemAllowOverlap();
            if (ImGui.InvisibleButton("menu-backdrop", size) && !ImGui.IsMouseHoveringRect(cardPos, cardMax))
                SetActive(false);

            dl.AddRectFilled(cardPos + new Vector2(0, 10), cardMax + new Vector2(0, 16), Kit.U32(new Vector4(0, 0, 0, 0.35f)), 18f);
            dl.AddRectFilled(cardPos, cardMax, Kit.U32(Kit.Surface), 16f);
            dl.AddRect(cardPos, cardMax, Kit.U32(Kit.Line), 16f, ImDrawFlags.None, 1f);
            // A thin accent line along the top edge, the only colour on the card at rest.
            dl.AddRectFilled(cardPos + new Vector2(24, 0), new Vector2(cardMax.X - 24, cardPos.Y + 2), Kit.U32(Kit.Alpha(Kit.Accent, 0.7f)), 1f);

            float x = cardPos.X + 24;
            float y = cardPos.Y + 24;

            // Header: the company, the date and where the map is.
            Kit.TextAt(new Vector2(x, y), "GAME MENU", Kit.Faint, Kit.SmallPx);
            string company = galaxy?.Faction?.Name ?? "Your company";
            Kit.TextFit(new Vector2(x, y + 18), company, ColumnWidth - 40, Kit.Text, Kit.HeroPx);
            string date = galaxy?.Time is { } time ? DateDisplay.FormatDate(time.GameDateTime) : "";
            string system = galaxy?.KnownSystems.FirstOrDefault(s => s.SystemId == _uiState.SelectedStarSystemId)?.Name ?? "";
            string where = string.Join("  ·  ", new[] { date, system }.Where(s => s.Length > 0));
            Kit.TextAt(new Vector2(x, y + 50), where, Kit.Muted, Kit.SmallPx);
            ImGui.SetCursorScreenPos(new Vector2(cardMax.X - 24 - 28, y));
            if (Kit.IconButton("menu-close", Kit.Glyph.Cross, "Back to the game (Esc)", size: 28))
                SetActive(false);
            y += 74;

            if (Row("menu-resume", new Vector2(x, y), Kit.Glyph.Play, "Resume", "Back to the game", primary: true, key: "Esc"))
                SetActive(false);
            y += RowHeight + 6;
            string saved = _latest is { } latest ? $"Last saved {Ago(latest.Written)}" : "Not saved yet";
            if (Row("menu-save", new Vector2(x, y), Kit.Glyph.Check, "Save game", saved))
                Save();
            y += RowHeight + 6;
            if (Row("menu-load", new Vector2(x, y), Kit.Glyph.Box, "Load game", "Pick a save; this game's unsaved progress is lost", enabled: _latest != null))
            {
                LoadGame.GetInstance().ToggleActive();
                SetActive(false);
            }
            y += RowHeight + 6;
            if (Row("menu-settings", new Vector2(x, y), Kit.Glyph.Gear, "Settings", "Display, interface, map and game options"))
            {
                SettingsWindow.GetInstance().ToggleActive();
                SetActive(false);
            }
            y += RowHeight + 16;

            foreach (var tool in devTools)
            {
                if (SmallRow("menu-dev-" + tool.Label, new Vector2(x, y), Kit.Glyph.Wrench, tool.Label, "Developer tool"))
                {
                    tool.Toggle();
                    IsActive = false;
                }
                y += SmallRowHeight + 4;
            }
            y += 16;
            dl.AddLine(new Vector2(x, y), new Vector2(x + ColumnWidth, y), Kit.U32(Kit.Line), 1f);
            y += 16;

            // Multiplayer: the same entries as the title screen.
            if (multiplayer)
            {
                if (SmallRow("menu-host-save", new Vector2(x, y), Kit.Glyph.Globe, "Host a save", "Starts a multiplayer server on a save"))
                {
                    HostSaveWindow.GetInstance().Open();
                    SetActive(false);
                }
                y += SmallRowHeight;
                if (SmallRow("menu-join", new Vector2(x, y), Kit.Glyph.Person, "Join server", "Leaves this game"))
                {
                    JoinServer.GetInstance().ToggleActive();
                    SetActive(false);
                }
                y += SmallRowHeight;
            }
            if (hasServer)
            {
                if (SmallRow("menu-host-console", new Vector2(x, y), Kit.Glyph.Globe, "Host console", "The multiplayer server this client started"))
                {
                    if (Hosting.HostingUi.EnsureAttached(_uiState))
                    {
                        HostConsole.GetInstance().SetActive(true);
                        SetActive(false);
                    }
                }
                y += SmallRowHeight;
            }
            if (SmallRow("menu-new", new Vector2(x, y), Kit.Glyph.Plus, "New game", "Leaves this game"))
            {
                _quickstartError = "";
                NewGameMenu.GetInstance().SetActive(true);
                IsActive = false;
            }
            y += SmallRowHeight;
            if (SmallRow("menu-feedback", new Vector2(x, y), Kit.Glyph.Chat, "Send feedback", "F8"))
            {
                FeedbackWindow.GetInstance().RequestOpenInGame();
                SetActive(false);
            }
            y += SmallRowHeight;
            bool armed = ImGui.GetTime() - _exitArmedAt < 4;
            string exitHint = armed
                ? (_latest is { } l ? $"Click again to quit. Last saved {Ago(l.Written)}" : "Click again to quit. Not saved yet")
                : "Quit the game";
            if (SmallRow("menu-exit", new Vector2(x, y), Kit.Glyph.Cross, armed ? "Exit to desktop?" : "Exit to desktop", exitHint, danger: true))
            {
                if (armed)
                    Exit();
                else
                    _exitArmedAt = ImGui.GetTime();
            }

            if (_quickstartError.Length > 0)
                Kit.TextFit(new Vector2(x, cardMax.Y - 20), _quickstartError, ColumnWidth, Kit.Danger, Kit.SmallPx);
        }

        // ---- Rows ---------------------------------------------------------------------------------------------------------

        const float RowHeight = 56f;
        const float SmallRowHeight = 36f;

        /// <summary>The large Continue card: a glyph tile, the word, the save it continues.</summary>
        private static bool HeroRow(string id, Vector2 pos, Kit.Glyph glyph, string label, string detail)
        {
            var size = new Vector2(ColumnWidth, 84);
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            var fill = hover ? Vector4.Lerp(Kit.Accent, Vector4.One, 0.12f) : Kit.Accent;
            dl.AddRectFilled(pos, pos + size, Kit.U32(fill), 14f);
            var ink = new Vector4(0.03f, 0.06f, 0.14f, 1f);
            var tile = pos + new Vector2(18, 18);
            dl.AddRectFilled(tile, tile + new Vector2(48), Kit.U32(Kit.Alpha(ink, 0.14f)), 12f);
            Kit.DrawGlyph(dl, glyph, tile + new Vector2(25, 24), 22, Kit.U32(ink));
            Kit.TextAt(pos + new Vector2(84, 16), label, ink, Kit.HeroPx);
            Kit.TextFit(pos + new Vector2(84, 48), detail, size.X - 84 - 44, Kit.Alpha(ink, 0.75f), Kit.BodyPx);
            Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, pos + new Vector2(size.X - 26, size.Y * 0.5f), 16, Kit.U32(ink));
            return clicked;
        }

        /// <summary>A choice: a glyph tile, the label, a line saying what it does, and an optional key cap.</summary>
        private static bool Row(string id, Vector2 pos, Kit.Glyph glyph, string label, string detail, bool primary = false, bool enabled = true, string? key = null)
        {
            var size = new Vector2(ColumnWidth, RowHeight);
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(id, size) && enabled;
            bool hover = ImGui.IsItemHovered() && enabled;
            var dl = ImGui.GetWindowDrawList();
            var tone = primary ? Kit.Accent : Kit.Muted;
            if (primary)
            {
                dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.24f : 0.14f)), 12f);
                dl.AddRect(pos, pos + size, Kit.U32(Kit.Alpha(Kit.Accent, 0.5f)), 12f, ImDrawFlags.None, 1f);
            }
            else
            {
                dl.AddRectFilled(pos, pos + size, Kit.U32(hover ? Kit.SurfaceHover : Kit.Alpha(Kit.Surface, 0.85f)), 12f);
                dl.AddRect(pos, pos + size, Kit.U32(hover ? Vector4.Lerp(Kit.Line, Kit.Muted, 0.35f) : Kit.Line), 12f, ImDrawFlags.None, 1f);
            }
            float a = enabled ? 1f : 0.4f;
            var tile = pos + new Vector2(12, 12);
            dl.AddRectFilled(tile, tile + new Vector2(32), Kit.U32(Kit.Alpha(primary ? Kit.Accent : Kit.Line, (primary ? 0.22f : 0.7f) * a)), 9f);
            Kit.DrawGlyph(dl, glyph, tile + new Vector2(16), 15, Kit.U32(Kit.Alpha(primary || hover ? (primary ? Kit.Accent : Kit.Text) : tone, a)));
            Kit.TextAt(pos + new Vector2(58, 9), label, Kit.Alpha(Kit.Text, a), Kit.BodyPx + 2);
            Kit.TextFit(pos + new Vector2(58, 31), detail, size.X - 58 - 60, Kit.Alpha(Kit.Muted, a), Kit.SmallPx);
            if (key != null)
                KeyCap(dl, new Vector2(pos.X + size.X - 16, pos.Y + size.Y * 0.5f), key);
            else if (enabled)
                Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, pos + new Vector2(size.X - 22, size.Y * 0.5f), 12, Kit.U32(hover ? Kit.Text : Kit.Faint));
            return clicked;
        }

        /// <summary>A quieter choice for the card's foot: glyph, label, and a hint at the right.</summary>
        private static bool SmallRow(string id, Vector2 pos, Kit.Glyph glyph, string label, string hint, bool danger = false)
        {
            var size = new Vector2(ColumnWidth, SmallRowHeight - 2);
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (hover)
                dl.AddRectFilled(pos, pos + size, Kit.U32(danger ? Kit.Alpha(Kit.Danger, 0.12f) : Kit.SurfaceHover), 8f);
            var ink = danger && hover ? Kit.Danger : hover ? Kit.Text : Kit.Muted;
            Kit.DrawGlyph(dl, glyph, pos + new Vector2(18, size.Y * 0.5f), 13, Kit.U32(ink));
            float ly = pos.Y + (size.Y - Kit.Measure(label, Kit.BodyPx).Y) * 0.5f;
            Kit.TextAt(new Vector2(pos.X + 40, ly), label, danger && hover ? Kit.Danger : Kit.Text);
            float hw = Kit.Measure(hint, Kit.SmallPx).X;
            float room = size.X - 40 - Kit.Measure(label, Kit.BodyPx).X - 40;
            Kit.TextFit(new Vector2(pos.X + size.X - 12 - MathF.Min(hw, room), pos.Y + (size.Y - Kit.Measure(hint, Kit.SmallPx).Y) * 0.5f), hint, room,
                danger && hover ? Kit.Alpha(Kit.Danger, 0.85f) : Kit.Faint, Kit.SmallPx);
            return clicked;
        }

        /// <summary>A link on the title screen: glyph and words, underlined on hover.</summary>
        private static bool Link(string id, Vector2 pos, Kit.Glyph glyph, string label, string key, out float width)
        {
            var ts = Kit.Measure(label, Kit.BodyPx);
            width = 12 + 14 + 8 + ts.X + (key.Length > 0 ? Kit.Measure(key, 10.5f).X + 18 : 0) + 12;
            var size = new Vector2(width, 34);
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (hover)
                dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Alpha(Kit.SurfaceHover, 0.8f)), 8f);
            var ink = hover ? Kit.Text : Kit.Muted;
            Kit.DrawGlyph(dl, glyph, pos + new Vector2(19, 17), 13, Kit.U32(ink));
            Kit.TextAt(pos + new Vector2(34, (34 - ts.Y) * 0.5f), label, ink);
            if (key.Length > 0)
                KeyCap(dl, new Vector2(pos.X + width - 12, pos.Y + 17), key);
            return clicked;
        }

        /// <summary>A keyboard key, its right edge at <paramref name="rightCentre"/>.</summary>
        private static void KeyCap(ImDrawListPtr dl, Vector2 rightCentre, string key)
        {
            var ks = Kit.Measure(key, 10.5f);
            var min = new Vector2(rightCentre.X - ks.X - 10, rightCentre.Y - 9);
            dl.AddRectFilled(min, min + new Vector2(ks.X + 10, 18), Kit.U32(Kit.Sunken), 4f);
            dl.AddRect(min, min + new Vector2(ks.X + 10, 18), Kit.U32(Kit.Line), 4f);
            Kit.TextAt(min + new Vector2(5, (18 - ks.Y) * 0.5f), key, Kit.Muted, 10.5f);
        }

        // ---- Split Quickstart + Profile Dropdown --------------------------------------------------------------------------

        private void QuickstartSplitRow(Vector2 pos)
        {
            const float dropW = 46f;
            float mainW = ColumnWidth - dropW;
            var totalSize = new Vector2(ColumnWidth, RowHeight);
            var dl = ImGui.GetWindowDrawList();

            // Two hitboxes side by side inside one shared rounded card
            ImGui.SetCursorScreenPos(pos);
            bool mainClicked = ImGui.InvisibleButton("menu-quickstart", new Vector2(mainW, RowHeight));
            bool mainHover = ImGui.IsItemHovered();

            var dropPos = new Vector2(pos.X + mainW, pos.Y);
            ImGui.SetCursorScreenPos(dropPos);
            bool dropClicked = ImGui.InvisibleButton("menu-quickstart-drop", new Vector2(dropW, RowHeight));
            bool dropHover = ImGui.IsItemHovered();
            bool popupOpen = ImGui.IsPopupOpen("##quickstart-profiles");

            bool anyHover = mainHover || dropHover || popupOpen;

            // Card fill & border
            dl.AddRectFilled(pos, pos + totalSize, Kit.U32(Kit.Alpha(Kit.Surface, 0.88f)), 12f);
            if (mainHover)
                dl.AddRectFilled(pos, pos + new Vector2(mainW, RowHeight), Kit.U32(Kit.SurfaceHover), 12f, ImDrawFlags.RoundCornersLeft);
            if (dropHover || popupOpen)
                dl.AddRectFilled(dropPos, dropPos + new Vector2(dropW, RowHeight), Kit.U32(popupOpen ? Kit.Alpha(Kit.Accent, 0.18f) : Kit.SurfaceHover), 12f, ImDrawFlags.RoundCornersRight);
            dl.AddRect(pos, pos + totalSize, Kit.U32(popupOpen ? Kit.Accent : anyHover ? Vector4.Lerp(Kit.Line, Kit.Muted, 0.35f) : Kit.Line), 12f, ImDrawFlags.None, 1f);

            // Vertical divider between Quickstart action and dropdown chevron
            dl.AddLine(new Vector2(dropPos.X, pos.Y + 10f), new Vector2(dropPos.X, pos.Y + RowHeight - 10f), Kit.U32(Kit.Line), 1f);

            // Rocket glyph tile
            var tile = pos + new Vector2(12, 12);
            dl.AddRectFilled(tile, tile + new Vector2(32), Kit.U32(Kit.Alpha(Kit.Line, 0.7f)), 9f);
            Kit.DrawGlyph(dl, Kit.Glyph.Rocket, tile + new Vector2(16), 15, Kit.U32(mainHover ? Kit.Text : Kit.Muted));

            // Title
            Kit.TextAt(pos + new Vector2(58, 9), "Quickstart", Kit.Text, Kit.BodyPx + 2);

            // Subtitle with active/last-played profile name + mini livery swatch strip
            float subX = pos.X + 58f;
            float subY = pos.Y + 31f;
            if (_activeProfile != null)
            {
                DrawLiverySwatchStrip(dl, new Vector2(subX, subY + 2f), 26f, 10f, _activeProfile.ShipLivery);
                string detail = _activeProfile.DesignCount > 0
                    ? $"{_activeProfile.Name}  ·  {_activeProfile.DesignCount} {(_activeProfile.DesignCount == 1 ? "design" : "designs")}"
                    : _activeProfile.Name;
                Kit.TextFit(new Vector2(subX + 33f, subY), detail, mainW - 58f - 42f, Kit.Muted, Kit.SmallPx);
            }
            else if (_profiles.Count == 0)
            {
                Kit.TextFit(new Vector2(subX, subY), "No profile yet  ·  Create on start", mainW - 66f, Kit.Muted, Kit.SmallPx);
            }
            else
            {
                Kit.TextFit(new Vector2(subX, subY), "No profile  ·  Default settings", mainW - 66f, Kit.Muted, Kit.SmallPx);
            }

            // Right chevron glyph
            Kit.DrawGlyph(dl, popupOpen ? Kit.Glyph.Up : Kit.Glyph.Down,
                dropPos + new Vector2(dropW * 0.5f, RowHeight * 0.5f), 13f,
                Kit.U32(popupOpen ? Kit.Accent : dropHover ? Kit.Text : Kit.Muted));
            if (dropHover)
                Kit.Tip("Switch faction profile or create a new one");

            if (mainClicked)
                Quickstart();
            if (dropClicked)
            {
                ReadProfiles(force: true);
                _quickstartPopupPos = new Vector2(pos.X, pos.Y + RowHeight + 4f);
                ImGui.OpenPopup("##quickstart-profiles");
            }
        }

        private void DrawQuickstartProfilePopup()
        {
            ImGui.SetNextWindowPos(_quickstartPopupPos, ImGuiCond.Appearing);
            ImGui.SetNextWindowSize(new Vector2(ColumnWidth, 0), ImGuiCond.Always);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f));
            bool open = ImGui.BeginPopup("##quickstart-profiles");
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
            if (!open)
                return;

            Kit.PushBody();
            Kit.Eyebrow("FACTION PROFILE");
            ImGui.Dummy(new Vector2(0, 2));

            float rowW = ColumnWidth - 24f;
            var dl = ImGui.GetWindowDrawList();

            foreach (var profile in _profiles)
            {
                bool selected = _activeProfile != null && _activeProfile.FolderName == profile.FolderName;
                var rowPos = ImGui.GetCursorScreenPos();
                float editW = 28f;
                float mainRowW = rowW - editW - 4f;
                const float itemH = 34f;

                ImGui.SetCursorScreenPos(rowPos);
                bool clicked = ImGui.InvisibleButton($"##qs-prof-{profile.FolderName}", new Vector2(mainRowW, itemH));
                bool hover = ImGui.IsItemHovered();

                if (selected || hover)
                    dl.AddRectFilled(rowPos, rowPos + new Vector2(mainRowW, itemH),
                        Kit.U32(selected ? Kit.Alpha(Kit.Accent, hover ? 0.22f : 0.14f) : Kit.SurfaceHover), 8f);

                DrawLiverySwatchStrip(dl, rowPos + new Vector2(10f, 12f), 26f, 10f, profile.ShipLivery);

                string label = profile.Name;
                string countText = profile.DesignCount > 0 ? $"{profile.DesignCount}d" : "";
                float countW = countText.Length > 0 ? Kit.Measure(countText, Kit.SmallPx).X + 10f : 0f;
                float checkRoom = selected ? 24f : 8f;
                Kit.TextFit(rowPos + new Vector2(44f, 8f), label, mainRowW - 44f - countW - checkRoom,
                    selected ? Kit.Text : Kit.Muted, Kit.BodyPx);
                if (countText.Length > 0)
                    Kit.TextAt(rowPos + new Vector2(mainRowW - countW - checkRoom + 4f, 10f), countText, Kit.Faint, Kit.SmallPx);
                if (selected)
                    Kit.DrawGlyph(dl, Kit.Glyph.Check, rowPos + new Vector2(mainRowW - 14f, itemH * 0.5f), 12f, Kit.U32(Kit.Accent));

                // Edit icon button on the right
                ImGui.SetCursorScreenPos(new Vector2(rowPos.X + mainRowW + 4f, rowPos.Y + 3f));
                if (Kit.IconButton($"qs-edit-{profile.FolderName}", Kit.Glyph.Wrench, "Edit profile", Kit.Muted, size: editW))
                {
                    var data = FactionProfileStore.Load(FactionProfileModal.GetProfilesRootPath(), profile.FolderName);
                    if (data != null)
                    {
                        ImGui.CloseCurrentPopup();
                        FactionProfileModal.GetInstance().OpenForEditProfile(profile.FolderName, data, (_, _) => ReadProfiles(force: true));
                    }
                }

                ImGui.SetCursorScreenPos(new Vector2(rowPos.X, rowPos.Y + itemH + 2f));
                ImGui.Dummy(Vector2.Zero);

                if (clicked)
                {
                    SelectQuickstartProfile(profile.FolderName);
                    ImGui.CloseCurrentPopup();
                }
            }

            // "None (no profile)" row
            {
                bool noneSelected = _activeProfile == null && (_explicitNoProfile || _profiles.Count == 0);
                var rowPos = ImGui.GetCursorScreenPos();
                const float itemH = 30f;
                ImGui.SetCursorScreenPos(rowPos);
                bool clicked = ImGui.InvisibleButton("##qs-prof-none", new Vector2(rowW, itemH));
                bool hover = ImGui.IsItemHovered();
                if (noneSelected || hover)
                    dl.AddRectFilled(rowPos, rowPos + new Vector2(rowW, itemH),
                        Kit.U32(noneSelected ? Kit.Alpha(Kit.Accent, hover ? 0.20f : 0.12f) : Kit.SurfaceHover), 8f);
                Kit.TextAt(rowPos + new Vector2(10f, 7f), "None (no profile)", noneSelected ? Kit.Text : Kit.Muted, Kit.SmallPx + 1f);
                if (noneSelected)
                    Kit.DrawGlyph(dl, Kit.Glyph.Check, rowPos + new Vector2(rowW - 14f, itemH * 0.5f), 12f, Kit.U32(Kit.Accent));
                if (clicked)
                {
                    SelectQuickstartProfile(null);
                    ImGui.CloseCurrentPopup();
                }
            }

            Kit.Rule(4f);

            if (Kit.Button("New profile...", Kit.Tone.Secondary, Kit.Glyph.Plus, width: rowW, height: 32f))
            {
                ImGui.CloseCurrentPopup();
                FactionProfileModal.GetInstance().OpenForNewProfile("Terran Corporation", "TC", (folder, _) =>
                {
                    SelectQuickstartProfile(folder);
                });
            }

            Kit.PopFont();
            ImGui.EndPopup();
        }

        private static void DrawLiverySwatchStrip(ImDrawListPtr dl, Vector2 pos, float width, float height, ShipLiverySpec? spec)
        {
            var resolved = ShipLivery.Of(1, spec);
            var prim = resolved.Primary is { } p
                ? new Vector4(p.r / 255f, p.g / 255f, p.b / 255f, 1f)
                : new Vector4(0.56f, 0.60f, 0.66f, 1f);
            var acc = new Vector4(resolved.AccentColour.r / 255f, resolved.AccentColour.g / 255f, resolved.AccentColour.b / 255f, 1f);
            var sec = new Vector4(resolved.SecondColour.r / 255f, resolved.SecondColour.g / 255f, resolved.SecondColour.b / 255f, 1f);

            float w1 = width * 0.44f;
            float w2 = width * 0.34f;
            dl.AddRectFilled(pos, pos + new Vector2(w1, height), Kit.U32(prim), 2.5f, ImDrawFlags.RoundCornersLeft);
            dl.AddRectFilled(pos + new Vector2(w1, 0), pos + new Vector2(w1 + w2, height), Kit.U32(acc));
            dl.AddRectFilled(pos + new Vector2(w1 + w2, 0), pos + new Vector2(width, height), Kit.U32(sec), 2.5f, ImDrawFlags.RoundCornersRight);
            dl.AddRect(pos, pos + new Vector2(width, height), Kit.U32(Kit.Alpha(Kit.Text, 0.22f)), 2.5f);
        }

        private void SelectQuickstartProfile(string? folderName)
        {
            try
            {
                FactionProfileStore.SetLastPlayedProfileFolder(FactionProfileModal.GetProfilesRootPath(), folderName);
            }
            catch { }
            ReadProfiles(force: true);
        }

        private void ReadProfiles(bool force = false)
        {
            double now = ImGui.GetTime();
            if (!force && now - _profilesReadAt < 2 && !ImGui.IsWindowAppearing())
                return;
            _profilesReadAt = now;
            string root = FactionProfileModal.GetProfilesRootPath();
            _profiles = FactionProfileStore.ListProfiles(root);
            _activeProfile = null;
            _explicitNoProfile = false;

            if (FactionProfileStore.TryGetLastPlayedProfileChoice(root, out var lastFolder, out bool explicitNone))
            {
                _explicitNoProfile = explicitNone;
                if (!explicitNone && lastFolder != null)
                    _activeProfile = _profiles.FirstOrDefault(p => p.FolderName == lastFolder);
            }
            else if (_profiles.Count > 0)
            {
                _activeProfile = _profiles[0];
            }
        }

        // ---- Actions ------------------------------------------------------------------------------------------------------

        private void Quickstart()
        {
            _quickstartError = "";
            ReadProfiles(force: true);
            if (_profiles.Count == 0)
            {
                NewGameMenu.QuickstartGame(onShown: () => IsActive = false, onFailed: error => _quickstartError = error);
                return;
            }
            NewGameMenu.QuickstartGame(
                onShown: () => IsActive = false,
                onFailed: error => _quickstartError = error,
                explicitProfileFolder: _activeProfile?.FolderName,
                useExplicitProfile: true);
        }

        private void Save()
        {
            // The save is named for the company and the game date by default; the player can change it in the dialog.
            string corpName = _uiState.GameClient?.Galaxy.Faction?.Name ?? "Unknown";
            string dateTime = _uiState.SelectedSystemTime.ToString("yyyy-MM-dd_HH-mm-ss");
            string unsanitizedName = $"{corpName} - {dateTime}";
            char[] invalidChars = Path.GetInvalidFileNameChars();
            string saveName = string.Join("_", unsanitizedName.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries));

            SaveGame.GetInstance().UpdateSaveName(saveName);
            SaveGame.GetInstance().ToggleActive();
            SetActive(false);
            _latestReadAt = -10;
        }

        private void Exit()
        {
            SetActive(false);
            if (!FeedbackWindow.TryHoldQuit())
                _uiState.ViewPort.IsAlive = false;
        }

        private static void OpenDiscord()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = "https://discord.gg/3uwCQSn", UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error opening URL: {ex.Message}");
            }
        }

        // ---- Saves ----------------------------------------------------------------------------------------------------------

        private void ReadLatestSave()
        {
            double now = ImGui.GetTime();
            if (now - _latestReadAt < 2 && !ImGui.IsWindowAppearing())
                return;
            _latestReadAt = now;
            _latest = null;
            try
            {
                var appData = PulsarMainWindow.GetAppDataPath();
                if (string.IsNullOrEmpty(appData)) return;
                var dir = new DirectoryInfo(Path.Combine(appData, PulsarMainWindow.SavesPath));
                if (!dir.Exists) return;
                var file = dir.EnumerateFiles("*" + FileDialogLocations.SaveExtension)
                    .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (file != null)
                    _latest = (Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTime);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>"just now", "12 minutes ago", "3 hours ago", "yesterday", "5 days ago", else the date.</summary>
        internal static string Ago(DateTime written, DateTime? now = null)
        {
            var span = (now ?? DateTime.Now) - written;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalMinutes < 60) return span.TotalMinutes < 2 ? "1 minute ago" : $"{(int)span.TotalMinutes} minutes ago";
            if (span.TotalHours < 24) return span.TotalHours < 2 ? "1 hour ago" : $"{(int)span.TotalHours} hours ago";
            if (span.TotalDays < 2) return "yesterday";
            if (span.TotalDays < 14) return $"{(int)span.TotalDays} days ago";
            return "on " + written.ToString("d MMM yyyy");
        }
    }
}
