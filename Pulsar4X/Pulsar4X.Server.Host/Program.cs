using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Server.Host;

/// <summary>
/// Headless Pulsar4X server. Runs one <see cref="Game"/> behind an <see cref="EngineGameServer"/> and
/// serves it over TCP (<see cref="NetworkGameHost"/>). Players bind to a faction with its token.
/// See docs/design/multiplayer.md.
/// </summary>
public static class Program
{
    const string Usage = "usage: Pulsar4X.Server.Host (--scenario <id> | --save <path>) [--mods <dir>=<exe>/Data] [--port N=4200] [--bind <ip>=127.0.0.1] "
        + "[--tokens <file>=server-tokens.json] [--slots 3,5 (default: every human faction)] [--seed N=12345] [--require-mod-hash]\n"
        + "       [--player \"Name:body-id\" ...] extra human factions, each on its own body (e.g. --player \"Mars Corp:mars\")\n"
        + "       [--player-species species-human] [--player-colony colony-early-earth] [--player-system system-sol] [--player-funds N=1000000] [--no-guest-pause|--guest-pause] [--max-pause-minutes N (0 = no limit)] [--halt-trigger any|majority|host] [--halt-response pause|slowdown] [--slowdown-factor 0.05] [--slowdown-seconds 120]\n"
        + "       [--chunk-days N --chunk-at HH:mm [--chunk-zone ID=UTC] [--chunk-on-event ignore|PauseUntilReadyOrTimeout|slow] [--chunk-catch-up RunAll|RunOne|Skip] [--chunk-max-catch-up N] [--chunk-early-when-locked]]";

    public static int Main(string[] args)
    {
        string? scenario = null, save = null;
        string mods = Path.Combine(AppContext.BaseDirectory, "Data");
        string bind = "127.0.0.1", tokensPath = "server-tokens.json";
        int port = 4200, seed = 12345;
        int[]? slots = null;
        bool requireModHash = false;
        bool? guestPause = null;
        int? maxPauseMinutes = null;
        HaltTrigger? haltTrigger = null;
        HaltResponse? haltResponse = null;
        double? slowFactor = null;
        int? slowSeconds = null;
        int? chunkDays = null; string? chunkAt = null, chunkZone = null;
        ChunkEventBehaviour? chunkOnEvent = null; ChunkCatchUp? chunkCatchUp = null;
        int? chunkMaxCatchUp = null; bool chunkEarly = false;   // null keeps what the game (or its save) says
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
                    case "--slots": slots = Next().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray(); break;
                    case "--seed": seed = int.Parse(Next()); break;
                    case "--require-mod-hash": requireModHash = true; break;
                    case "--no-guest-pause": guestPause = false; break;
                    case "--guest-pause": guestPause = true; break;
                    case "--halt-response": haltResponse = Enum.Parse<HaltResponse>(Next(), ignoreCase: true); break;
                    case "--slowdown-factor": slowFactor = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--slowdown-seconds": slowSeconds = int.Parse(Next()); break;
                    case "--chunk-days": chunkDays = int.Parse(Next()); break;
                    case "--chunk-at": chunkAt = Next(); break;
                    case "--chunk-zone": chunkZone = Next(); break;
                    case "--chunk-on-event": chunkOnEvent = Enum.Parse<ChunkEventBehaviour>(Next(), ignoreCase: true); break;
                    case "--chunk-catch-up": chunkCatchUp = Enum.Parse<ChunkCatchUp>(Next(), ignoreCase: true); break;
                    case "--chunk-max-catch-up": chunkMaxCatchUp = int.Parse(Next()); break;
                    case "--chunk-early-when-locked": chunkEarly = true; break;
                    case "--halt-trigger": haltTrigger = Enum.Parse<HaltTrigger>(Next(), ignoreCase: true); break;
                    case "--max-pause-minutes": maxPauseMinutes = int.Parse(Next()); break;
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
                    case "-h": case "--help": Console.WriteLine(Usage); return 0;
                    default: throw new ArgumentException($"unknown argument {args[i]}");
                }
            }
            if ((scenario == null) == (save == null)) throw new ArgumentException("give exactly one of --scenario or --save");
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
            Console.Error.WriteLine("could not start: " + e.Message);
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
                Console.WriteLine($"added human faction {f.Id} '{pname}' on {pbody}");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"could not add player '{pname}': {e.Message}");
                return 2;
            }
        }

        using var server = new EngineGameServer(game) { HostFactionId = human.Id };
        if (guestPause is { } gp) server.GuestsMayPause = gp;   // saved with the game (time policy)
        if (haltResponse is not null || slowFactor is not null || slowSeconds is not null)
        {
            var p2 = game.TimePolicy with
            {
                Response = haltResponse ?? game.TimePolicy.Response,
                SlowdownFactor = slowFactor ?? game.TimePolicy.SlowdownFactor,
                SlowdownRealSeconds = slowSeconds ?? game.TimePolicy.SlowdownRealSeconds,
            };
            if (p2.Validate() is { } bad) { Console.Error.WriteLine("slowdown options: " + bad); return 2; }
            game.TimePolicy = p2;
        }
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
            if (policy.Validate() is { } why) { Console.Error.WriteLine("--max-pause-minutes: " + why); return 2; }
            game.TimePolicy = policy;
        }
        if (game.TimePolicy.Validate() is { } policyProblem)
        {
            Console.Error.WriteLine("time policy: " + policyProblem);
            return 2;
        }
        var tpol = server.TimePolicy;
        Console.WriteLine($"time policy: halt trigger = {tpol.Trigger}, response = {tpol.Response}"
            + (tpol.Response == HaltResponse.Slowdown ? $" (x{tpol.SlowdownFactor} for {tpol.SlowdownRealSeconds}s)" : "")
            + $", guests may pause = {tpol.GuestsMayPause}, max pause = "
            + (tpol.MaxPauseRealMinutes is { } m ? m + " min" : "none"));
        if (tpol.Chunks is { } ch)
        {
            Console.WriteLine($"scheduled chunks: {ch.GameTime.TotalDays:0.##} game days daily at {ch.DailyAt} ({ch.TimeZoneId}), "
                + $"events: {ch.OnEvent}, catch-up: {ch.CatchUp} (max {ch.MaxCatchUpChunks}), early when locked: {ch.StartEarlyWhenAllLocked}");
            server.StartScheduler();   // holds the clock, and runs chunks missed while down
            Console.WriteLine($"next chunk: {game.NextChunkUtc:u}");
        }
        if (requireModHash)
        {
            server.ExpectedModManifestHash = ModManifestHasher.ComputeForModsDirectory(mods);
            Console.WriteLine("mod manifest hash: " + server.ExpectedModManifestHash);
        }

        var tokens = new FactionTokenStore(tokensPath);
        foreach (var id in slots ?? game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).ToArray())
        {
            if (!game.Factions.ContainsKey(id) || id == game.GameMasterFaction.Id)
            {
                Console.Error.WriteLine($"faction {id} cannot be a player slot.");
                return 2;
            }
            Console.WriteLine($"slot faction {id}: token {tokens.GetOrCreate(id)}  (stored in {Path.GetFullPath(tokensPath)})");
        }

        using var host = new NetworkGameHost(game, server, tokens, IPAddress.Parse(bind), port);
        host.Start();
        Console.WriteLine($"listening on {bind}:{host.Port}. Ctrl+C to stop.");

        using var stop = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Set();
        stop.Wait();
        return 0;
    }
}
