using Pulsar4X.Storage;
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    /// <summary>Regressions from the Early Tech multiplayer playtest (multiplayer API and shared sensor log).</summary>
    [TestFixture]
    public class MultiplayerPlaytestFixTests : MultiplayerTestBase
    {
        static ShipDesignSummary Design(string id, string name) =>
            new(id, name, 1, false, true, 12000, 700, 4)
            {
                Parts = new[] { new RefitTargetPartView("engine", "Engine", 2), new RefitTargetPartView("tank", "Fuel Tank", 1) },
            };

        [Test]
        public void ComponentDesignsChanged_AndShipDesignsWithParts_RoundTripOverWireJson()
        {
            var designs = new ComponentDesignsSnapshot();
            var env = new GameEventEnvelope(GameEventType.ComponentDesignsChanged, ComponentDesigns: designs);
            string json = WireJson.Serialize(env);
            var back = WireJson.Deserialize<GameEventEnvelope>(json);
            Assert.That(back, Is.Not.Null);
            Assert.That(back!.Type, Is.EqualTo(GameEventType.ComponentDesignsChanged));
            Assert.That(WireJson.Serialize(back), Is.EqualTo(json));

            // The ship designs a faction holds, with what each is made of, as the SM overview carries them.
            var overview = new FactionOverview(_human, new Pulsar4X.Engine.Api.GameProjector(_game).ProjectFactionOverviews(50).Single(o => o.FactionId == _human).Faction)
            {
                ShipDesigns = new[] { Design("d1", "Starship") },
            };
            var sm = new GameEventEnvelope(GameEventType.SmFactionOverviews, FactionOverviews: new[] { overview });
            string smJson = WireJson.Serialize(sm);
            var smBack = WireJson.Deserialize<GameEventEnvelope>(smJson)!;
            Assert.That(WireJson.Serialize(smBack), Is.EqualTo(smJson));
            var parts = smBack.FactionOverviews!.Single().ShipDesigns.Single().Parts;
            Assert.That(parts.Select(p => (p.DesignId, p.Count)), Is.EqualTo(new[] { ("engine", 2), ("tank", 1) }));

            var summary = WireJson.Deserialize<ShipDesignSummary>(WireJson.Serialize(Design("d2", "Tug")))!;
            Assert.That(summary.Parts, Has.Count.EqualTo(2));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AShipContact_CountsEveryReSightingInOneEntry_WithOneHumanOrSeveral(bool severalHumans)
        {
            var (game, player) = EarlyTechMultiplayerStartTests.StartGame();
            var humans = game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).ToList();
            int observer = humans[0], owner = humans[1];
            var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == owner);
            var manager = ship.Manager!;
            // Early Tech multiplayer humans share Positions, and a contact whose owner grants the observer
            // Positions is not logged. Drop that grant so this checks the contact-log rule itself.
            void DropPositions(int granter, int receiver)
            {
                if (game.Factions[granter].TryGetDataBlob<FactionInfoDB>(out var info)
                    && info.Grants.TryGetValue(receiver, out var grants))
                    info.Grants[receiver] = grants & ~FactionGrants.Positions;
            }
            DropPositions(owner, observer);
            DropPositions(observer, owner);
            if (!severalHumans)
            {
                game.LocalHumanFactionId = observer;
                game.AdditionalHumanFactionIds.Clear();
            }

            var contacts = manager.GetSensorContacts(observer);
            if (contacts.SensorContactExists(ship.Id))
                contacts.RemoveContact(ship.Id);
            var gained = new List<Event>();
            game.Events.Subscribe(EventType.ContactGained, gained.Add);
            List<Event> Mine() => gained.Where(e => e.FactionId == observer && e.EntityId == ship.Id).ToList();

            var now = manager.StarSysDateTime;
            contacts.AddContact(new SensorContact(game.Factions[observer], ship, now));
            Assert.That(Mine(), Has.Count.EqualTo(1), "first detection is logged");

            // Every return is counted, short gap or long, in the same entry.
            Assert.That(game.Factions[observer].TryGetDataBlob<FactionInfoDB>(out var observerInfo), Is.True);
            var log = observerInfo!.EventLog;
            List<Event> Entries() => log.GetEvents().Where(e => e.EventType == EventType.ContactGained && e.EntityId == ship.Id).ToList();
            int before = Entries().Single().SightingCount;
            Assert.That(before, Is.GreaterThanOrEqualTo(1));

            contacts.RemoveContact(ship.Id);
            contacts.AddContact(new SensorContact(game.Factions[observer], ship, now.AddHours(3)));
            Assert.That(Entries().Single().SightingCount, Is.EqualTo(before + 1));

            contacts.RemoveContact(ship.Id);
            contacts.AddContact(new SensorContact(game.Factions[observer], ship, now.AddHours(12)));
            Assert.That(Entries().Single().SightingCount, Is.EqualTo(before + 2));
            Assert.That(Entries().Single().StarDate, Is.EqualTo(now.AddHours(12)));
            Assert.That(Entries().Single().ContactTraits.HasFlag(ContactTraits.Known), Is.True, "a ship seen before is a known contact");
        }

        [Test]
        public void EarlyTechShipDesigns_ListTheirParts_InTheComponentDesignsAndOverviews()
        {
            var (game, player) = EarlyTechMultiplayerStartTests.StartGame();
            var projector = new Pulsar4X.Engine.Api.GameProjector(game);
            var held = projector.ProjectFactionOverviews(50).Single(o => o.FactionId == player.Id).ShipDesigns;
            Assert.That(held, Is.Not.Empty);
            foreach (var d in held)
                Assert.That(d.Parts, Is.Not.Empty, $"{d.Name} should list its parts");
        }

        [Test]
        public void PreviewMove_OnAnUnfueledShipWithoutAWarpDrive_DoesNotReportWarp()
        {
            var (game, _) = EarlyTechMultiplayerStartTests.StartGame();
            int faction = game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).First();
            var sol = game.Systems.Single(s => s.ID == "system-sol");
            var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
            Assert.That(ship.HasDataBlob<Pulsar4X.Movement.WarpAbilityDB>(), Is.False, "early tech starter has no warp drive");
            var luna = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
                .First(b => (b.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb48) ? gdb48 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName == "Luna");
            var mars = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
                .First(b => (b.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb49) ? gdb49 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName == "Mars");

            // Empty the tank.
            var thrust = (ship.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var gdb50) ? gdb50 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Movement.NewtonThrustAbilityDB)));
            var store = (ship.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var gdb51) ? gdb51 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)));
            foreach (var fuel in store.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).ToList())
                if (fuel is Pulsar4X.Storage.ICargoable fuelGood && fuelGood.UniqueID == thrust.FuelType)
                    store.RemoveCargoByUnit(fuel, store.GetUnitsStored(fuel, false));
            Pulsar4X.Movement.NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(ship);
            Assert.That(thrust.DeltaV, Is.EqualTo(0).Within(1), "tank emptied");

            foreach (var target in new[] { luna, mars })
            {
                var preview = Pulsar4X.Movement.MovePlanner.Preview(ship, target, ship.StarSysDateTime);
                TestContext.WriteLine($"{(target.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb52) ? gdb52 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName}: feasible={preview.Feasible} mode={preview.Mode} reason={preview.Reason}");
                if (!preview.Feasible)
                    Assert.That(preview.Mode, Is.Not.EqualTo("Warp"), "a ship with no warp drive is not refused on warp");
            }
            var marsPreview = Pulsar4X.Movement.MovePlanner.Preview(ship, mars, ship.StarSysDateTime);
            Assert.That(marsPreview.Feasible, Is.False, "unfueled ship cannot reach Mars");
            Assert.That(marsPreview.Mode, Is.EqualTo("Newtonian"));
        }

        [Test]
        public void TransferCargo_FromEarthOrbitToALunaColony_IsRejectedAsOutOfRange()
        {
            var (game, _) = EarlyTechMultiplayerStartTests.StartGame();
            int faction = game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(k => k).First();
            var owner = game.Factions[faction];
            var sol = game.Systems.Single(s => s.ID == "system-sol");
            var luna = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
                .First(b => (b.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb53) ? gdb53 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName == "Luna");
            var species = (owner.TryGetDataBlob<FactionInfoDB>(out var gdb54) ? gdb54 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).Species.First();
            var lunaColony = Pulsar4X.Colonies.ColonyFactory.CreateColony(owner, species, luna, initialPopulation: 0);
            var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
            var hq = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().First(c => c.FactionOwnerID == faction);

            var store = (ship.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var gdb55) ? gdb55 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB)));
            var item = store.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).First(c => store.GetUnitsStored(c, false) > 0);
            var translator = new Pulsar4X.Engine.Api.CommandTranslator(game);

            var cross = translator.Translate(owner, ship, new TransferCargoCommand(ship.Id, lunaColony.Id, new[] { new CargoTransferItem(item.ID, 1) }));
            Assert.That(cross.Accepted, Is.False, "Earth orbit to Luna is a cross-body transfer");
            Assert.That(cross.RejectionReason, Does.Contain("Out of range"));

            // Same body (the ship in Earth orbit and Earth HQ) is still accepted or refused for its own reasons, not as cross-body.
            var same = translator.Translate(owner, ship, new TransferCargoCommand(ship.Id, hq.Id, new[] { new CargoTransferItem(item.ID, 1) }));
            Assert.That(same.RejectionReason ?? "", Does.Not.Contain("Out of range"));
        }

    }
}
