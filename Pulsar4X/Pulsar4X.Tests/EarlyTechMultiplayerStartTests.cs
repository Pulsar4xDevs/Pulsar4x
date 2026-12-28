using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// "Early Start (Multiplayer, 3 players)": the Early Tech Start with three human companies on Earth, each with the
/// single-player start, all of them joinable slots when the game is hosted.
/// </summary>
[TestFixture]
public class EarlyTechMultiplayerStartTests
{
    const string Mp3 = "Pulsar4x.Scenario.EarlyTechMultiplayer3";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const int Seed = 12345678;

    /// <summary>The New Game wizard's quickstart for <paramref name="scenario"/> (the client path, also New Game/Host).</summary>
    internal static (Game game, Entity player) StartGame() => Start(Mp3);

    static (Game game, Entity player) Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, Seed);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        return (result!.Value.game, result.Value.faction);
    }

    static List<int> Humans(Game game) => game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).ToList();

    static List<Entity> Owned<T>(Game game, int factionId) where T : BaseDataBlob
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<T>()).Where(e => e.FactionOwnerID == factionId).OrderBy(e => e.Id).ToList();

    static string Stock(Entity holder, FactionInfoDB info)
    {
        var storage = (holder.TryGetDataBlob<CargoStorageDB>(out var gdb1) ? gdb1 : throw new System.Collections.Generic.KeyNotFoundException(nameof(CargoStorageDB)));
        return string.Join(",", info.Data.CargoGoods.GetAll().Values
            .Select(c => (c.Name, Units: storage.GetUnitsStored(c, includeEscro: false)))
            .Where(c => c.Units != 0).OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name + "=" + c.Units));
    }

    /// <summary>Everything a player's start is made of, as comparable lines (no ids, no colony name).</summary>
    static List<string> Kit(Game game, Entity faction)
    {
        var info = (faction.TryGetDataBlob<FactionInfoDB>(out var gdb2) ? gdb2 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
        var lines = new List<string>
        {
            "funds " + info.Money.GetCurrentFunds(),
            "species " + info.Species.Count,
            "known systems " + string.Join(",", info.KnownSystems),
            "ship designs " + string.Join(",", info.ShipDesigns.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            "component designs " + string.Join(",", info.ComponentDesigns.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            "techs " + string.Join(",", info.Data.Techs.Values.Where(t => t.Level > 0).OrderBy(t => t.UniqueID, StringComparer.Ordinal).Select(t => t.UniqueID + ":" + t.Level)),
            "researchable " + string.Join(",", info.Data.Techs.Keys.Where(info.Data.IsResearchable).OrderBy(k => k, StringComparer.Ordinal)),
            "goods (by name; generated ids differ per faction) " + string.Join(",", info.Data.CargoGoods.GetAll().Values.Select(c => c.Name).OrderBy(k => k, StringComparer.Ordinal)),
            "industry types " + string.Join(",", info.Data.IndustryTypes.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            "commanders " + Owned<CommanderDB>(game, faction.Id).Count,
        };
        foreach (var colony in Owned<ColonyInfoDB>(game, faction.Id))
        {
            var ci = (colony.TryGetDataBlob<ColonyInfoDB>(out var gdb3) ? gdb3 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ColonyInfoDB)));
            lines.Add($"colony on {(ci.PlanetEntity.TryGetDataBlob<NameDB>(out var gdb4) ? gdb4 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName}: pop {ci.Population.Values.Sum()}");
            lines.Add("  installations " + string.Join(",", (colony.TryGetDataBlob<ComponentInstancesDB>(out var gdb5) ? gdb5 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ComponentInstancesDB))).ComponentsByDesign
                .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "x" + kv.Value.Count)));
            lines.Add("  cargo " + Stock(colony, info));
        }
        foreach (var fleet in Owned<Pulsar4X.Fleets.FleetDB>(game, faction.Id).Where(f => f.Id != faction.Id))
            lines.Add("fleet " + (fleet.TryGetDataBlob<NameDB>(out var gdb6) ? gdb6 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName);
        foreach (var ship in Owned<ShipInfoDB>(game, faction.Id))
            lines.Add($"ship {(ship.TryGetDataBlob<NameDB>(out var gdb7) ? gdb7 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName} {(ship.TryGetDataBlob<ShipInfoDB>(out var gdb8) ? gdb8 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID} cargo {Stock(ship, info)}");
        foreach (var (otherId, stance) in info.Stances.OrderBy(kv => kv.Key))
        {
            if (game.IsHumanFaction(otherId)) continue;
            lines.Add($"stance {(game.Factions[otherId].TryGetDataBlob<NameDB>(out var gdb9) ? gdb9 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName} {stance}");
        }
        return lines;
    }

    [Test]
    public void Scenario_IsDiscovered_ListedButNotTheDefault_AndLoads()
    {
        var discovered = new ModLoader().DiscoverScenarios(new[] { "Data/scenarios" });
        Assert.That(discovered, Does.ContainKey(Mp3));
        var manifest = discovered[Mp3];
        Assert.That(manifest.ScenarioName, Is.EqualTo("Early Start (Multiplayer, 3 players)"));
        Assert.That(manifest.DefaultEnabled, Is.False, "not picked as the default start");
        Assert.That(manifest.RequiredScenarios, Is.EqualTo(new[] { EarlyTech }), "an overlay on the Early Tech Start");

        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), Mp3);
        Assert.That(store.ScenarioNamespace, Is.EqualTo(Mp3));
        Assert.That(store.ScenarioDefaultStart!.Colony, Is.EqualTo("colony-early-earth"), "the Early Tech start colony");
        Assert.That(store.ScenarioDefaultStart.AdditionalPlayers!.Select(p => p.FactionName), Is.EqualTo(new[] { "Orbital Frontier Corp", "Meridian Space Works" }));

        // The default scenario is still the Early Tech Start.
        var defaultStore = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path));
        Assert.That(defaultStore.ScenarioNamespace, Is.EqualTo(EarlyTech));
    }

    [Test]
    public void NewGame_HasExactlyThreeHumanFactions_EachWithItsOwnEarthColony()
    {
        var (game, player) = Start(Mp3);
        var humans = Humans(game);
        Assert.That(humans, Has.Count.EqualTo(3));
        Assert.That(game.LocalHumanFactionId, Is.EqualTo(player.Id), "the first company is the host's");
        Assert.That(game.AdditionalHumanFactionIds, Has.Count.EqualTo(2));
        Assert.That(humans.Select(id => (game.Factions[id].TryGetDataBlob<NameDB>(out var gdb10) ? gdb10 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName),
            Is.EquivalentTo(new[] { "United Earth Corp", "Orbital Frontier Corp", "Meridian Space Works" }));

        var earthColonies = humans.Select(id => Owned<ColonyInfoDB>(game, id).Single()).ToList();
        Assert.That(earthColonies.Select(c => (c.TryGetDataBlob<ColonyInfoDB>(out var gdb11) ? gdb11 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity).Distinct().Count(), Is.EqualTo(1), "all on the same body");
        Assert.That(((earthColonies[0].TryGetDataBlob<ColonyInfoDB>(out var gdb12) ? gdb12 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var gdb13) ? gdb13 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName, Is.EqualTo("Earth"));
        Assert.That(earthColonies.Select(c => (c.TryGetDataBlob<NameDB>(out var gdb14) ? gdb14 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName),
            Is.EquivalentTo(new[] { "Earth HQ (UEC)", "Earth HQ (OFC)", "Earth HQ (MSW)" }), "each start colony is told apart by its company");
        foreach (var colony in earthColonies)
            Assert.That((colony.TryGetDataBlob<NameDB>(out var gdb15) ? gdb15 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).GetName(colony.FactionOwnerID), Is.EqualTo((colony.TryGetDataBlob<NameDB>(out var gdb16) ? gdb16 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName));

        // The three companies trade with each other like the placed factions do.
        foreach (var a in humans)
            foreach (var b in humans.Where(b => b != a))
                Assert.That((game.Factions[a].TryGetDataBlob<FactionInfoDB>(out var gdb17) ? gdb17 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).Stances[b], Is.EqualTo(FactionStance.Friendly), $"{a} -> {b}");

        // Engine and server slot rule: every human faction is a slot (Server.Host --scenario, no --slots).
        var slots = game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).ToArray();
        Assert.That(slots, Has.Length.EqualTo(3));
        Assert.That(slots, Does.Not.Contain(game.GameMasterFaction.Id));
    }

    [Test]
    public void EachCompany_StartsWithTheEarlyTechPlayerKit()
    {
        var (single, singlePlayer) = Start(EarlyTech);
        var expected = Kit(single, singlePlayer);
        Assert.That(expected, Has.Some.StartsWith("ship Starship I early-ship-design-starship"), "sanity: the kit has the starting ship");
        Assert.That(expected, Has.Some.StartsWith("stance Americas Compact"), "sanity: the kit has the bloc stances");

        var (game, _) = Start(Mp3);
        foreach (var id in Humans(game))
        {
            // Starting ships carry the company tag, like the start colonies ("Starship I (UEC)"): compare without it.
            string tag = (game.Factions[id].TryGetDataBlob<FactionInfoDB>(out var gdb18) ? gdb18 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).Abbreviation;
            var kit = Kit(game, game.Factions[id]).Select(line => line.Replace($" ({tag}) ", " ")).ToList();
            Assert.That(kit, Is.EqualTo(expected), (game.Factions[id].TryGetDataBlob<NameDB>(out var gdb19) ? gdb19 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName);
        }
    }

    [Test]
    public void EachCompany_StartsWithItsOwnTaggedStarterShip()
    {
        var (game, _) = Start(Mp3);
        var names = Humans(game).SelectMany(id => Owned<ShipInfoDB>(game, id).Select(s => (s.TryGetDataBlob<NameDB>(out var gdb20) ? gdb20 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName)).ToList();
        Assert.That(names, Is.EquivalentTo(new[] { "Starship I (UEC)", "Starship I (OFC)", "Starship I (MSW)" }));
        foreach (var id in Humans(game))
            foreach (var ship in Owned<ShipInfoDB>(game, id))
                Assert.That((ship.TryGetDataBlob<NameDB>(out var gdb21) ? gdb21 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).GetName(id), Is.EqualTo((ship.TryGetDataBlob<NameDB>(out var gdb22) ? gdb22 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName));

        var (single, player) = Start(EarlyTech);
        Assert.That(Owned<ShipInfoDB>(single, player.Id).Select(s => (s.TryGetDataBlob<NameDB>(out var gdb23) ? gdb23 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName), Is.EqualTo(new[] { "Starship I" }),
            "the single-player start keeps its ship name");
    }

    [Test]
    public void EarlyTech_IsUnchanged_OneHumanAndTheOldColonyName()
    {
        var (game, player) = Start(EarlyTech);
        Assert.That(Humans(game), Is.EqualTo(new[] { player.Id }));
        Assert.That(game.AdditionalHumanFactionIds, Is.Empty);
        Assert.That((Owned<ColonyInfoDB>(game, player.Id).Single().TryGetDataBlob<NameDB>(out var gdb24) ? gdb24 : throw new System.Collections.Generic.KeyNotFoundException(nameof(NameDB))).DefaultName, Is.EqualTo("Earth HQ"));

        var created = GameSetup.NewFromScenario("Data", EarlyTech, Seed);
        Assert.That(created.Game.AdditionalHumanFactionIds, Is.Empty, "the headless path too");
    }

    [Test]
    public void ServerHostPath_NewFromScenario_FoundsTheSameThreeCompanies()
    {
        var created = GameSetup.NewFromScenario("Data", Mp3, Seed);
        Assert.That(Humans(created.Game), Has.Count.EqualTo(3));
        Assert.That(created.Game.LocalHumanFactionId, Is.EqualTo(created.Faction.Id));
    }

    [Test]
    public void NewGameHost_SaveListsAllThreeHumanFactions_AndTheyRunAWeek()
    {
        var (game, player) = Start(Mp3);
        string dir = Path.Combine(Path.GetTempPath(), "p4x-mp3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string save = Path.Combine(dir, "mp3.sav");
            Game.SaveToFile(game, save);
            var factions = SaveHumanFactionsReader.TryRead(save, out var error);
            Assert.That(factions, Is.Not.Null, error);
            Assert.That(factions!.StartingFactionId, Is.EqualTo(player.Id));
            Assert.That(factions.AllHumanFactionIds.OrderBy(i => i), Is.EqualTo(Humans(game)));

            var loaded = Game.LoadFromFile(save);
            Assert.That(Humans(loaded), Is.EqualTo(Humans(game)));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        // Three players on one Earth run without trouble for a week.
        Assert.DoesNotThrow(() => game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(7)));
        foreach (var id in Humans(game))
            Assert.That((Owned<ColonyInfoDB>(game, id).Single().TryGetDataBlob<ColonyInfoDB>(out var gdb25) ? gdb25 : throw new System.Collections.Generic.KeyNotFoundException(nameof(ColonyInfoDB))).Population.Values.Sum(), Is.GreaterThan(0));
    }

    [Test]
    public void AdditionalPlayers_WithoutAName_IsALoadError()
    {
        var root = Path.Combine(Path.GetTempPath(), "p4x-mp-noname-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "scenarioInfo.json"),
                "{\"ScenarioName\":\"No Name\",\"Namespace\":\"test-mp-noname\",\"RequiredMods\":[\"Pulsar4x\"],\"RequiredScenarios\":[\"" + EarlyTech
                + "\"],\"DataFiles\":[],\"DefaultStart\":{\"AdditionalPlayers\":[{\"FactionAbbreviation\":\"X\"}]}}");
            var loader = new ModLoader();
            var store = new ModDataStore();
            loader.LoadModManifest("Data/basemod/modInfo.json", store);
            var ex = Assert.Throws<ModLoadException>(() => loader.ApplyScenario(null, Path.Combine(root, "scenarioInfo.json"),
                loader.DiscoverScenarios(new[] { "Data/scenarios" }), store, loader.DiscoverSystems(new[] { "Data/systems" })));
            Assert.That(ex!.Errors.Select(e => e.Field), Does.Contain("DefaultStart.AdditionalPlayers.FactionName"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void ScenarioStartMerge_KeepsAdditionalPlayersUnlessALaterStartSetsThem()
    {
        var players = new List<ScenarioManifest.ScenarioPlayer> { new() { FactionName = "A", FactionAbbreviation = "A" } };
        var merged = ScenarioManifest.ScenarioStart.Merge(new[]
        {
            new ScenarioManifest.ScenarioStart { Species = "s", AdditionalPlayers = players },
            new ScenarioManifest.ScenarioStart { Colony = "c" },
        });
        Assert.That(merged!.AdditionalPlayers, Is.SameAs(players));
        Assert.That(ScenarioManifest.ScenarioStart.Merge(new[] { new ScenarioManifest.ScenarioStart { Species = "s" } })!.AdditionalPlayers, Is.Null);
    }
}

/// <summary>
/// The real Pulsar4X.Server.Host started on the multiplayer Early Start: three slots, and two clients join two different
/// companies. Opt-in (it spawns processes): PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST=&lt;Pulsar4X.Server.Host.dll or apphost&gt;.
/// </summary>
[TestFixture]
public class EarlyTechMultiplayerServerHostTests
{
    private string _dir = null!;
    private Process? _proc;
    private readonly System.Text.StringBuilder _output = new();

    [SetUp]
    public void Setup()
    {
        if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1" || Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST") is not { Length: > 0 })
            Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to run the server process tests.");
        _dir = Path.Combine(Path.GetTempPath(), "p4x-mp3-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        // Only ever the process this test started.
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (InvalidOperationException) { }
        _proc?.Dispose();
        try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Output() { lock (_output) return _output.ToString(); }

    [Test]
    public void ServerHost_StartsTheScenario_AndTwoClientsJoinDifferentCompanies()
    {
        string exe = Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST")!;
        string mods = Path.GetFullPath("Data");
        string tokensPath = Path.Combine(_dir, "tokens.json");
        string adminFile = Path.Combine(_dir, "admin.json");
        var psi = new ProcessStartInfo(exe.EndsWith(".dll") ? "dotnet" : exe) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _dir };
        if (exe.EndsWith(".dll")) psi.ArgumentList.Add(exe);
        foreach (var a in new[] { "--scenario", "Pulsar4x.Scenario.EarlyTechMultiplayer3", "--mods", mods, "--port", "0", "--bind", "127.0.0.1",
                     "--tokens", tokensPath, "--admin-file", adminFile })
            psi.ArgumentList.Add(a);
        _proc = Process.Start(psi)!;
        _proc.OutputDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
        _proc.ErrorDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
        _proc.BeginOutputReadLine(); _proc.BeginErrorReadLine();

        var sw = Stopwatch.StartNew();
        AdminHandoff? handoff = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(180) && (handoff = AdminChannelClient.ReadHandoff(adminFile)) == null && !_proc.HasExited) Thread.Sleep(200);
        Assert.That(handoff, Is.Not.Null, "no admin handoff file; output:\n" + Output());
        while (sw.Elapsed < TimeSpan.FromSeconds(180) && !Output().Contains("listening on")) Thread.Sleep(100);
        int port = handoff!.GamePort;

        // Three slots, one per company.
        var slotLines = Output().Split('\n').Where(l => l.StartsWith("slot faction")).ToList();
        Assert.That(slotLines, Has.Count.EqualTo(3), Output());
        var lobby = new RemoteGameServer("127.0.0.1", port).GetLobbyAsync(new CancellationTokenSource(10000).Token).GetAwaiter().GetResult();
        Assert.That(lobby, Is.Not.Null);
        Assert.That(lobby!.Slots.Select(s => s.Name), Is.EquivalentTo(new[] { "United Earth Corp", "Orbital Frontier Corp", "Meridian Space Works" }));
        Assert.That(lobby.Slots.Any(s => s.Claimed), Is.False);

        var tokens = new FactionTokenStore(tokensPath);
        Assert.That(tokens.Slots, Is.EquivalentTo(lobby.Slots.Select(s => s.FactionId)));
        string modHash = ModManifestHasher.ComputeForModsDirectory(mods);
        var guests = lobby.Slots.OrderBy(s => s.FactionId).Skip(1).ToList();   // the two companies after the host's

        using var first = new RemoteGameServer("127.0.0.1", port);
        using var second = new RemoteGameServer("127.0.0.1", port);
        var joins = new List<ConnectResult>();
        foreach (var (client, slot, name) in new[] { (first, guests[0], "Ann"), (second, guests[1], "Bob") })
        {
            var result = client.Connect(new ConnectRequest
            {
                PlayerName = name, FactionId = slot.FactionId, Credential = tokens.GetOrCreate(slot.FactionId), ModManifestHash = modHash,
            });
            Assert.That(result.Success, Is.True, result.FailureReason + "\n" + Output());
            Assert.That(result.Session.FactionId, Is.EqualTo(slot.FactionId));
            joins.Add(result);
        }
        Assert.That(joins[0].Session.FactionId, Is.Not.EqualTo(joins[1].Session.FactionId));

        // Each client gets its own company's designs, which include the Early Tech starting ship.
        Assert.That(first.GetDesignDataSnapshot(joins[0].Session)?.Json, Does.Contain("early-ship-design-starship"));
        Assert.That(second.GetDesignDataSnapshot(joins[1].Session)?.Json, Does.Contain("early-ship-design-starship"));

        var after = new RemoteGameServer("127.0.0.1", port).GetLobbyAsync(new CancellationTokenSource(10000).Token).GetAwaiter().GetResult();
        Assert.That(after!.Slots.Where(s => s.Claimed).Select(s => s.FactionId), Is.EquivalentTo(guests.Select(s => s.FactionId)));
        Assert.That(after.Slots.Single(s => s.FactionId == guests[0].FactionId).PlayerName, Is.EqualTo("Ann"));
        Assert.That(after.Slots.Single(s => s.FactionId == guests[1].FactionId).PlayerName, Is.EqualTo("Bob"));

        first.Disconnect(joins[0].Session);
        second.Disconnect(joins[1].Session);
    }
}

