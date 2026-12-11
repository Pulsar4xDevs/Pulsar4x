using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>Saving a ship design stores its layout, with the style and pins the designer sent.</summary>
[TestFixture]
public class ShipDesignSaveLayoutTests : ApiTestBase
{
    FactionInfoDB Info(PlayerSession session) => _game.Factions[session.FactionId].GetDataBlob<FactionInfoDB>();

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

    [Test]
    public void Save_RefusesPinsOnUnknownSlots_OddRotations_OrNonFinitePoints()
    {
        var session = Connect();
        var (componentId, armorId) = SetUpDesignData(session);
        var parts = new[] { new ShipComponentCount(componentId, 1) };
        string slotId = ShipFactory.SlotIdFor(0, 0, Info(session).ComponentDesigns[componentId]);

        SaveShipDesignCommand With(ShipLayoutPin pin) => new(session.FactionId, null, "Bad Pins", parts, armorId, 3, false, LayoutPins: new[] { pin });
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin("r9.9:nothing", 0, 0, 0))).Accepted, Is.False);
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, 0, 0, 45))).Accepted, Is.False);
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, double.PositiveInfinity, 0, 0))).Accepted, Is.False);
        Assert.That(Info(session).ShipDesigns.Values.Any(d => d.Name == "Bad Pins"), Is.False, "nothing is saved");
        Assert.That(_server.SubmitCommand(session, With(new ShipLayoutPin(slotId, 1, 2, 0))).Accepted, Is.True);
    }
}
