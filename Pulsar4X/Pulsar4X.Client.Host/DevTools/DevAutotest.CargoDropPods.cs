using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the cargo-in-drop-pods-1219 job's shots (<see cref="CargoDropPodsScript"/>).</summary>
        public const string CargoDropPodsFlag = "--dev-autotest-cargo-drop-pods";

        static bool CargoDropPodsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, CargoDropPodsFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Cargo drop pods 1219. In the Warp Tech quickstart (Composite Materials granted, so Long-range shows): the Component Designer's
        /// Cargo Shuttlebay with its Shuttle Class dropdown open (Light, Standard, Long-range; no drop shuttle) and its Preview at
        /// Mars; Create Transfer loading Earth's goods onto a freighter in low Earth orbit with "Pack in drop pods" ticked; a bare
        /// colony on Mars and a freighter in low Mars orbit carrying packed iron and some unpacked iron: Create Transfer with the
        /// packed cargo selected, then the unpacked iron and its refusal hint; the drop on the system map, the landing on the colony's
        /// Layout tab and the iron in Mars Landing's stores; last, the tutorial's drop-pods step with the box outlined.
        /// </summary>
        IEnumerable<int> CargoDropPodsScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Data.IncrementTechLevel("tech-composite-materials");
            var sol = game.Systems.Single(s => s.ID == activation.SystemId);
            Entity BodyNamed(string name) => sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
            var earth = BodyNamed("Earth");
            var mars = BodyNamed("Mars");
            var earthColony = info.Colonies.First(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == earth);

            var freighter = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter")
                ?? info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()));
            freighter.GetOrCreateLayout(game.StartingGameData);
            Entity Freighter(Entity body, string name)
                => ShipFactory.CreateShip(freighter, faction, new Orbital.Vector3((body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM + 250_000, 0, 0), body, name);
            var earthShip = Freighter(earth, "Freighter Gaia");
            var marsShip = Freighter(mars, "Freighter Ares");
            var marsColony = ColonyFactory.CreateColony(faction, info.Species[0], mars, 1000);
            if (!marsColony.TryGetDataBlob<NameDB>(out var marsColonyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            marsColonyNameDB.SetName(faction.Id, "Mars Landing");

            if (!earthColony.TryGetDataBlob<CargoStorageDB>(out var earthStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var goods = earthStore.TypeStores.Values.SelectMany(t => t.GetCargoables().Values
                    .Where(c => PackedCargo.CanPack(c) && t.CurrentStoreInUnits.TryGetValue(c.ID, out var n) && n >= 1000))
                .OrderBy(c => c.UniqueID == "iron" ? 0 : 1).ThenBy(c => c.Name).Take(2).ToList();
            var iron = info.Data.CargoGoods.GetAny("iron") ?? goods.First();
            Log($"Earth goods to pack: {string.Join(", ", goods.Select(g => g.Name))}; Earth lifts {SurfaceLaunch.Rate(earthColony, earthShip):0.##} kg/s to Freighter Gaia");

            // Over Mars: 1,000 iron packed in drop pods, and 500 unpacked for the refusal.
            var packedIron = new PackedCargo(iron);
            CargoTransferProcessor.AddStartingCount(marsShip, packedIron, 100);
            CargoTransferProcessor.AddStartingCount(marsShip, iron, 500);
            var leg = SurfaceLaunch.LegOf(marsShip, marsColony);
            Log(FormattableString.Invariant($"Freighter Ares over Mars: deorbit {leg.DeorbitDv_mps:0} m/s, air {leg.Atmosphere}; drop pods {DropPods.Rate(marsShip, marsColony):0.##} kg/s, ")
                + $"ordinary {SurfaceLaunch.Rate(marsShip, marsColony):0.##} kg/s; ordinary cargo: {SurfaceLaunch.BlockedReason(marsShip, marsColony, faction.Id) ?? "(not blocked)"}");

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;

            // ---- (a) the Component Designer: Shuttle Class without a drop shuttle ----
            var display = ComponentDesignDisplay.GetInstance();
            ComponentDesignWindow.GetInstance().SetActive();
            ComponentDetailPreview.AutotestShow3D = false;
            yield return SettleFrames;
            if (ComponentDesignWindow.SelectTemplate("cargo-Shuttlebay"))
            {
                display.AutotestPreviewBody = mars;
                yield return SettleFrames;
                if (display.AutotestDesigner is { } bay)
                    Log("cargo-Shuttlebay at Mars: " + string.Join(" | ", TargetBodyPreview.Rows(bay, mars, faction.Id).Select(r => $"{r.Label} = {r.Value} [{r.Verdict}]")));
                Shot("cdp-a-shuttlebay-preview-mars");
                yield return 2;
                if (ComponentDesignDisplay.AutotestEnumComboAt.TryGetValue("Shuttle Class", out var comboAt))
                {
                    foreach (int wait in ClickAt(comboAt))
                        yield return wait;
                    Shot("cdp-a-shuttle-class-dropdown");
                    yield return 2;
                    foreach (int wait in ClickAt(comboAt)) // closes it
                        yield return wait;
                }
                else
                    Log("No Shuttle Class dropdown drawn");
            }
            ComponentDesignWindow.GetInstance().SetActive(false);
            yield return SettleFrames;

            // ---- (b) Create Transfer: Earth's goods onto Freighter Gaia, packed in drop pods ----
            var transfer = CreateTransferWindow.GetInstance();
            transfer.SetLeft(earthColony.Id, activation.SystemId);
            transfer.SetRight(earthShip.Id);
            transfer.SetActive(true);
            yield return SettleFrames;
            Shot("cdp-b-load-unticked");
            yield return 2;
            transfer.AutotestPack(true);
            foreach (var good in goods)
                transfer.AutotestSelect(true, good.ID, 1000);
            yield return SettleFrames;
            Shot("cdp-b-load-pack-ticked");
            yield return 2;
            transfer.SetLeft(earthColony.Id, activation.SystemId); // clears the selection
            transfer.SetRight(earthShip.Id);
            foreach (var good in goods)
                transfer.AutotestSubmit(earthColony.Id, earthShip.Id, good.ID, 1000);
            yield return 30;
            Shot("cdp-b-load-accepted");
            yield return 2;
            if (!earthShip.TryGetDataBlob<CargoStorageDB>(out var gaiaHold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var limit = game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(2);
            while (goods.Any(g => PackedCargo.In(gaiaHold, g) is not { } p || gaiaHold.GetUnitsStored(p, false) * p.UnitsPerPack < 1000)
                   && game.TimePulse.GameGlobalDateTime < limit)
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            Log("Freighter Gaia's hold: " + string.Join(", ", gaiaHold.TypeStores.Values.SelectMany(t => t.GetCargoables().Values
                .Select(c => $"{c.Name} x{t.CurrentStoreInUnits[c.ID]} ({c.MassPerUnit} kg each)"))) + FormattableString.Invariant($"; mass {gaiaHold.TotalStoredMass:0} kg"));
            yield return SettleFrames;
            Shot("cdp-b-loaded-packed-in-hold");
            yield return 2;

            // ---- (c) over bare Mars: the packed iron, then the unpacked iron and its hint ----
            transfer.SetLeft(marsShip.Id, activation.SystemId);
            transfer.SetRight(marsColony.Id);
            transfer.AutotestPack(false);
            yield return SettleFrames;
            Shot("cdp-c-mars-offered");
            yield return 2;
            transfer.AutotestSelect(true, packedIron.ID, 1000);
            yield return SettleFrames;
            Shot("cdp-c-mars-packed-selected");
            yield return 2;
            transfer.AutotestSelect(true, iron.ID, 500);
            yield return SettleFrames;
            Shot("cdp-c-mars-unpacked-hint");
            yield return 2;
            transfer.SetLeft(marsShip.Id, activation.SystemId);
            transfer.SetRight(marsColony.Id);
            transfer.AutotestSubmit(marsShip.Id, marsColony.Id, iron.ID, 500);
            yield return 30;
            Shot("cdp-c-mars-unpacked-refused");
            yield return 2;
            transfer.AutotestSubmit(marsShip.Id, marsColony.Id, packedIron.ID, 1000);
            yield return 30;
            Shot("cdp-c-mars-packed-accepted");
            yield return 2;
            transfer.SetActive(false);

            // ---- (d) the drop on the system map, the landing, and the iron in Mars Landing's stores ----
            limit = game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(60);
            while (!(marsShip.TryGetDataBlob<DropPodDropsDB>(out var d) && d.Drops.Count > 0) && game.TimePulse.GameGlobalDateTime < limit)
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromSeconds(10));
            if (marsShip.TryGetDataBlob<DropPodDropsDB>(out var drops) && drops.Drops.Count > 0)
            {
                var drop = drops.Drops[^1];
                int drawn = Math.Clamp(drop.Pods, 1, DropPodExits.MaxDrawn);
                var (gap, flight) = DropPodExits.Timing(drawn, drop.DurationS());
                Log(FormattableString.Invariant($"Drop from Freighter Ares: {drop.Pods} pods from {drop.StartedAt:HH:mm:ss}, gap {gap:0} s, fall {flight:0} s, air {drop.Atmosphere}"));
                foreach (var (name, atS, zoom) in new[] { ("leaving", 0.04 * flight, 6e11f), ("falling", gap + 0.5 * flight, 1.2e8f) })
                {
                    var at = drop.StartedAt + TimeSpan.FromSeconds(atS);
                    if (at > game.TimePulse.GameGlobalDateTime)
                        StepTo(game, at);
                    _state.Camera.PinToEntity(marsShip.Id, activation.SystemId, _state);
                    _state.Camera.SetZoomLevel(zoom);
                    yield return 40;
                    Shot($"cdp-d-map-{name}");
                    yield return 2;
                }
            }
            else
            {
                Log("No drop pods on the map");
                LogTransferState(marsShip, marsColony);
            }
            if (!marsColony.TryGetDataBlob<CargoStorageDB>(out var marsStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            limit = game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(4);
            while (marsStore.GetUnitsStored(iron, false) < 1000 && game.TimePulse.GameGlobalDateTime < limit)
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            var landings = marsColony.TryGetDataBlob<DropPodLandingsDB>(out var l) ? l.Landings : new List<DropPodLandingsDB.Landing>();
            Log(FormattableString.Invariant($"Mars Landing: iron {marsStore.GetUnitsStored(iron, false)}, stored mass {marsStore.TotalStoredMass:0} kg; landings: ")
                + string.Join("; ", landings.Select(x => $"{x.Units} {x.Name} in {x.Pods} pods (air {x.Atmosphere}, cargo {x.Cargo})"))
                + FormattableString.Invariant($"; Freighter Ares hold mass {(marsShip.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TotalStoredMass:0} kg"));
            yield return SettleFrames;

            // Mars Landing's stores, with the unpacked iron, as Create Transfer lists them (the colony card's stores start folded).
            transfer.SetLeft(marsShip.Id, activation.SystemId);
            transfer.SetRight(marsColony.Id);
            transfer.SetActive(true);
            yield return SettleFrames;
            Shot("cdp-d-mars-stores");
            yield return 2;
            transfer.SetActive(false);
            var colonies = ColonyLayoutWindow.GetInstance();
            colonies.Open(marsColony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("cdp-d-mars-landing", new[] { (1.0, "reentry"), (4.4, "parachutes"), (11.0, "landed") }))
                yield return shot;
            DropPodLandingAnimation.AutotestTime = null;
            colonies.SetActive(false);

            // ---- (e) the tutorial's drop-pods step, with the box outlined in Create Transfer ----
            _state.GameSettings.ShowTutorial = true; // else the comms window skips the tutorial; not saved
            var now = game.TimePulse.GameGlobalDateTime;
            TutorialDirector.Start(faction, now);
            foreach (var step in TutorialDirector.Steps.TakeWhile(s => s.Id != "cargo-drop-pods"))
                TutorialDirector.Advance(faction, step.Id, now);
            Log($"Tutorial on step {TutorialDirector.Current(FactionComms.Of(faction))?.Id}");
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromSeconds(10));
            OfficerCommsWindow.GetInstance().SetActive(true);
            transfer.SetLeft(earthColony.Id, activation.SystemId);
            transfer.SetRight(earthShip.Id);
            transfer.AutotestPack(false);
            transfer.SetActive(true);
            yield return SettleFrames * 2;
            Shot("cdp-e-tutorial-step");
            yield return 2;
        }

        /// <summary>A left click at <paramref name="at"/> (screen pixels).</summary>
        IEnumerable<int> ClickAt(System.Numerics.Vector2 at)
        {
            var io = ImGuiNET.ImGui.GetIO();
            io.AddMousePosEvent(at.X, at.Y);
            yield return 2;
            io.AddMouseButtonEvent(0, true);
            yield return 2;
            io.AddMouseButtonEvent(0, false);
            yield return 10;
        }
    }
}
