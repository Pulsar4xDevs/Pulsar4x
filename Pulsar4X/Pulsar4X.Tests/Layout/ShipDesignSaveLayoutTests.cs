using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>Saving a ship design stores its layout, with the style, pins and layout rules the designer sent; house layout styles
/// are saved on the faction. Both survive a save.</summary>
[TestFixture]
public class ShipDesignSaveLayoutTests : ApiTestBase
{
    FactionInfoDB Info(PlayerSession session) => _game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    (string ComponentId, string ArmorId) SetUpDesignData(PlayerSession session)
    {
        var data = Info(session).Data;
        foreach (var id in data.LockedComponentTemplates.Keys.ToList())
            data.Unlock(id);
        foreach (var uniqueId in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(uniqueId);
        foreach (var id in data.LockedArmor.Keys.ToList())
            data.Unlock(id);
        string armorId = data.Armor.ContainsKey("plastic-armor") ? "plastic-armor" : data.Armor.Keys.First();
        foreach (var templateId in data.ComponentTemplates.Keys.ToList())
        {
            var result = _server.SubmitCommand(session, new CreateComponentDesignCommand(session.FactionId, templateId, "Layout Part", Array.Empty<DesignerInput>()));
            if (result.Accepted)
                return (Info(session).ComponentDesigns.Values.First(d => d.Name == "Layout Part").UniqueID, armorId);
        }
        Assert.Inconclusive("no component template in the test mod data evaluates cleanly");
        return ("", "");
    }

    [Test]
    public void Save_StoresALayout_WithTheStyleAndPinsSent_AndNullKeepsThem()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var info = Info(session);
        var parts = new[] { new ShipComponentCount(componentId, 3) };

        var create = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Layout Class", parts, armorId, 3, false));
        Assert.That(create.Accepted, Is.True, create.RejectionReason);
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Layout Class");
        Assert.That(design.Layout, Is.Not.Null, "saving makes the layout");
        Assert.That(design.Layout!.Slots, Has.Count.EqualTo(3));

        string slotId = design.Layout.Slots[1].SlotId;
        var pin = new ShipLayoutPin(slotId, 30, -4, 90);
        var update = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Layout Class", parts, armorId, 3, false,
            LayoutStyleId: LayoutStylePresets.SlimFreighter.Id, LayoutPins: new[] { pin }));
        Assert.That(update.Accepted, Is.True, update.RejectionReason);
        Assert.That(design.LayoutStyleId, Is.EqualTo("slim-freighter"));
        Assert.That(design.Layout!.StyleId, Is.EqualTo("slim-freighter"));
        var placed = design.Layout.Find(slotId)!;
        Assert.That(placed.Pinned, Is.True);
        Assert.That(placed.RectM.Centre, Is.EqualTo(new Vec2(30, -4)));
        Assert.That(placed.RotationDeg, Is.EqualTo(90));
        Assert.That(design.Layout.Slots.Count(s => s.Pinned), Is.EqualTo(1));

        var keep = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Layout Class", parts, armorId, 3, false));
        Assert.That(keep.Accepted, Is.True, keep.RejectionReason);
        Assert.That(design.LayoutStyleId, Is.EqualTo("slim-freighter"), "null style keeps it");
        Assert.That(design.Layout!.Find(slotId)!.RectM.Centre, Is.EqualTo(new Vec2(30, -4)), "null pins keep them");

        var clear = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Layout Class", parts, armorId, 3, false,
            LayoutPins: Array.Empty<ShipLayoutPin>()));
        Assert.That(clear.Accepted, Is.True, clear.RejectionReason);
        Assert.That(design.Layout!.Slots.Any(s => s.Pinned), Is.False, "an empty pin list unpins every slot");
    }

    /// <summary>Ship designer 1224: the side-by-side choice goes with the design's pins, through a game save and a save that sends none.</summary>
    [Test]
    public void Save_KeepsCopiesSideBySide()
    {
        var session = Connect();
        var (_, armorId) = SetUpDesignData(session);
        var info = Info(session);
        foreach (var templateId in info.Data.ComponentTemplates.Keys.ToList())
            _server.SubmitCommand(session, new CreateComponentDesignCommand(session.FactionId, templateId, "Part " + templateId, Array.Empty<DesignerInput>()));
        // Two of the first part that a ship may carry inside its hull.
        var component = info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).First(d =>
            LayoutRules.ClassifyKind(ShipDesignLayout.SlotInput("x", d, _game.StartingGameData)) == LayoutMountKind.Internal
            && _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Of " + d.UniqueID, new[] { new ShipComponentCount(d.UniqueID, 2) }, armorId, 3, false)).Accepted);
        var parts = new[] { new ShipComponentCount(component.UniqueID, 2) };
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Of " + component.UniqueID);

        // As the designer sends them: one to port, one to starboard, marked side by side.
        var pins = design.Layout!.Slots.Select((s, n) => new ShipLayoutPin(s.SlotId, 0, (n == 0 ? 1 : -1) * (s.RectM.Width / 2 + 0.25), s.RotationDeg, SideBySide: true)).ToList();
        var save = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, design.Name, parts, armorId, 3, false, LayoutPins: pins));
        Assert.That(save.Accepted, Is.True, save.RejectionReason);

        void AssertAbreast(ShipDesign saved, string label)
        {
            Assert.That(saved.Layout!.Slots.Select(s => s.SideBySide), Is.All.True, label);
            Assert.That(saved.Layout.Slots.Sum(s => s.RectM.Centre.Y), Is.EqualTo(0).Within(1e-9), label);
            Assert.That(saved.Layout.Slots.Select(s => Math.Abs(s.RectM.Centre.Y)), Is.All.GreaterThan(0.01), label);
        }
        AssertAbreast(design, "saved");
        Assert.That(_server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, design.Name, parts, armorId, 3, false)).Accepted, Is.True);
        AssertAbreast(design, "null pins keep it");
        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var loadedInfo), Is.True);
        AssertAbreast(loadedInfo!.ShipDesigns[design.UniqueID], "after a game save");
    }

    [Test]
    public void Save_RefusesPinsOnUnknownSlots_OddRotations_OrNonFinitePoints()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var parts = new[] { new ShipComponentCount(componentId, 1) };
        string slotId = ShipFactory.SlotIdFor(new[] { (Info(session).ComponentDesigns[componentId], 1) }, 0, 0);

        SaveShipDesignCommand With(ShipLayoutPin pin) => new(session.FactionId, null, "Bad Pins", parts, armorId, 3, false, LayoutPins: new[] { pin });
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin("r9.9:nothing", 0, 0, 0))).Accepted, Is.False);
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, 0, 0, 45))).Accepted, Is.False);
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, double.PositiveInfinity, 0, 0))).Accepted, Is.False);
        Assert.That(Info(session).ShipDesigns.Values.Any(d => d.Name == "Bad Pins"), Is.False, "nothing is saved");
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, 1, 2, 0))).Accepted, Is.True);
    }

    [Test]
    public void HouseStyle_AndDesignOverrides_LayerUp_AndSurviveASave()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var info = Info(session);
        var parts = new[] { new ShipComponentCount(componentId, 3) };

        var house = _server.SubmitCommand(session, new SaveLayoutStyleCommand(session.FactionId, "house-blunt", "House Blunt",
            new ShipLayoutRules(NoseShape: "Blunt", BulkheadGapM: 0.8, SolarFace: "Port, Starboard")));
        Assert.That(house.Accepted, Is.True, house.RejectionReason);
        Assert.That(ShipDesignLayout.StyleChoices(info.LayoutStyles).Select(c => c.Id), Has.Member("house-blunt"));

        var save = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Styled Class", parts, armorId, 3, false,
            LayoutStyleId: "house-blunt", LayoutOverrides: new ShipLayoutRules(NoseFineness: 1.0, MountSpacingM: 0.3)));
        Assert.That(save.Accepted, Is.True, save.RejectionReason);
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Styled Class");
        var style = ShipDesignLayout.StyleFor(design);
        Assert.That(style.Id, Is.EqualTo("house-blunt"));
        Assert.That(style.NoseShape, Is.EqualTo(HullEndShape.Blunt), "from the house style");
        Assert.That(style.BulkheadGapM, Is.EqualTo(0.8));
        Assert.That(style.NoseFineness, Is.EqualTo(1.0), "from the design");
        Assert.That(style.MountSpacingM, Is.EqualTo(0.3));
        Assert.That(style.SternShape, Is.EqualTo(ResolvedLayoutStyle.Defaults.SternShape), "from the defaults");
        Assert.That(design.Layout!.StyleId, Is.EqualTo("house-blunt"));

        var loaded = Game.Load(Game.Save(_game));
        if (!loaded.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var loadedInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(loadedInfo.LayoutStyles.Select(s => s.Id), Is.EqualTo(new[] { "house-blunt" }));
        var loadedDesign = loadedInfo.ShipDesigns[design.UniqueID];
        Assert.That(loadedDesign.LayoutStyleOverrides!.NoseFineness, Is.EqualTo(1.0));
        Assert.That(loadedDesign.Layout!.Ends, Is.EqualTo(design.Layout.Ends));
        var loadedStyle = ShipDesignLayout.StyleFor(loadedDesign);
        Assert.That((loadedStyle.Id, loadedStyle.NoseShape, loadedStyle.NoseFineness, loadedStyle.BulkheadGapM, loadedStyle.MountSpacingM, loadedStyle.SolarFace),
            Is.EqualTo((style.Id, style.NoseShape, style.NoseFineness, style.BulkheadGapM, style.MountSpacingM, style.SolarFace)),
            "the loaded design finds its faction's house style again");

        var keep = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Styled Class", parts, armorId, 3, false));
        Assert.That(keep.Accepted, Is.True, keep.RejectionReason);
        Assert.That(design.LayoutStyleOverrides!.NoseFineness, Is.EqualTo(1.0), "null rules keep them");
        var clear = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Styled Class", parts, armorId, 3, false,
            LayoutOverrides: new ShipLayoutRules()));
        Assert.That(clear.Accepted, Is.True, clear.RejectionReason);
        Assert.That(design.LayoutStyleOverrides, Is.Null, "rules with nothing set clear them");

        Assert.That(_server.SubmitCommand(session, new DeleteLayoutStyleCommand(session.FactionId, "house-blunt")).Accepted, Is.True);
        Assert.That(info.LayoutStyles, Is.Empty);
        Assert.That(ShipDesignLayout.StyleFor(design).Id, Is.EqualTo(ResolvedLayoutStyle.Defaults.Id), "a deleted house style falls back to the default");
    }

    [Test]
    public void LayoutStyles_RefuseBuiltInIds_UnknownNames_AndBadValues()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var rules = new ShipLayoutRules(NoseShape: "Rounded");
        bool Save(string id, string name, ShipLayoutRules r) => _server.SubmitCommand(session, new SaveLayoutStyleCommand(session.FactionId, id, name, r)).Accepted;

        Assert.That(Save(ResolvedLayoutStyle.Defaults.Id, "Mine", rules), Is.False, "the default style is built in");
        Assert.That(Save(LayoutStylePresets.SlimFreighter.Id, "Mine", rules), Is.False, "so are the presets");
        Assert.That(Save("mine", " ", rules), Is.False, "a name is needed");
        Assert.That(Save("mine", "Mine", rules with { NoseShape = "Pointy" }), Is.False);
        Assert.That(Save("mine", "Mine", rules with { SensorFace = "Up" }), Is.False);
        Assert.That(Save("mine", "Mine", rules with { CoreOrderForeToAft = new[] { "Bridge", "Bridge" } }), Is.False, "a repeated category");
        Assert.That(Save("mine", "Mine", rules with { NoseFineness = 9 }), Is.False);
        Assert.That(Info(session).LayoutStyles, Is.Empty, "nothing is saved");
        Assert.That(Save("mine", "Mine", rules), Is.True);
        Assert.That(Save("mine", "Mine Again", rules with { NoseShape = "Blunt" }), Is.True, "the same id replaces it");
        Assert.That(Info(session).LayoutStyles.Single().NoseShape, Is.EqualTo(HullEndShape.Blunt));
        Assert.That(_server.SubmitCommand(session, new DeleteLayoutStyleCommand(session.FactionId, "nope")).Accepted, Is.False);

        var parts = new[] { new ShipComponentCount(componentId, 1) };
        var bad = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Bad Rules", parts, armorId, 3, false,
            LayoutOverrides: new ShipLayoutRules(StraddleInsideFraction: 2)));
        Assert.That(bad.Accepted, Is.False);
        Assert.That(Info(session).ShipDesigns.Values.Any(d => d.Name == "Bad Rules"), Is.False);
    }
    /// <summary>Job solar-mounts-layout-1219: solar panels stand on the hull's spine by default; the save sends the ones mounted on
    /// the sides. Null keeps the mounts, empty puts every panel back on the spine, and a slot that is not a solar panel is refused.</summary>
    [Test]
    public void Save_StoresTheSideMountedSolarPanels_NullKeepsThem_AndRefusesOtherParts()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var info = Info(session);
        var made = _server.SubmitCommand(session, new CreateComponentDesignCommand(session.FactionId, "solarArray", "Fin Panel", Array.Empty<DesignerInput>()));
        if (!made.Accepted)
            Assert.Inconclusive("the test mod data has no solar array template: " + made.RejectionReason);
        string panelId = info.ComponentDesigns.Values.First(d => d.Name == "Fin Panel").UniqueID;
        var parts = new[] { new ShipComponentCount(componentId, 2), new ShipComponentCount(panelId, 2) };

        var create = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Fin Class", parts, armorId, 3, false));
        Assert.That(create.Accepted, Is.True, create.RejectionReason);
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Fin Class");
        var panels = design.Layout!.Slots.Where(s => s.ComponentDesignId == panelId).Select(s => s.SlotId).ToList();
        Assert.That(panels, Has.Count.EqualTo(2));
        Assert.That(panels.Select(id => design.Layout.Find(id)!.Spine), Is.EquivalentTo(new[] { SpineMount.Dorsal, SpineMount.Ventral }), "panels start on the spine");

        var side = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Fin Class", parts, armorId, 3, false,
            SideMountSlots: panels));
        Assert.That(side.Accepted, Is.True, side.RejectionReason);
        Assert.That(design.Layout!.Slots.Any(s => s.OnSpine), Is.False, "both on the sides");

        var keep = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Fin Class", parts, armorId, 3, false));
        Assert.That(keep.Accepted, Is.True, keep.RejectionReason);
        Assert.That(design.Layout!.Slots.Any(s => s.OnSpine), Is.False, "null keeps them");

        string other = design.Layout!.Slots.First(s => s.ComponentDesignId == componentId).SlotId;
        var bad = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Fin Class", parts, armorId, 3, false,
            SideMountSlots: new[] { other }));
        Assert.That(bad.Accepted, Is.False, "only a solar panel has a mount to choose");

        var spine = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Fin Class", parts, armorId, 3, false,
            SideMountSlots: Array.Empty<string>()));
        Assert.That(spine.Accepted, Is.True, spine.RejectionReason);
        Assert.That(panels.All(id => design.Layout!.Find(id)!.OnSpine), Is.True, "empty puts them back on the spine");
    }
}
