using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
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
        + "[--tokens <file>=server-tokens.json] [--slots 3,5 (default: the human faction)] [--seed N=12345] [--require-mod-hash]";

    public static int Main(string[] args)
    {
        string? scenario = null, save = null;
        string mods = Path.Combine(AppContext.BaseDirectory, "Data");
        string bind = "127.0.0.1", tokensPath = "server-tokens.json";
        int port = 4200, seed = 12345;
        int[]? slots = null;
        bool requireModHash = false;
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

        using var server = new EngineGameServer(game);
        if (requireModHash)
        {
            var folders = Directory.Exists(mods) ? Directory.GetDirectories(mods) : Array.Empty<string>();
            server.ExpectedModManifestHash = ModManifestHasher.Compute(folders);
            Console.WriteLine("mod manifest hash: " + server.ExpectedModManifestHash);
        }

        var tokens = new FactionTokenStore(tokensPath);
        foreach (var id in slots ?? new[] { human.Id })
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
