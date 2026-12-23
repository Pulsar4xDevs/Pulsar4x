using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the Thrumbrood combat build's shots (<see cref="ThrumbroodScript"/>).</summary>
        public const string ThrumbroodFlag = "--dev-autotest-thrumbrood";

        static bool ThrumbroodFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, ThrumbroodFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The Thrumbrood combat build's shots. In Early Tech, a Thrumbrood faction and one creature at the home planet, fed to about
        /// stage 9 and shown to the player (the brood grants it positions): on the map (pinned, two zooms), its design in the Ship Design window's 3D view, the damage
        /// viewer's test hit on it (plan and X-ray). Then its mandibles are destroyed as by a hit, and the map and design are shot
        /// again. Runs on the build before the slices too (only Feed, SpawnLarva and DamageResultApplier are used).
        /// </summary>
        IEnumerable<int> ThrumbroodScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting Pulsar4x.Scenario.EarlyTech; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var planet = (system.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().First(c => c.FactionOwnerID == faction.Id).TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).PlanetEntity;

            var brood = ThrumbroodFactory.CreateFaction(game);
            // Not a sensor contact of the player's: the brood grants the player its ships' positions, so the map shows the creature.
            if (!brood.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            FactionStanceRules.SetGrant(factionInfoDB, faction.Id, Pulsar4X.Api.FactionGrants.Positions, true);
            var creature = ThrumbroodFactory.SpawnLarva(brood, planet);
            ThrumbroodGrowth.Feed(creature, 50_000);
            if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            void Describe(string when)
            {
                var parts = creature.IsValid ? (creature.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Values.ToList() : new List<ComponentInstance>();
                if (!creature.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                if (!creature.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                Log(FormattableString.Invariant($"{when}: stage {db.Stage}, mass {massVolumeDB.MassDry:0} kg, {parts.Count} parts, design {shipInfoDB.Design?.Name}"));
                foreach (var o in db.Organs)
                    Log(FormattableString.Invariant($"  organ {o.Id} {o.Mass_kg:0} kg component '{o.ComponentId}'"));
                Log(FormattableString.Invariant($"  armour plates damaged: {ShipArmor.DamagedPlates(creature).Count}"));
            }
            Describe("Grown");

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            Log($"Creature in the client's snapshot: {_state.GameClient?.Galaxy?.GetSystem(activation.SystemId)?.GetEntity(creature.Id) != null}");

            IEnumerable<int> MapAndDesign(string tag)
            {
                foreach (var zoom in new[] { 2e11f, 2e12f, 8e12f })
                {
                    _state.Camera.PinToEntity(creature.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return 60;
                    Shot($"thrumbrood-map-{tag}-{zoom:0.#e0}");
                    yield return 2;
                }
                // The damage viewer's DamageSim3D test hit on the creature: its organs and carapace in plan and X-ray.
                var viewer = DamageReplayWindow.GetInstance();
                viewer.SetActive();
                var scene = ShipSceneBuilder.Build(creature);
                string? problem = viewer.AutotestRunTestHit(creature, DamageSim3DTestHit.Hits(DamageReplayRecord.SnapshotOf(scene).WidthM).ToList());
                Log($"Test hit ({tag}): {problem ?? "ok"}");
                if (!viewer.AutotestMaximised)
                    viewer.AutotestToggleMaximised();
                foreach (var tab in new[] { "Plan", "3D X-ray" })
                {
                    viewer.AutotestShowTab(tab);
                    yield return SettleFrames;
                    Shot($"thrumbrood-testhit-{tag}-{FileSafe(tab)}");
                    yield return 2;
                }
                viewer.AutotestToggleMaximised();
                viewer.SetActive(false);
                yield return 10;

                // The design in the Ship Design window's 3D view: only when the player's designer knows its armour (the slice B body
                // is in chitin, which the player has not got, and is on no design list).
                if (!creature.TryGetDataBlob<ShipInfoDB>(out var creatureShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                var design = creatureShipInfoDB.Design;
                if (design == null || !(faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB) ? factionFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.Armor.Values.Contains(design.Armor.type))
                {
                    Log($"Designer shot skipped: design {design?.Name}, armour {design?.Armor.type?.UniqueID} not the player's");
                    yield break;
                }
                var designer = ShipDesignWindow.GetInstance();
                designer.SetActive();
                var view3D = designer.AutotestOpen3D(design);
                yield return SettleFrames;
                foreach (var (view, yaw, pitch) in new[] { ("iso", 215f, 30f), ("top", 90f, 89.5f) })
                {
                    view3D.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"thrumbrood-designer-3d-{tag}-{view}");
                    yield return 2;
                }
                designer.SetActive(false);
                yield return 10;
            }

            foreach (var f in MapAndDesign("grown"))
                yield return f;

            // A fight's worth: the mandibles destroyed as by a hit, and the carapace's first plates holed.
            if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var creatureComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var mandibles = creatureComponentInstancesDB.BySlot.Values
                .FirstOrDefault(c => c.Design.UniqueID.EndsWith("-mandibles", StringComparison.Ordinal));
            if (mandibles?.SlotId != null)
            {
                var applied = DamageResultApplier.Apply(creature, new DamageResult(DamageStatus.Completed, "dev-thrumbrood",
                    new[] { new ComponentDamage(mandibles.SlotId, 1f, 0f, true) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));
                Log($"Mandibles destroyed: {applied.ComponentsDestroyed} destroyed, creature destroyed {applied.ShipDestroyed}");
            }
            else
                Log("No mandibles part");
            if (!creature.IsValid)
                yield break;
            foreach (var plate in ShipSceneBuilder.Build(creature).Slices.SelectMany(s => s.Blocks).Select(b => b.SlotId)
                         .Where(id => id != null && ShipArmor.IsArmorSlot(id)).Distinct().OrderBy(id => id, StringComparer.Ordinal).Take(6))
                ShipArmor.SetArmorPlateHealth(creature, plate!, 0.1f);
            Describe("Hurt");
            foreach (var f in MapAndDesign("hurt"))
                yield return f;
        }
    }
}
