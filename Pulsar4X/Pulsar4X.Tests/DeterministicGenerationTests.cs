using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// The same master seed must give the same galaxy, in any Game instance of the same process (or another one).
/// Entity ids and system GUIDs are not part of the comparison where they are not stable by design: bodies are
/// compared by name, parent name and their data, minerals by mineral name, jump points by the system they lead to.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DeterministicGenerationTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";
    static readonly int[] Seeds = { 1, 2, 3, 12345, 12345678, 987654321 };

    static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    static string NameOf(Entity? e) => e != null && e.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : "?";

    /// <summary>One line per entity, sorted, so the entity creation order and ids do not matter.</summary>
    static string Fingerprint(Game game, StarSystem system)
    {
        var mineralNames = game.StartingGameData.Minerals.Values.ToDictionary(m => m.ID, m => m.Name);
        var lines = new List<string>();
        foreach (var entity in system.GetAllEntites())
        {
            var parts = new List<string> { NameOf(entity) };
            if (entity.TryGetDataBlob<PositionDB>(out var pos))
            {
                parts.Add($"parent={NameOf(pos.Parent)}");
                parts.Add($"pos={F(pos.AbsolutePosition.X)},{F(pos.AbsolutePosition.Y)},{F(pos.AbsolutePosition.Z)}");
            }
            if (entity.TryGetDataBlob<StarInfoDB>(out var star))
                parts.Add($"star age={F(star.Age)} temp={F(star.Temperature)} lum={F(star.Luminosity)} class={star.Class} type={star.SpectralType} sub={star.SpectralSubDivision} lclass={star.LuminosityClass}");
            if (entity.TryGetDataBlob<MassVolumeDB>(out var mv))
                parts.Add($"mv mass={F(mv.MassDry)} vol={F(mv.Volume_km3)} radius={F(mv.RadiusInM)} dens={F(mv.DensityDry_kgm)}");
            if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
                parts.Add($"orbit a={F(orbit.SemiMajorAxis)} e={F(orbit.Eccentricity)} i={F(orbit.Inclination)} lan={F(orbit.LongitudeOfAscendingNode)} aop={F(orbit.ArgumentOfPeriapsis)} m0={F(orbit.MeanAnomalyAtEpoch)} epoch={orbit.Epoch:O}");
            if (entity.TryGetDataBlob<SystemBodyInfoDB>(out var body))
                parts.Add($"body type={body.BodyType} ocean={body.Ocean} albedo={F(body.Albedo.Percent)} tect={body.Tectonics} tilt={F(body.AxialTilt)} mag={F(body.MagneticField)} temp={F(body.BaseTemperature)} rad={F(body.RadiationLevel)} dust={F(body.AtmosphericDust)} pop={body.SupportsPopulations} day={body.LengthOfDay} g={F(body.Gravity)}");
            if (entity.TryGetDataBlob<AtmosphereDB>(out var atmosphere))
                parts.Add("atmo=" + JsonConvert.SerializeObject(atmosphere, Formatting.None, new JsonSerializerSettings { Error = (_, e) => e.ErrorContext.Handled = true }).Length);
            if (entity.TryGetDataBlob<MineralsDB>(out var minerals))
            {
                parts.Add("layers=" + minerals.LayersGenerated);
                foreach (var (label, layer) in new[] { ("crust", minerals.Minerals), ("mantle", minerals.MantleMinerals), ("seabed", minerals.SeabedMinerals) })
                {
                    if (layer == null) continue;
                    parts.Add(label + ":" + string.Join(";", layer
                        .Select(kv => $"{mineralNames.GetValueOrDefault(kv.Key, "?")}={JsonConvert.SerializeObject(kv.Value.Amount)}/{kv.Value.HalfOriginalAmount}/{F(kv.Value.Accessibility)}")
                        .OrderBy(s => s, StringComparer.Ordinal)));
                }
            }
            if (entity.TryGetDataBlob<JumpPointDB>(out var jp))
            {
                string destination = "unlinked";
                if (jp.DestinationId > 0 && game.GlobalManager.TryGetGlobalEntityById(jp.DestinationId, out var dest))
                    destination = (dest.Manager as StarSystem)?.NameDB.DefaultName + "/" + NameOf(dest);
                parts.Add($"jump stable={jp.IsStabilized} to={destination}");
            }
            lines.Add(string.Join(" | ", parts));
        }
        lines.Sort(StringComparer.Ordinal);
        return $"system {system.NameDB.DefaultName}\n" + string.Join("\n", lines);
    }

    static StarSystem Generate(Game game, int seed, bool allMinerals)
        => game.GalaxyGen.StarSystemFactory.CreateSystem(game, "Test " + seed, seed, allMinerals);

    Game _gameA = null!;
    Game _gameB = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        // Two separate Game instances from the same seed and scenario, the second created after the first
        // has already used ids, so a counter that is not reset by a new game shows up here.
        _gameA = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        _gameB = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
    }

    [Test]
    public void SameSeed_SameSystem_InSeparateGames([ValueSource(nameof(Seeds))] int seed)
    {
        var a = Generate(_gameA, seed, true);
        var b = Generate(_gameB, seed, true);
        Assert.That(Fingerprint(_gameB, b), Is.EqualTo(Fingerprint(_gameA, a)));
    }

    [Test]
    public void SameSeed_SameSystem_TwiceInOneGame()
    {
        var a = Generate(_gameA, 777, true);
        var b = Generate(_gameA, 777, true);
        Assert.That(b.ID, Is.Not.EqualTo(a.ID), "two systems");
        Assert.That(Fingerprint(_gameA, b), Is.EqualTo(Fingerprint(_gameA, a)));
    }

    [Test]
    public void SameSeed_SameStarCount_AndStarProperties()
    {
        foreach (int seed in Seeds)
        {
            var a = Generate(_gameA, seed, false).GetAllEntitiesWithDataBlob<StarInfoDB>();
            var b = Generate(_gameB, seed, false).GetAllEntitiesWithDataBlob<StarInfoDB>();
            Assert.That(a, Is.Not.Empty);
            Assert.That(b.Count, Is.EqualTo(a.Count), $"seed {seed}");
            var starsA = a.Select(e => (e.GetDataBlob<StarInfoDB>().Temperature, e.GetDataBlob<StarInfoDB>().Luminosity, e.GetDataBlob<MassVolumeDB>().MassDry)).OrderBy(x => x).ToList();
            var starsB = b.Select(e => (e.GetDataBlob<StarInfoDB>().Temperature, e.GetDataBlob<StarInfoDB>().Luminosity, e.GetDataBlob<MassVolumeDB>().MassDry)).OrderBy(x => x).ToList();
            Assert.That(starsB, Is.EqualTo(starsA), $"seed {seed}");
        }
    }

    [Test]
    public void DifferentSeeds_GiveDifferentSystems()
    {
        var prints = new Dictionary<int, string>();
        foreach (int seed in Seeds)
        {
            // The system name is part of the fingerprint and differs by seed in this helper; compare the bodies only.
            var print = Fingerprint(_gameA, Generate(_gameA, seed, true));
            prints[seed] = string.Join("\n", print.Split('\n').Skip(1));
        }
        Assert.That(prints.Values.Distinct().Count(), Is.EqualTo(Seeds.Length), "every seed gives its own system");
    }

    static string GalaxyFingerprint(Game game)
    {
        var systems = game.Systems
            .Select(s => Fingerprint(game, s))
            .OrderBy(s => s, StringComparer.Ordinal);
        var faction = game.Factions.Values
            .Select(f => NameOf(f) + ":" + string.Join(",", f.GetDataBlob<FactionInfoDB>().KnownSystems
                .Select(id => game.Systems.First(s => s.ID == id).NameDB.DefaultName).OrderBy(n => n, StringComparer.Ordinal)))
            .OrderBy(s => s, StringComparer.Ordinal);
        return string.Join("\n---\n", systems) + "\n===\n" + string.Join("\n", faction);
    }

    [Test]
    public void SameSeedAndSettings_GiveTheSameStartingGame()
    {
        var first = GameSetup.NewFromScenario("Data", Scenario, 31337);
        var firstPrint = GalaxyFingerprint(first.Game);
        var second = GameSetup.NewFromScenario("Data", Scenario, 31337);
        var secondPrint = GalaxyFingerprint(second.Game);

        Assert.That(second.Game.Systems.Count, Is.EqualTo(first.Game.Systems.Count));
        Assert.That(secondPrint, Is.EqualTo(firstPrint));
        Assert.That(second.System.NameDB.DefaultName, Is.EqualTo(first.System.NameDB.DefaultName));
        Assert.That(NameOf(second.Body), Is.EqualTo(NameOf(first.Body)));
        Assert.That(second.Game.Systems.Select(s => s.ID), Is.EqualTo(first.Game.Systems.Select(s => s.ID)), "system ids come from the seed");
        Assert.That(second.Faction.Id, Is.EqualTo(first.Faction.Id), "entity ids restart with each new game");
        Assert.That(second.Body.Id, Is.EqualTo(first.Body.Id));
    }

    [Test]
    public void DifferentSeed_GivesADifferentGalaxy()
    {
        var first = GalaxyFingerprint(GameSetup.NewFromScenario("Data", Scenario, 31337).Game);
        var second = GalaxyFingerprint(GameSetup.NewFromScenario("Data", Scenario, 31338).Game);
        Assert.That(second, Is.Not.EqualTo(first));
    }

    [Test]
    public void QuickstartAndNewGameScreen_ShareOneDefaultSeed()
    {
        // The new-game screen starts on Pulsar4X.Client's default and quickstart uses the same constant; the engine's
        // own default for GameSettings.MasterSeed is the same number, so a settings object made by hand agrees too.
        Assert.That(Pulsar4X.Client.NewGameRequests.DefaultMasterSeed, Is.EqualTo(GameSettings.DefaultMasterSeed));
        Assert.That(new GameSettings().MasterSeed, Is.EqualTo(GameSettings.DefaultMasterSeed));
    }

    [Test]
    public void LayerRng_DoesNotDependOnEntityIds()
    {
        // The same body name in the same system seed gives the same mantle stream, whatever ids the entities got.
        var system = _gameA.Systems.First(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Count > 0);
        var body = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First();
        var first = MineralDepositFactory.LayerRng(_gameA, body, DepositLayer.Mantle).Next();
        var again = MineralDepositFactory.LayerRng(_gameA, body, DepositLayer.Mantle).Next();
        var seabed = MineralDepositFactory.LayerRng(_gameA, body, DepositLayer.Seabed).Next();
        Assert.That(again, Is.EqualTo(first));
        Assert.That(seabed, Is.Not.EqualTo(first));
        Assert.That(MineralDepositFactory.StableHash("Earth"), Is.EqualTo(MineralDepositFactory.StableHash("Earth")));
        Assert.That(MineralDepositFactory.StableHash("Earth"), Is.Not.EqualTo(MineralDepositFactory.StableHash("Mars")));
    }

    /// <summary>
    /// Guards the audit: the engine must not draw from an unseeded or wall-clock source. A new use has to be added here
    /// on purpose, with the reason it is not gameplay.
    /// </summary>
    [Test]
    public void Engine_HasNoUnseededRandomnessOutsideTheKnownCosmeticSites() => CheckEngineSources();

    static void CheckEngineSources([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
    {
        string engineDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(thisFile)!, "..", "GameEngine"));
        Assert.That(System.IO.Directory.Exists(engineDir), Is.True, engineDir);

        // file name -> why the use is fine
        var allowed = new Dictionary<string, string>
        {
            ["Player.cs"] = "password salt, security randomness",
            ["Masked.cs"] = "Masked.WithError display noise for a faction's obscured reading, never feeds the simulation (unused today)",
        };
        var patterns = new[] { "new Random()", "Random.Shared", "RandomNumberGenerator", "Environment.TickCount", "new System.Random()" };

        var found = new List<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(engineDir, "*.cs", System.IO.SearchOption.AllDirectories))
        {
            string name = System.IO.Path.GetFileName(file);
            if (allowed.ContainsKey(name)) continue;
            if (file.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar)) continue;
            int line = 0;
            foreach (var text in System.IO.File.ReadLines(file))
            {
                line++;
                string code = text.TrimStart();
                if (code.StartsWith("//")) continue;
                foreach (var pattern in patterns)
                    if (code.Contains(pattern))
                        found.Add($"{name}:{line}: {code}");
            }
        }
        Assert.That(found, Is.Empty, "unseeded randomness in the engine:\n" + string.Join("\n", found));
    }
}
