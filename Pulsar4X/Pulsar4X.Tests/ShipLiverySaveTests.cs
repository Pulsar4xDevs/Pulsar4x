using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Ship visuals 1224: the liveries a player chooses, for the faction and for one class: which wins, what is saved, what the map is told.</summary>
[TestFixture]
public class ShipLiverySaveTests
{
    static readonly ShipLiverySpec Fleet = new("#C0C0C0", "#112233", "#445566", LiveryPattern.Spine, 2, "TC");

    static FactionInfoDB Info(Game game, int factionId)
        => game.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    [Test]
    public void AClass_TakesEachPartItDoesNotChoose_FromTheFaction()
    {
        Assert.That(ShipLiverySpec.Resolve(null, null), Is.Null);
        Assert.That(ShipLiverySpec.Resolve(new ShipLiverySpec(), new ShipLiverySpec()), Is.Null);
        Assert.That(ShipLiverySpec.Resolve(null, Fleet), Is.EqualTo(Fleet));
        Assert.That(ShipLiverySpec.Resolve(new ShipLiverySpec(Accent: "#FF0000", Emblem: 0), Fleet), Is.EqualTo(Fleet with { Accent = "#FF0000", Emblem = 0 }));
        Assert.That(ShipLiverySpec.Resolve(new ShipLiverySpec(Emblem: 5), null), Is.EqualTo(new ShipLiverySpec(Emblem: 5)));
    }

    [Test]
    public void BadParts_AreNamed()
    {
        Assert.That(Fleet.Problems(), Is.Empty);
        Assert.That(new ShipLiverySpec().Problems(), Is.Empty);
        foreach (var bad in new[]
                 {
                     new ShipLiverySpec(Primary: "red"), new ShipLiverySpec(Accent: "#12345"), new ShipLiverySpec(Secondary: "#GG0000"), new ShipLiverySpec(Secondary: "# 12345"),
                     new ShipLiverySpec(Pattern: (LiveryPattern)77), new ShipLiverySpec(Emblem: 8), new ShipLiverySpec(Emblem: -1),
                     new ShipLiverySpec(CodePrefix: ""), new ShipLiverySpec(CodePrefix: "ABCDE"), new ShipLiverySpec(CodePrefix: "a!"),
                 })
            Assert.That(bad.Problems(), Has.Count.EqualTo(1), bad.ToString());
    }

    [Test]
    public void FactionAndClassLiveries_ReachTheShips_SurviveASave_AndClear()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Painted");
        int faction = kit.Faction.Id;
        var info = Info(kit.Game, faction);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction }).Session;
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var design = shipInfo.Design;
        ShipLiverySpec? Seen(Game game) => new GameProjector(game).ProjectEntity(game.GlobalManager.TryGetGlobalEntityById(ship.Id, out var e) ? e : throw new KeyNotFoundException(), faction)
            .GetView<ShipView>()!.Livery;

        Assert.That(Seen(kit.Game), Is.Null, "nothing chosen");
        Assert.That(ShipLivery.Of(faction, Seen(kit.Game)), Is.EqualTo(ShipLivery.Of(faction)), "the livery its id gives it");

        ShipLiverySpec? pushed = null;
        using var subscription = server.Subscribe(session, evt =>
        {
            if (evt.Type == GameEventType.EntityChanged && evt.EntityId == ship.Id)
                pushed = evt.Entity?.GetView<ShipView>()?.Livery;
        });
        var set = server.SubmitCommand(session, new SetFactionLiveryCommand(faction, Fleet));
        Assert.That(set.Accepted, Is.True, set.RejectionReason);
        Assert.That(info.ShipLivery, Is.EqualTo(Fleet));
        Assert.That(pushed, Is.EqualTo(Fleet), "a ship already flying is repainted at once");

        Assert.That(server.SubmitCommand(session, new SetFactionLiveryCommand(faction, Fleet with { Accent = "blue" })).Accepted, Is.False);
        Assert.That(info.ShipLivery, Is.EqualTo(Fleet), "a refused livery changes nothing");

        SaveShipDesignCommand Save(ShipLiverySpec? livery) => new(faction, design.UniqueID, design.Name,
            design.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList(), design.Armor.type.UniqueID, design.Armor.thickness,
            design.IsObsolete, design.Tanker, Livery: livery);
        int designs = info.ShipDesigns.Count;
        var own = new ShipLiverySpec(Accent: "#FF0000", Pattern: LiveryPattern.Nose);
        var saved = server.SubmitCommand(session, Save(own));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        Assert.That(info.ShipDesigns, Has.Count.EqualTo(designs), "paint alone makes no new design");
        var mixed = Fleet with { Accent = "#FF0000", Pattern = LiveryPattern.Nose };
        Assert.That(Seen(kit.Game), Is.EqualTo(mixed));
        Assert.That(pushed, Is.EqualTo(mixed));
        Assert.That(design.Clone(info).Livery, Is.EqualTo(own), "the designer's working copy has it");
        Assert.That(server.SubmitCommand(session, Save(new ShipLiverySpec(Emblem: 99))).Accepted, Is.False);
        Assert.That(server.SubmitCommand(session, Save(null)).Accepted, Is.True);
        Assert.That(design.Livery, Is.EqualTo(own), "null keeps it");

        string json = Game.Save(kit.Game);
        var loaded = Game.Load(json);
        Assert.That(Info(loaded, faction).ShipLivery, Is.EqualTo(Fleet));
        Assert.That(Info(loaded, faction).ShipDesigns[design.UniqueID].Livery, Is.EqualTo(own));
        Assert.That(Seen(loaded), Is.EqualTo(mixed));

        Assert.That(server.SubmitCommand(session, Save(new ShipLiverySpec())).Accepted, Is.True);
        Assert.That(design.Livery, Is.Null, "nothing chosen clears it");
        Assert.That(Seen(kit.Game), Is.EqualTo(Fleet), "back to the faction's");
        Assert.That(server.SubmitCommand(session, new SetFactionLiveryCommand(faction, null)).Accepted, Is.True);
        Assert.That(Seen(kit.Game), Is.Null, "back to the default");
    }

    [Test]
    public void ASaveFromBeforeLiveries_LoadsWithTheDefault()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var json = Newtonsoft.Json.Linq.JToken.Parse(Game.Save(kit.Game));
        var properties = ((Newtonsoft.Json.Linq.JContainer)json).Descendants().OfType<Newtonsoft.Json.Linq.JProperty>()
            .Where(p => p.Name is nameof(FactionInfoDB.ShipLivery) or nameof(ShipDesign.Livery)).ToList();
        foreach (var p in properties)
            p.Remove();
        var info = Info(Game.Load(json.ToString()), kit.Faction.Id);
        Assert.That(info.ShipLivery, Is.Null);
        Assert.That(info.ShipDesigns.Values.All(d => d.Livery == null), Is.True);
        Assert.That(ShipLivery.Of(kit.Faction.Id, info.ShipLivery), Is.EqualTo(ShipLivery.Of(kit.Faction.Id)));
    }
}
