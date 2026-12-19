using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>One thread count the auto-tuner tried: the wall time of one hit on the benchmark ship (the fastest timed rep).</summary>
public sealed record ThreadsTiming(int Threads, double MsPerHit);

/// <summary>One concurrency the auto-tuner tried: <paramref name="Ships"/> ships hit at once, each on <paramref name="ThreadsPerHit"/> threads.</summary>
public sealed record ShipsTiming(int Ships, int ThreadsPerHit, double HitsPerSecond);

/// <summary>
/// What <see cref="DamageEngineAutoTuner"/> measured on one machine and the damage settings it chose there. Saved as
/// <see cref="FileName"/> in the client's settings folder; Auto damage settings use it on the machine it was measured on
/// (<see cref="MatchesThisMachine"/>). Never saved in a game.
/// </summary>
public sealed class DamageTuningProfile
{
    public const string FileName = "damage-tuning.json";

    /// <summary>The machine it was measured on (<see cref="DamageEngineAutoTuner.MachineFingerprint"/>).</summary>
    public string MachineFingerprint { get; set; } = "";
    public string EngineId { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public int ProcessorCount { get; set; }
    public DateTime MeasuredUtc { get; set; }
    /// <summary>Wall time of the whole benchmark, seconds.</summary>
    public double BenchmarkSeconds { get; set; }

    /// <summary>The chosen threads per hit.</summary>
    public int ThreadsPerHit { get; set; }
    /// <summary>The chosen number of ships resolved at once.</summary>
    public int MaxConcurrentShips { get; set; }
    /// <summary>One hit at <see cref="ThreadsPerHit"/>, ms.</summary>
    public double MsPerHit { get; set; }
    /// <summary>Hits a second with the chosen pair.</summary>
    public double HitsPerSecond { get; set; }

    public List<ThreadsTiming> Threads { get; set; } = new();
    public List<ShipsTiming> Ships { get; set; } = new();

    /// <summary>True when it was measured on this machine.</summary>
    public bool MatchesThisMachine() => MachineFingerprint == DamageEngineAutoTuner.MachineFingerprint;

    /// <summary>One line for the settings window, e.g. "Auto-tuned: 1t/hit, 4 parallel ships (118 ms/hit)".</summary>
    [JsonIgnore]
    public string Summary => $"Auto-tuned: {ThreadsPerHit}t/hit, {MaxConcurrentShips} parallel ships ({MsPerHit:0} ms/hit, {HitsPerSecond:0.#} hits/s)";

    public void Save(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>The profile saved at <paramref name="path"/>, or null when there is none or it cannot be read.</summary>
    public static DamageTuningProfile? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonConvert.DeserializeObject<DamageTuningProfile>(File.ReadAllText(path)) : null;
        }
        catch (Exception e)
        {
            Console.WriteLine($"Failed to load the damage tuning profile: {e.Message}");
            return null;
        }
    }
}

/// <summary>
/// Measures a damage engine on this machine and picks <see cref="DamageTuningProfile.ThreadsPerHit"/> and
/// <see cref="DamageTuningProfile.MaxConcurrentShips"/>. A few seconds: one hit like an autocannon round on a synthetic
/// ship of about 40,000 cells (the size of a Sol Flashpoint warship), no replay; for each candidate one warm-up and
/// <see cref="Reps"/> timed resolves.
/// </summary>
public static class DamageEngineAutoTuner
{
    /// <summary>Timed resolves per candidate, after one warm-up.</summary>
    public const int Reps = 2;

    static string? _fingerprint;

    /// <summary>This machine: OS, architecture, processor count and CPU model (when the OS tells it).</summary>
    public static string MachineFingerprint => _fingerprint ??= string.Join(" | ",
        OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Other",
        RuntimeInformation.OSArchitecture, Environment.ProcessorCount, CpuModel());

    static string CpuModel()
    {
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
            {
                var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                if (line != null && line.IndexOf(':') is var colon and >= 0)
                    return line[(colon + 1)..].Trim();
            }
            if (OperatingSystem.IsWindows())
                return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown CPU";
        }
        catch (Exception)
        {
            // An unreadable model just leaves it out of the fingerprint.
        }
        return "unknown CPU";
    }

    /// <summary>
    /// Benchmarks <paramref name="engineId"/> from <paramref name="registry"/> and returns the profile (not saved).
    /// Threads per hit: 1, 2, 4 and, with 8 or more cores, 8; the fastest single hit wins. Ships at once: 1, 2, min(4, cores/2)
    /// and min(6, cores/2), each ship on 1 thread; the most hits a second wins. The chosen pair is whichever of
    /// (fastest threads, 1 ship), (1 thread, best ships) and, when the fastest thread count is above 1, (fastest threads,
    /// as many ships as fit the cores) gives the most hits a second.
    /// </summary>
    public static DamageTuningProfile Run(DamageEngineRegistry registry, string engineId, IReadOnlyList<MaterialProfile>? materialLibrary = null)
    {
        var total = Stopwatch.StartNew();
        int cores = Math.Max(1, Environment.ProcessorCount);
        var scene = BenchmarkScene(materialLibrary);

        var profile = new DamageTuningProfile
        {
            MachineFingerprint = MachineFingerprint,
            ProcessorCount = cores,
            MeasuredUtc = DateTime.UtcNow,
        };

        // The first resolves in a process are slower (JIT tiers, caches): warm up before anything is timed, or the first candidate loses.
        var warm = Create(registry, engineId, 1);
        try
        {
            for (int i = 0; i < 3; i++)
                Resolve(warm, scene);
        }
        finally
        {
            (warm as IDisposable)?.Dispose();
        }

        var threadCounts = new List<int> { 1, 2, 4 };
        if (cores >= 8)
            threadCounts.Add(Math.Min(8, cores));
        foreach (int threads in threadCounts.Where(t => t <= cores).Distinct())
        {
            var engine = Create(registry, engineId, threads);
            try
            {
                profile.EngineId = engine.Info.Id;
                profile.EngineVersion = engine.Info.Version;
                Resolve(engine, scene);
                // The fastest rep: a slower one is noise (another process, the clock ramping up), not the engine.
                double best = double.MaxValue;
                for (int rep = 0; rep < Reps; rep++)
                {
                    var watch = Stopwatch.StartNew();
                    Resolve(engine, scene);
                    best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                }
                profile.Threads.Add(new ThreadsTiming(threads, best));
            }
            finally
            {
                (engine as IDisposable)?.Dispose();
            }
        }

        foreach (int ships in new[] { 1, 2, Math.Min(4, cores / 2), Math.Min(6, cores / 2) }.Where(n => n >= 1).Distinct())
            profile.Ships.Add(new ShipsTiming(ships, 1, HitsPerSecond(registry, engineId, scene, ships, 1)));

        var fastest = profile.Threads.OrderBy(t => t.MsPerHit).First();
        var mostShips = profile.Ships.OrderByDescending(s => s.HitsPerSecond).First();
        var options = new List<ShipsTiming> { new(1, fastest.Threads, 1000 / fastest.MsPerHit), mostShips };
        int fitting = Math.Min(mostShips.Ships, cores / fastest.Threads);
        if (fastest.Threads > 1 && fitting > 1)
        {
            var both = new ShipsTiming(fitting, fastest.Threads, HitsPerSecond(registry, engineId, scene, fitting, fastest.Threads));
            profile.Ships.Add(both);
            options.Add(both);
        }

        var chosen = options.OrderByDescending(o => o.HitsPerSecond).First();
        profile.ThreadsPerHit = chosen.ThreadsPerHit;
        profile.MaxConcurrentShips = chosen.Ships;
        profile.HitsPerSecond = chosen.HitsPerSecond;
        profile.MsPerHit = profile.Threads.First(t => t.Threads == chosen.ThreadsPerHit).MsPerHit;
        profile.BenchmarkSeconds = total.Elapsed.TotalSeconds;
        return profile;
    }

    /// <summary>Hits a second with <paramref name="ships"/> copies of the benchmark ship hit at once, each on its own engine of <paramref name="threads"/> threads.</summary>
    static double HitsPerSecond(DamageEngineRegistry registry, string engineId, ShipScene scene, int ships, int threads)
    {
        var engines = Enumerable.Range(0, ships).Select(_ => Create(registry, engineId, threads)).ToArray();
        try
        {
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = ships };
            Parallel.For(0, ships, parallel, i => Resolve(engines[i], scene));
            var watch = Stopwatch.StartNew();
            for (int rep = 0; rep < Reps; rep++)
                Parallel.For(0, ships, parallel, i => Resolve(engines[i], scene));
            return ships * Reps / watch.Elapsed.TotalSeconds;
        }
        finally
        {
            foreach (var engine in engines)
                (engine as IDisposable)?.Dispose();
        }
    }

    static IDamageEngine Create(DamageEngineRegistry registry, string engineId, int threads)
        => registry.Create(engineId, new DamageEngineContext(
            new Dictionary<string, string> { [DamageService.ThreadsOptionKey] = threads.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            threads));

    /// <summary>One autocannon-like round (0.3 kg tungsten at 2 km/s) into the bow of a fresh copy of the benchmark ship.</summary>
    static void Resolve(IDamageEngine engine, ShipScene scene)
    {
        var hit = new KineticHit(new ImpactGeometry(null, new Vec3d(scene.Slices[0].WidthM / 2, 0.5, 0), new Vec3d(-1, 0, 0)),
            0.3, new Vec3d(-2000, 0, 0), null, 0.01, "autotune");
        var batch = new DamageBatch("autotune", 0x5EED, new DamageEvent[] { hit }, DateTime.UnixEpoch);
        var budget = new DamageBudget(Replay: new ReplayBudget(ReplayDetail.None));
        using var prepared = engine.PrepareScene(scene, null);
        var result = engine.Info.Has(DamageCaps.Deferred)
            ? engine.ResolveAsync(prepared, batch, budget).GetAwaiter().GetResult()
            : engine.Resolve(prepared, batch, budget);
        if (result.Status == DamageStatus.Failed)
            throw new InvalidOperationException($"Damage engine '{engine.Info.Id}' failed the benchmark hit: {result.Message}");
    }

    /// <summary>
    /// The benchmark ship: a 52 m × 15 m warship plan (7.5 m deep) with an armour shell, a structural keel, and a row of
    /// machinery, electronics, crew and cargo bays with fuel tanks. SandSim grids it at about 40,000 cells.
    /// </summary>
    public static ShipScene BenchmarkScene(IReadOnlyList<MaterialProfile>? materialLibrary = null)
    {
        const double length = 52, beam = 15, depth = 7.5;
        double x0 = -length / 2, y0 = -beam / 2;
        var materials = new List<MaterialProfile>
        {
            new("armor:stainless-steel", 8000, 500, 16, 1700, 2.5e8, 5.5e8, 200, 0.6),
            new("aluminium", 2700, 900, 205, 933, 9.5e7, 1.1e8, 30, 0.9),
            new("component:machinery", 4500, 600, 40, 1600, 2.0e8, 3.5e8, 150),
            new("component:electronics", 2200, 800, 30, 1200, 8.0e7, 1.2e8, 60),
            new("contents:methalox", 900, 2000, 0.2, 90, 0, 0, 0),
        };

        var blocks = new List<SceneBlock>
        {
            new("armor.hull", BlockShape.RectangleShell, new Rect2d(x0, y0, length, beam), "armor:stainless-steel", BondKind.Welded, BlockContents.Armor, 120_000, ThicknessM: 0.3),
            new("structure.keel", BlockShape.Rectangle, new Rect2d(x0 + 1, -0.5, length - 2, 1), "aluminium", BondKind.Welded, BlockContents.Structure, 40_000),
        };
        string[] kinds = { "machinery", "electronics", "crew", "cargo", "fuel", "machinery", "electronics", "fuel" };
        double bay = (length - 2) / kinds.Length;
        for (int i = 0; i < kinds.Length; i++)
        {
            foreach (int side in new[] { -1, 1 })
            {
                var bounds = new Rect2d(x0 + 1 + i * bay + 0.2, side < 0 ? y0 + 0.6 : 0.8, bay - 0.4, beam / 2 - 1.4);
                string slot = $"slot.{i}.{(side < 0 ? "port" : "starboard")}";
                var block = kinds[i] switch
                {
                    "machinery" => new SceneBlock(slot, BlockShape.Rectangle, bounds, "component:machinery", BondKind.Bolted, BlockContents.Machinery, 30_000),
                    "electronics" => new SceneBlock(slot, BlockShape.Rectangle, bounds, "component:electronics", BondKind.Bolted, BlockContents.Electronics, 8_000),
                    "crew" => new SceneBlock(slot, BlockShape.RectangleShell, bounds, "aluminium", BondKind.Welded, BlockContents.Crew, 6_000, ThicknessM: 0.1),
                    "cargo" => new SceneBlock(slot, BlockShape.RectangleShell, bounds, "aluminium", BondKind.Welded, BlockContents.Cargo, 10_000, ThicknessM: 0.1),
                    _ => new SceneBlock(slot, BlockShape.CircleShell, bounds, "aluminium", BondKind.Welded, BlockContents.Fuel, 20_000,
                        ThicknessM: 0.08, RadiusM: Math.Min(bounds.Width, bounds.Height) / 2),
                };
                blocks.Add(block);
            }
        }

        var outline = new List<Vec2d>
        {
            new(x0, y0), new(x0 + length - 4, y0), new(x0 + length, 0), new(x0 + length - 4, -y0), new(x0, -y0),
        };
        var slice = new SceneSlice("plan", length, beam, depth, outline, blocks);
        var scene = new ShipScene("autotune-benchmark", 1, "autotune-benchmark-v1", materials, new[] { slice }, 1.0);
        // DamageSim3D needs the game's material library (stainless and the rest); SandSim and simple ignore it.
        return materialLibrary == null ? scene : scene with { MaterialLibrary = materialLibrary };
    }
}
