using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the shuttle job's shots (<see cref="ShuttlesScript"/>).</summary>
        public const string ShuttlesFlag = "--dev-autotest-shuttles";

        static bool ShuttlesFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, ShuttlesFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The shuttle job's shots. In the Warp Tech quickstart, three Freighters (a shuttlebay each) at the home planet: A loads goods
        /// from the colony, C takes fuel from B a few km away. Shot at close zoom (and turned and tilted) a while into the transfers,
        /// then the Freighter design in the Ship Design window's 3D view with the Shuttles preview. Runs on the build before the
        /// shuttle job too (the preview is set by reflection, so it is skipped there).
        /// </summary>
        IEnumerable<int> ShuttlesScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting Pulsar4x.Scenario.WarpTechStart; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.WarpTechStart", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var info = faction.GetDataBlob<FactionInfoDB>();
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var colony = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == faction.Id);
            var planet = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
            var design = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter")
                ?? info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()));
            design.GetOrCreateLayout(game.StartingGameData);
            var a = ShipFactory.CreateShip(design, faction, planet, "Shuttle A");
            var aAt = a.GetDataBlob<PositionDB>().RelativePosition;
            var b = ShipFactory.CreateShip(design, faction, aAt + new Orbital.Vector3(40_000, 25_000, 0), planet, "Shuttle B");
            var c = ShipFactory.CreateShip(design, faction, aAt + new Orbital.Vector3(40_000, 25_400, 0), planet, "Shuttle C");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.LoadedWindows.Remove(typeof(OfficerCommsWindow));

            // ---- A loads goods from the colony: some hours of work at its rate ----
            var store = colony.GetDataBlob<CargoStorageDB>();
            var aStore = a.GetDataBlob<CargoStorageDB>();
            var goods = store.TypeStores.Values.SelectMany(t => t.CurrentStoreInUnits.Where(kv => kv.Value > 0).Select(kv => (Item: t.GetCargoables()[kv.Key], Units: kv.Value)))
                .Where(g => g.Item is not SpeciesCargo && g.Item.MassPerUnit > 0 && CargoMath.GetFreeUnitSpace(aStore, g.Item) > 0)
                .OrderByDescending(g => Math.Min(g.Units, CargoMath.GetFreeUnitSpace(aStore, g.Item)) * g.Item.MassPerUnit).FirstOrDefault();
            if (goods.Item == null)
            {
                Log("Nothing at the colony fits a Freighter");
                yield break;
            }
            long units = Math.Min(Math.Min(goods.Units, CargoMath.GetFreeUnitSpace(aStore, goods.Item)), (long)(40_000 / goods.Item.MassPerUnit));
            CargoTransferOrder.CreateCommands(faction.Id, a, colony, new List<(ICargoable, long)> { (goods.Item, Math.Max(1, units)) });
            Log(FormattableString.Invariant($"A loads {units} x {goods.Item.Name} ({units * goods.Item.MassPerUnit:0} kg) from {NameOf(colony)}; A's rate {aStore.TransferRate} kg/s, the colony's {store.TransferRate} kg/s"));

            // ---- C takes fuel from B ----
            var thrust = c.GetDataBlob<NewtonThrustAbilityDB>();
            var fuel = info.Data.CargoGoods.GetAny(thrust.FuelType);
            var cStore = c.GetDataBlob<CargoStorageDB>();
            long fuelUnits = (long)Math.Min(cStore.GetUnitsStored(fuel, false) * 0.5, 30_000 / fuel.MassPerUnit);
            cStore.RemoveUnitsByDesign(fuel, fuelUnits);
            CargoTransferOrder.CreateCommands(faction.Id, c, b, new List<(ICargoable, long)> { (fuel, fuelUnits) });
            Log(FormattableString.Invariant($"C takes {fuelUnits} x {fuel.Name} ({fuelUnits * fuel.MassPerUnit:0} kg) from B"));

            var start = game.TimePulse.GameGlobalDateTime;
            foreach (var minutes in new[] { 20, 45, 70 })
            {
                StepTo(game, start + TimeSpan.FromMinutes(minutes));
                yield return 20;
                foreach (var (ship, tag) in new[] { (a, "a-colony"), (c, "c-ship") })
                {
                    Log(FormattableString.Invariant($"{NameOf(ship)} at +{minutes} min: transfer running {ship.HasDataBlob<CargoTransferDB>()}, held {ship.GetDataBlob<CargoStorageDB>().TotalStoredMass:0} kg"));
                    foreach (var zoom in minutes == 20 ? new[] { 1.2e12f, (float)Camera.MaxZoomLevel } : new[] { 1.2e12f })
                    {
                        _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 60;
                        Shot($"shuttles-map-{tag}-{minutes}min-{zoom:0.#e0}");
                        yield return 2;
                        Log(FormattableString.Invariant($"Shot map-{tag}-{minutes}min: zoom {_state.Camera.ZoomLevel:0.###e0}"));
                    }
                }
            }
            // Turned and tilted (a right drag).
            _state.Camera.PinToEntity(c.Id, activation.SystemId, _state);
            _state.Camera.SetZoomLevel(1.2e12f);
            yield return 60;
            _state.Camera.Orbit(220, -60);
            yield return 40;
            Shot("shuttles-map-c-ship-orbited");
            yield return 2;
            _state.Camera.PinToEntity(a.Id, activation.SystemId, _state);
            yield return 40;
            Shot("shuttles-map-a-colony-orbited");
            yield return 2;
            _state.Camera.ResetOrbit();

            // ---- the Ship Design window's 3D view, with the Shuttles preview ----
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            var view3D = designer.AutotestOpen3D(design);
            yield return SettleFrames;
            var show = typeof(Model3DView).GetProperty("ShowShuttles");
            var clock = typeof(Model3DView).GetProperty("ShuttleClock");
            show?.SetValue(view3D, true);
            foreach (var (tag, at, yaw, pitch) in new[] { ("out-iso", 3.0, 215f, 30f), ("door-iso", 0.5, 200f, 25f), ("out-top", 3.0, 90f, 89.5f), ("back-iso", 7.5, 215f, 30f) })
            {
                if (show == null && tag != "out-iso")
                    continue;
                clock?.SetValue(view3D, (double?)at);
                view3D.Camera.SetView(yaw, pitch);
                yield return SettleFrames;
                Shot($"shuttles-designer-3d-{(show == null ? "iso" : tag)}");
                yield return 2;
                Log($"Shot designer-3d-{tag}: Shuttles preview {(show == null ? "not in this build" : "at " + at + " s")}");
            }
            show?.SetValue(view3D, false);
            clock?.SetValue(view3D, null);
            designer.SetActive(false);
            yield return 10;
        }
    }
}
