using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Server.Host;

/// <summary>
/// Headless Pulsar4X server. Runs one <see cref="Game"/> behind an <see cref="EngineGameServer"/> and
/// serves it over TCP (<see cref="NetworkGameHost"/>) and, with <c>--web-port</c>, to browsers (<see cref="WebGameHost"/>).
/// Players bind to a faction with its token. See docs/design/multiplayer.md and docs/design/browser-ui.md.
/// </summary>
public static class Program
{
    const string Usage = "usage: Pulsar4X.Server.Host (--scenario <id> | --save <path>) [--mods <dir>=<exe>/Data] [--port N=4200] [--bind <ip>=0.0.0.0 (every interface; 127.0.0.1 = this machine only)] "
        + "[--tokens <file>=server-tokens.json] [--slots 3,5 (default: every human faction)] [--seed N=12345] [--require-mod-hash]\n"
        + "       [--player \"Name:body-id\" ...] extra human factions, each on its own body (e.g. --player \"Mars Corp:mars\")\n"
        + "       [--player-species species-human] [--player-colony colony-early-earth] [--player-system system-sol] [--player-funds N=1000000] [--no-guest-pause|--guest-pause] [--max-pause-minutes N (0 = no limit)] [--halt-trigger any|majority|host] [--halt-response pause|slowdown] [--slowdown-factor 0.05] [--slowdown-seconds 120]\n"
        + "       [--no-chunks: switch off the scheduled chunks a save has] [--chunk-days N --chunk-at HH:mm [--chunk-zone ID=UTC] [--chunk-on-event ignore|PauseUntilReadyOrTimeout|slow] [--chunk-catch-up RunAll|RunOne|Skip] [--chunk-max-catch-up N] [--chunk-early-when-locked]]\n"
        + "       [--realtime-rate N (0 = off)] the persistent clock: N game seconds pass each real second and no player can stop it, the host's included (saved with the game)\n"
        + "       [--newcomer \"Name\" ...] found a new player's faction in a free system, further from the others the more advanced they are [--newcomer-jumps 3-10] [--newcomer-points-per-jump 25] [--max-players 16]\n"
        + "       [--admin-file <path> [--admin-port N=0 (OS picks)]] host console channel on 127.0.0.1; port and a per-run token are written to <path> (owner-only), never printed\n"
        + "       [--sm-consent none|all|N% (saved with the game; default: the save's own, 75% for a new game, none for an old save)] [--sm-timeout seconds=60] [--sm-empty-wait 1h|30m|90s|seconds=1h (0 = no wait)]\n"
        + "       [--save-path <file> (default: the --save file)] [--no-save-on-stop]  the game is saved there on Ctrl+C, SIGTERM and the admin Shutdown\n"
        + "       [--no-autosave | --autosave] [--autosave-interval-days N=1 (1-3650)] [--autosave-count N=3 (1-20)] [--autosave-dir <folder>]  rotating autosave at game midnight, <save>.autosave1..N beside the save file (saved with the game; the flags override the game's own setting); --autosave-dir is where it goes when there is no save file\n"
        + "       [--web-port N (0 = OS picks)] serve the browser UI at http://<this machine>:N/ [--web-bind <ip>=127.0.0.1] [--web-local-join: a browser on this machine joins without a token] [--web-newcomers: a visitor may found a faction, as --newcomer does]\n"
        + "       with --admin-file the host console can start, stop and restart the browser UI later, with or without --web-port\n"
        + "       [--host-only] the host plays no empire: every human faction is a seat for players, and the host runs the game from the host console\n"
        + "       [--new-empires on|off] players may found a new empire when they join [--new-empire-spawn fresh|premades|host] [--new-empire-premades N=4 (0-16)]\n"
        + "       [--allow-new-empires-midgame | --no-new-empires-midgame] [--new-empire-host-timeout seconds=120]  (all saved with the game; the flags override the save's own)\n"
        + "       --web-demo: a local try-out in the browser: the three-player Early Start (unless --scenario or --save says otherwise) with --web-port 8080 --web-local-join --web-newcomers, all on 127.0.0.1, tokens kept in memory";

    const string DemoScenario = "Pulsar4x.Scenario.EarlyTechMultiplayer3";
    const int DemoWebPort = 8080;

    /// <summary>The browser UI's port when the console starts it without one having been given.</summary>
    public const int DefaultWebPort = 8080;

    /// <summary>The server's recent output, which the host console shows.</summary>
    static readonly RecentLog Recent = new();

    public static int Main(string[] args)
    {
        string? scenario = null, save = null;
        string mods = Path.Combine(AppContext.BaseDirectory, "Data");
        string? bind = null, tokensPath = null;
        int? port = null; int seed = 12345;
        string webBind = WebGameHost.DefaultBindAddress; int? webPort = null; bool webLocalJoin = false, webDemo = false, webNewcomers = false;
        double? realtimeRate = null; int maxPlayers = 16, pointsPerJump = 25; var newcomerJumps = (Min: 3, Max: 10);
        var newcomers = new System.Collections.Generic.List<string>();
        string? adminFile = null; int adminPort = 0; string? savePath = null; bool noSaveOnStop = false;
        bool? autosaveOn = null; int? autosaveDays = null, autosaveCount = null; string? autosaveDir = null;
        string? smConsent = null, smEmptyWait = null; int? smTimeout = null;
        int[]? slots = null;
        bool requireModHash = false;
        bool? guestPause = null;
        bool? hostOnly = null, newEmpiresOn = null, newEmpiresMidGame = null;
        NewEmpireSpawn? newEmpireSpawn = null; int? newEmpirePremades = null, newEmpireHostTimeout = null;
        int? maxPauseMinutes = null;
        HaltTrigger? haltTrigger = null;
        HaltResponse? haltResponse = null;
        double? slowFactor = null;
        int? slowSeconds = null;
        int? chunkDays = null; string? chunkAt = null, chunkZone = null;
        ChunkEventBehaviour? chunkOnEvent = null; ChunkCatchUp? chunkCatchUp = null;
        int? chunkMaxCatchUp = null; bool chunkEarly = false, noChunks = false;   // null keeps what the game (or its save) says
        var extraPlayers = new System.Collections.Generic.List<(string Name, string Body)>();
        string pSpecies = "species-human", pColony = "colony-early-earth", pSystem = "system-sol";
        int pFunds = 1_000_000;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
                switch (args[i])
                {
                    case "--scenario": scenario = Next(); break;
                    case "--save": save = Next(); break;
                    case "--mods": mods = Next(); break;
                    case "--port": port = int.Parse(Next()); break;
                    case "--bind": bind = Next(); break;
                    case "--tokens": tokensPath = Next(); break;
                    case "--web-port": webPort = int.Parse(Next()); break;
                    case "--web-bind": webBind = Next(); break;
                    case "--web-local-join": webLocalJoin = true; break;
                    case "--web-demo": webDemo = true; break;
                    case "--web-newcomers": webNewcomers = true; break;
                    case "--newcomer": newcomers.Add(Next()); break;
                    case "--newcomer-jumps":
                    {
                        var jumps = Next().Split('-').Select(int.Parse).ToArray();
                        if (jumps.Length != 2) throw new ArgumentException("--newcomer-jumps needs MIN-MAX");
                        newcomerJumps = (jumps[0], jumps[1]);
                        break;
                    }
                    case "--newcomer-points-per-jump": pointsPerJump = int.Parse(Next()); break;
                    case "--max-players": maxPlayers = int.Parse(Next()); break;
                    case "--realtime-rate": realtimeRate = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--slots": slots = Next().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray(); break;
                    case "--seed": seed = int.Parse(Next()); break;
                    case "--require-mod-hash": requireModHash = true; break;
                    case "--no-guest-pause": guestPause = false; break;
                    case "--guest-pause": guestPause = true; break;
                    case "--halt-response": haltResponse = Enum.Parse<HaltResponse>(Next(), ignoreCase: true); break;
                    case "--slowdown-factor": slowFactor = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--slowdown-seconds": slowSeconds = int.Parse(Next()); break;
                    case "--no-chunks": noChunks = true; break;
                    case "--chunk-days": chunkDays = int.Parse(Next()); break;
                    case "--chunk-at": chunkAt = Next(); break;
                    case "--chunk-zone": chunkZone = Next(); break;
                    case "--chunk-on-event": chunkOnEvent = Enum.Parse<ChunkEventBehaviour>(Next(), ignoreCase: true); break;
                    case "--chunk-catch-up": chunkCatchUp = Enum.Parse<ChunkCatchUp>(Next(), ignoreCase: true); break;
                    case "--chunk-max-catch-up": chunkMaxCatchUp = int.Parse(Next()); break;
                    case "--chunk-early-when-locked": chunkEarly = true; break;
                    case "--halt-trigger": haltTrigger = Enum.Parse<HaltTrigger>(Next(), ignoreCase: true); break;
                    case "--max-pause-minutes": maxPauseMinutes = int.Parse(Next()); break;
                    case "--admin-file": adminFile = Next(); break;
                    case "--save-path": savePath = Next(); break;
                    case "--no-save-on-stop": noSaveOnStop = true; break;
                    case "--no-autosave": autosaveOn = false; break;
                    case "--autosave": autosaveOn = true; break;
                    case "--autosave-interval-days": autosaveDays = int.Parse(Next()); break;
                    case "--autosave-count": autosaveCount = int.Parse(Next()); break;
                    case "--autosave-dir": autosaveDir = Next(); break;
                    case "--admin-port": adminPort = int.Parse(Next()); break;
                    case "--sm-consent": smConsent = Next(); break;
                    case "--sm-timeout": smTimeout = int.Parse(Next()); break;
                    case "--sm-empty-wait": smEmptyWait = Next(); break;
                    case "--player":
                    {
                        var v = Next(); int c = v.LastIndexOf(':');
                        if (c <= 0 || c == v.Length - 1) throw new ArgumentException("--player needs \"Name:body-id\"");
                        extraPlayers.Add((v[..c], v[(c + 1)..]));
                        break;
                    }
                    case "--player-species": pSpecies = Next(); break;
                    case "--player-colony": pColony = Next(); break;
                    case "--player-system": pSystem = Next(); break;
                    case "--player-funds": pFunds = int.Parse(Next()); break;
                    case "--host-only": hostOnly = true; break;
                    case "--new-empires":
                    {
                        var v = Next();
                        newEmpiresOn = v switch { "on" => true, "off" => false, _ => throw new ArgumentException("--new-empires needs on or off") };
                        break;
                    }
                    case "--new-empire-spawn":
                        if (!NewEmpirePolicy.TryParseSpawn(Next(), out var spawnMode)) throw new ArgumentException("--new-empire-spawn needs fresh, premades or host");
                        newEmpireSpawn = spawnMode;
                        break;
                    case "--new-empire-premades": newEmpirePremades = int.Parse(Next()); break;
                    case "--allow-new-empires-midgame": newEmpiresMidGame = true; break;
                    case "--no-new-empires-midgame": newEmpiresMidGame = false; break;
                    case "--new-empire-host-timeout": newEmpireHostTimeout = int.Parse(Next()); break;
                    case "-h": case "--help": Console.WriteLine(Usage); return 0;
                    default: throw new ArgumentException($"unknown argument {args[i]}");
                }
            }
            if (webDemo)
            {
                if (scenario == null && save == null) scenario = DemoScenario;
                webPort ??= DemoWebPort;
                webLocalJoin = true;
                webNewcomers |= IPAddress.TryParse(webBind, out var demoAddress) && IPAddress.IsLoopback(demoAddress);
                bind ??= "127.0.0.1";
                port ??= 0;   // nobody has to know it, so it need not fight another server for the usual port
            }
            else tokensPath ??= "server-tokens.json";   // the demo leaves no tokens file behind
            bind ??= NetworkGameHost.DefaultBindAddress;
            port ??= NetworkGameHost.DefaultPort;
            if (!IPAddress.TryParse(webBind, out var webAddress)) throw new ArgumentException("--web-bind needs an IP address");
            if (webLocalJoin && webPort == null) throw new ArgumentException("--web-local-join needs --web-port");
            if (webLocalJoin && !IPAddress.IsLoopback(webAddress)) throw new ArgumentException("--web-local-join is only for --web-bind 127.0.0.1");
            if (webNewcomers && webPort == null) throw new ArgumentException("--web-newcomers needs --web-port");
            if (noChunks && (chunkDays != null || chunkAt != null)) throw new ArgumentException("--no-chunks cannot be combined with --chunk-days or --chunk-at");
            if ((scenario == null) == (save == null)) throw new ArgumentException("give exactly one of --scenario or --save");
            if (autosaveOn == false && (autosaveDays != null || autosaveCount != null))
                throw new ArgumentException("--no-autosave cannot be combined with --autosave-interval-days or --autosave-count");
            if (new Pulsar4X.Api.AutosaveSettings { IntervalDays = autosaveDays ?? 1, Count = autosaveCount ?? 3 }.Validate() is { } autosaveBad)
                throw new ArgumentException(autosaveBad);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        Game game;
        Pulsar4X.Engine.Entity human;
        try
        {
            if (scenario != null)
            {
                var created = GameSetup.NewFromScenario(mods, scenario, seed);
                (game, human) = (created.Game, created.Faction);
            }
            else
            {
                GameSetup.ModsPath = mods;
                (game, human) = GameSetup.LoadSave(save!);
            }
        }
        catch (Exception e)
        {
            Err("could not start: " + e.Message);
            return 2;
        }

        // The host's own faction controls the clock (start/step/speed); every other session may only pause.
        game.LocalHumanFactionId = human.Id;
        foreach (var (pname, pbody) in extraPlayers)
        {
            try
            {
                var f = GameSetup.AddHumanFaction(game, pname, new string(pname.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant(),
                    pFunds, pSpecies, pColony, pSystem, pbody);
                Out($"added human faction {f.Id} '{pname}' on {pbody}");
            }
            catch (Exception e)
            {
                Err($"could not add player '{pname}': {e.Message}");
                return 2;
            }
        }

        using var server = new EngineGameServer(game) { HostFactionId = human.Id };
        server.Newcomers = new Pulsar4X.Factions.NewcomerSettings
        {
            MinJumps = newcomerJumps.Min, MaxJumps = newcomerJumps.Max, PointsPerJump = pointsPerJump, MaxPlayers = maxPlayers,
            SpeciesId = pSpecies, ColonyId = pColony, StartingFunds = pFunds,
        };
        if (server.Newcomers.Validate() is { } newcomerProblem) { Err("newcomers: " + newcomerProblem); return 2; }
        // Host-only and new empires: saved with the game, the flags override what it was saved with.
        var empires = game.NewEmpires;
        empires = empires with
        {
            HostOnly = hostOnly ?? empires.HostOnly,
            Enabled = newEmpiresOn ?? empires.Enabled,
            AllowMidGame = newEmpiresMidGame ?? empires.AllowMidGame,
            Spawn = newEmpireSpawn ?? empires.Spawn,
            Premades = newEmpirePremades ?? (newEmpireSpawn == NewEmpireSpawn.Premades && empires.Premades == 0 ? 4 : empires.Premades),
            HostTimeoutSeconds = newEmpireHostTimeout ?? empires.HostTimeoutSeconds,
        };
        if (server.SetNewEmpirePolicy(empires) is { } empireProblem) { Err("new empires: " + empireProblem); return 2; }
        // Pre-made starts are set aside once, while the game is still at its start date (a new game, or the save the desktop
        // client writes for one); never again once they were.
        if (empires.Spawn == NewEmpireSpawn.Premades && empires.Premades > 0 && !game.PremadesSetAside && !server.ClockHasStarted)
        {
            int made = Pulsar4X.Factions.NewcomerSpawner.ReservePremades(game, server.Newcomers, empires.Premades);
            Out($"new empires: set aside {made} pre-made start(s)");
        }
        Out(empires.HostOnly ? "host-only: no faction is the host's; the host runs the game from the host console" : $"host faction: {human.Id}");
        Out("new empires: " + (empires.Enabled
            ? $"on, spawn {empires.Spawn.ToString().ToLowerInvariant()}" + (empires.Spawn == NewEmpireSpawn.Premades ? $" ({game.PremadeStarts.Count} pre-made left)" : "")
                + (empires.Spawn == NewEmpireSpawn.Host ? $" (host has {empires.HostTimeoutSeconds}s)" : "") + (empires.AllowMidGame ? ", also mid-game" : ", only before the clock first runs")
            : "off"));
        foreach (var name in newcomers)
        {
            var (id, refusal) = server.AddNewcomer(name);
            if (id == null) { Err($"could not take in newcomer '{name}': {refusal}"); return 2; }
            Out($"added newcomer faction {id}");
        }
        if (guestPause is { } gp) server.GuestsMayPause = gp;   // saved with the game (time policy)
        if (haltResponse is not null || slowFactor is not null || slowSeconds is not null)
        {
            var p2 = game.TimePolicy with
            {
                Response = haltResponse ?? game.TimePolicy.Response,
                SlowdownFactor = slowFactor ?? game.TimePolicy.SlowdownFactor,
                SlowdownRealSeconds = slowSeconds ?? game.TimePolicy.SlowdownRealSeconds,
            };
            if (p2.Validate() is { } bad) { Err("slowdown options: " + bad); return 2; }
            game.TimePolicy = p2;
        }
        // The clock mode first (persistent clock, chunks or neither), so the checks below see the policy it ends with.
        if (realtimeRate is { } rate)
            game.TimePolicy = game.TimePolicy with { RealtimeRate = rate == 0 ? null : rate };
        if (noChunks)
            game.TimePolicy = game.TimePolicy with { Chunks = null };
        if (chunkDays is not null || chunkAt is not null)
        {
            var schedule = new ChunkSchedule
            {
                GameTime = TimeSpan.FromDays(chunkDays ?? 30),
                DailyAt = chunkAt ?? "00:00",
                TimeZoneId = chunkZone ?? "UTC",
                OnEvent = chunkOnEvent ?? ChunkEventBehaviour.Ignore,
                CatchUp = chunkCatchUp ?? ChunkCatchUp.RunAll,
                MaxCatchUpChunks = chunkMaxCatchUp ?? 5,
                StartEarlyWhenAllLocked = chunkEarly,
            };
            game.TimePolicy = game.TimePolicy with { Chunks = schedule };
        }
        if (haltTrigger is { } trigger)
            game.TimePolicy = game.TimePolicy with { Trigger = trigger };
        if (maxPauseMinutes is { } mp)
        {
            var policy = server.TimePolicy with { MaxPauseRealMinutes = mp == 0 ? null : mp };
            if (policy.Validate() is { } why) { Err("--max-pause-minutes: " + why); return 2; }
            game.TimePolicy = policy;
        }
        if (game.TimePolicy.Validate() is { } policyProblem)
        {
            Err("time policy: " + policyProblem);
            return 2;
        }
        var tpol = server.TimePolicy;
        Out($"time policy: halt trigger = {tpol.Trigger}, response = {tpol.Response}"
            + (tpol.Response == HaltResponse.Slowdown ? $" (x{tpol.SlowdownFactor} for {tpol.SlowdownRealSeconds}s)" : "")
            + $", guests may pause = {tpol.GuestsMayPause}, max pause = "
            + (tpol.MaxPauseRealMinutes is { } m ? m + " min" : "none"));
        if (tpol.Chunks is { } ch)
        {
            Out($"scheduled chunks: {ch.GameTime.TotalDays:0.##} game days daily at {ch.DailyAt} ({ch.TimeZoneId}), "
                + $"events: {ch.OnEvent}, catch-up: {ch.CatchUp} (max {ch.MaxCatchUpChunks}), early when locked: {ch.StartEarlyWhenAllLocked}");
            server.StartScheduler();   // holds the clock, and runs chunks missed while down
            Out($"next chunk: {game.NextChunkUtc:u}");
        }
        if (smConsent is not null || smTimeout is not null || smEmptyWait is not null)
        {
            var sm = game.SmConsentPolicy with { TimeoutSeconds = smTimeout ?? game.SmConsentPolicy.TimeoutSeconds };
            if (smConsent is not null && !sm.TryWithThreshold(smConsent, out sm)) { Err("--sm-consent: use none, all or N% (1-100)"); return 2; }
            if (smEmptyWait is not null && !sm.TryWithEmptyWait(smEmptyWait, out sm)) { Err("--sm-empty-wait: use seconds or a duration like 1h, 30m, 1h30m (0 to 7 days)"); return 2; }
            if (sm.Validate() is { } smWhy) { Err("SM consent: " + smWhy); return 2; }
            game.SmConsentPolicy = sm;
        }
        var smp = game.SmConsentPolicy;
        Out("SM consent: " + smp.Mode switch { SmConsentMode.Percent => smp.Percent + "% of connected players", SmConsentMode.All => "all connected players", _ => "none" }
            + $", vote timeout {smp.TimeoutSeconds}s, empty-server wait {smp.EmptyServerWaitSeconds}s");
        if (requireModHash)
        {
            server.ExpectedModManifestHash = ModManifestHasher.ComputeForModsDirectory(mods);
            Out("mod manifest hash: " + server.ExpectedModManifestHash);
        }

        var tokens = new FactionTokenStore(tokensPath);
        foreach (var id in slots ?? game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).ToArray())
        {
            if (!game.Factions.ContainsKey(id) || id == game.GameMasterFaction.Id)
            {
                Err($"faction {id} cannot be a player slot.");
                return 2;
            }
            // The line keeps its "slot faction {id}: token ..." shape (the client reads the id from it), with the token masked: the
            // log is world-readable on some setups and gets pasted into bug reports. The tokens file is the source.
            Out($"slot faction {id}: token {FactionTokenStore.Mask(tokens.GetOrCreate(id))}  "
                + (tokensPath == null ? "(kept in memory only)" : $"(full token in {Path.GetFullPath(tokensPath)})"));
        }

        using var host = new NetworkGameHost(game, server, tokens, IPAddress.Parse(bind), port.Value);
        host.Start();
        Out($"listening on {bind}:{host.Port}. Ctrl+C to stop.");

        // The browser UI. Without --web-port it is not started, but the host console may start it later (see --admin-file).
        using var web = new WebServerController(host, server, tokens,
            new AdminWebSettings(webPort ?? DefaultWebPort, webBind, webNewcomers, webLocalJoin), Recent, (line, error) => { if (error) Err(line); else Out(line); });
        if (webPort != null && !web.Start().Success)
            return 2;   // the reason is in the log already

        // Stopping the server saves the game (Ctrl+C, SIGTERM, admin Shutdown), to --save-path or over the --save file.
        var saver = new HostedGameSaver(game, savePath ?? save);
        if (saver.DefaultPath == null) Out("no save path (started from a scenario without --save-path): stopping will not save");
        else if (noSaveOnStop) Out("--no-save-on-stop: stopping will not save");
        else Out($"saves on stop to {saver.DefaultPath}");

        // The rotating autosave: <save>.autosave1..N beside the save file. The flags override what the game was saved with.
        game.Autosaver.SaveFilePath = saver.DefaultPath;
        if (autosaveDir != null) game.Autosaver.FolderOverride = autosaveDir;
        GameAutosaver.ApplyOverrides(game, autosaveOn, autosaveDays, autosaveCount);   // validated above
        if (!game.Autosave.Enabled) Out("autosave: off");
        else if (game.Autosaver.BasePath() is { } autoBase)
            Out($"autosave: every {game.Autosave.EffectiveIntervalDays} game day(s) at midnight, keeping {game.Autosave.EffectiveCount}: {autoBase}.autosave1..{game.Autosave.EffectiveCount}");
        else Out("autosave: on, but there is no save file or --autosave-dir, so nothing will be autosaved");

        if (tpol.RealtimeRate is { } persistent)
        {
            server.StartScheduler();
            Out($"persistent clock: running, {persistent} game seconds each real second");
        }

        var stop = new ManualResetEventSlim();       // not disposed: signal handlers may still touch them at exit
        var finished = new ManualResetEventSlim();

        // The host console's admin channel: loopback only, its own port, a token minted now and handed over in a file.
        AdminControlHost? admin = null;
        if (adminFile != null)
        {
            try
            {
                admin = new AdminControlHost(server, host.GetLobby, adminPort)
                {
                    SaveHandler = p => saver.Save(p),
                    NewcomerHandler = name =>
                    {
                        var (id, _, refusal) = host.AddNewcomer(name);
                        Out(id is { } founded ? $"the host console founded newcomer faction {founded}" : $"the host console's newcomer was refused: {refusal}");
                        return (id, refusal);
                    },
                    WebStatusHandler = web.Status,
                    WebControlHandler = web.Control,
                    JoinTicketHandler = web.JoinTicket,
                    // Save first; exit only when that worked (the console can still kill the process if it must).
                    ShutdownHandler = () =>
                    {
                        var r = saver.DefaultPath == null ? new HostedGameSaver.Result(true, null, null) : saver.Save(resume: false);
                        if (r.Success) { savedForStop = true; _ = System.Threading.Tasks.Task.Delay(250).ContinueWith(_ => stop.Set()); }   // after the reply goes out
                        return r;
                    },
                };
                admin.Start();
                admin.WriteHandoffFile(adminFile, host.Port);
                var console = admin;
                server.HostConsoleOnline = () => console.ConsoleConnected;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
            {
                Err("could not start the admin channel: " + e.Message);
                admin?.Dispose();
                host.Dispose();
                return 2;
            }
            Out($"admin channel on 127.0.0.1:{admin.Port} (port and token in {Path.GetFullPath(adminFile)})");
        }

        // The discovery file: a client on this computer finds this server by it (its build, ports, how to start it again).
        // Kept up to date when the host console starts or stops the browser UI; removed when the server stops.
        string discoveryDir = ServerDiscovery.DefaultDirectory();
        string? gameName = null;
        try { gameName = host.GetLobby().GameName; } catch (Exception) { }
        var discovery = new ServerDiscoveryRecord
        {
            Pid = Environment.ProcessId,
            ProcessStartUtc = ProcessStartUtc(),
            StartedUtc = DateTime.UtcNow,
            Version = System.Reflection.Assembly.GetEntryAssembly()?
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion,
            GamePort = host.Port,
            Bind = bind,
            GameName = gameName,
            Save = save != null ? Path.GetFullPath(save) : null,
            Scenario = scenario,
            WebDemo = webDemo,
            Args = args,
            ExecutablePath = Environment.ProcessPath,
            EntryAssembly = System.Reflection.Assembly.GetEntryAssembly()?.Location,
            ViaDotnet = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Equals("dotnet", StringComparison.OrdinalIgnoreCase),
            WorkingDirectory = Environment.CurrentDirectory,
            AdminFile = adminFile != null ? Path.GetFullPath(adminFile) : null,
        };
        var discoveryGate = new object();
        bool discoveryRemoved = false;
        void WriteDiscovery()
        {
            lock (discoveryGate)
            {
                if (discoveryRemoved) return;
                var webSettings = web.Settings;
                discovery = web.Port is { } servedPort
                    ? discovery with { WebPort = servedPort, WebBind = webSettings.Bind, WebUrl = ServerDiscovery.WebUrlFor(webSettings.Bind, servedPort) }
                    : discovery with { WebPort = null, WebBind = null, WebUrl = null };
                try { ServerDiscovery.Write(discoveryDir, discovery); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Err("could not write the discovery file: " + e.Message); }
            }
        }
        void RemoveDiscovery()
        {
            lock (discoveryGate)
            {
                discoveryRemoved = true;
                ServerDiscovery.Delete(discoveryDir, Environment.ProcessId);
            }
        }
        web.StateChanged += WriteDiscovery;
        WriteDiscovery();

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
        // Windows close / any other runtime exit: let the save below finish first (bounded).
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { stop.Set(); finished.Wait(TimeSpan.FromSeconds(60)); RemoveDiscovery(); };
        // SIGTERM and SIGINT stop the server through the same save-then-exit path instead of the runtime's default exit.
        using var term = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Set(); });
        using var intr = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; stop.Set(); });
        // The server outlives the client that launched it: a parent that crashes or closes its terminal must not take the
        // game down. Only Ctrl+C, SIGTERM, the admin Shutdown or a kill stop it.
        using var hup = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = true);
        stop.Wait();

        int code = 0;
        if (!savedForStop && !noSaveOnStop && saver.DefaultPath != null)
        {
            Out("stopping: saving the game ...");
            var r = saver.Save(resume: false);
            if (r.Success) Out($"saved to {r.Path}");
            else { Err("save on stop failed: " + r.Error); code = 1; }
        }
        else if (!savedForStop) game.TimePulse.PauseTime();
        else Out($"saved to {saver.DefaultPath}");
        if (!game.Autosaver.WaitIdle(TimeSpan.FromSeconds(30))) Err("an autosave was still being written at exit");
        Thread.Sleep(100);   // let the admin Shutdown reply reach the console
        RemoveDiscovery();
        admin?.Dispose();
        host.Dispose();   // closes every client, browsers included, so the web host has nobody left to wait for
        web.Dispose();
        if (adminFile != null) { try { File.Delete(adminFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        Out("stopped.");
        finished.Set();
        return code;
    }

    static volatile bool savedForStop;

    static DateTime? ProcessStartUtc()
    {
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            return self.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    // Console output that cannot kill the server: when the launching client dies, its end of a redirected stdout/stderr
    // pipe closes and further writes throw. The game keeps running regardless.
    static void Out(string line) { Recent.Add(line); try { Console.Out.WriteLine(line); Console.Out.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }
    static void Err(string line) { Recent.Add(line, isError: true); try { Console.Error.WriteLine(line); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }
}
