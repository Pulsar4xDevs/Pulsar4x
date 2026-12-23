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
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var colony = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == faction.Id);
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var planet = colonyInfoDB.PlanetEntity;
            var design = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter")
                ?? info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()));
            design.GetOrCreateLayout(game.StartingGameData);
            var a = ShipFactory.CreateShip(design, faction, planet, "Shuttle A");
            if (!a.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var aAt = positionDB.RelativePosition;
            var b = ShipFactory.CreateShip(design, faction, aAt + new Orbital.Vector3(40_000, 25_000, 0), planet, "Shuttle B");
            var c = ShipFactory.CreateShip(design, faction, aAt + new Orbital.Vector3(40_000, 25_400, 0), planet, "Shuttle C");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));

            // ---- B loads goods from the colony first (the colony has one transfer slot), then gives them to C ----
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            if (!a.TryGetDataBlob<CargoStorageDB>(out var aStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var goods = store.TypeStores.Values.SelectMany(t => t.CurrentStoreInUnits.Where(kv => kv.Value > 0).Select(kv => (Item: t.GetCargoables()[kv.Key], Units: kv.Value)))
                .Where(g => g.Item is not SpeciesCargo && g.Item.MassPerUnit > 0 && CargoMath.GetFreeUnitSpace(aStore, g.Item) > 0)
                .OrderByDescending(g => Math.Min(g.Units, CargoMath.GetFreeUnitSpace(aStore, g.Item)) * g.Item.MassPerUnit).FirstOrDefault();
            if (goods.Item == null)
            {
                Log("Nothing at the colony fits a Freighter");
                yield break;
            }
            long bUnits = (long)(20_000 / goods.Item.MassPerUnit);
            CargoTransferOrder.CreateCommands(faction.Id, b, colony, new List<(ICargoable, long)> { (goods.Item, bUnits) });
            var t0 = game.TimePulse.GameGlobalDateTime;
            for (int i = 0; i < 120 && (b.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(goods.Item, false) < bUnits; i++)
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(2));
            if (!b.TryGetDataBlob<CargoStorageDB>(out var bCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Log(FormattableString.Invariant($"B loaded {bCargoStorageDB.GetUnitsStored(goods.Item, false)} x {goods.Item.Name} in {(game.TimePulse.GameGlobalDateTime - t0).TotalMinutes:0} min"));

            long units = Math.Min(Math.Min(goods.Units - bUnits, CargoMath.GetFreeUnitSpace(aStore, goods.Item)), (long)(200_000 / goods.Item.MassPerUnit));
            CargoTransferOrder.CreateCommands(faction.Id, a, colony, new List<(ICargoable, long)> { (goods.Item, Math.Max(1, units)) });
            double aMinutes = units * goods.Item.MassPerUnit / (aStore.TransferRate + store.TransferRate) / 60;
            Log(FormattableString.Invariant($"A loads {units} x {goods.Item.Name} ({units * goods.Item.MassPerUnit:0} kg) from {NameOf(colony)}; A's rate {aStore.TransferRate} kg/s, the colony's {store.TransferRate} kg/s: about {aMinutes:0} min"));
            CargoTransferOrder.CreateCommands(faction.Id, c, b, new List<(ICargoable, long)> { (goods.Item, bUnits) });
            double cMinutes = bUnits * goods.Item.MassPerUnit / (2.0 * aStore.TransferRate) / 60;
            Log(FormattableString.Invariant($"C takes {bUnits} x {goods.Item.Name} from B: about {cMinutes:0} min"));

            var start = game.TimePulse.GameGlobalDateTime;
            foreach (var share in new[] { 0.15, 0.4, 0.7 })
            {
                foreach (var (ship, tag, minutes) in new[] { (a, "a-colony", aMinutes), (c, "c-ship", cMinutes) })
                {
                    var at = start + TimeSpan.FromMinutes(share * minutes);
                    if (at > game.TimePulse.GameGlobalDateTime)
                        StepTo(game, at);
                    yield return 20;
                    Log(FormattableString.Invariant($"{NameOf(ship)} at {share:0%} (+{(game.TimePulse.GameGlobalDateTime - start).TotalMinutes:0} min): transfer running {ship.HasDataBlob<CargoTransferDB>()}, held {(ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TotalStoredMass:0} kg"));
                    foreach (var zoom in share == 0.15 ? new[] { 7e11f, 1.4e12f } : new[] { 7e11f })
                    {
                        _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 60;
                        Shot($"shuttles-map-{tag}-{share * 100:0}pc-{zoom:0.#e0}");
                        yield return 2;
                    }
                }
            }
            // A run of shots a few minutes apart, to catch the shuttles near the ships.
            foreach (var (ship, tag) in new[] { (a, "a-colony"), (c, "c-ship") })
            {
                _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                _state.Camera.SetZoomLevel(9e11f);
                for (int i = 0; i < 8; i++)
                {
                    StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(4));
                    yield return 30;
                    Shot($"shuttles-map-{tag}-run{i}");
                    yield return 2;
                }
            }
            // Turned and tilted (a right drag).
            _state.Camera.PinToEntity(c.Id, activation.SystemId, _state);
            _state.Camera.SetZoomLevel(5e11f);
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
            float framed = view3D.Camera.Distance;
            var framedTarget = view3D.Camera.Target;
            // The close shots look at the first bay's port door (read by reflection: the bays are not there before the job).
            var bayTarget = framedTarget;
            if (typeof(Model3DView).GetProperty("ShuttleBays")?.GetValue(view3D) is System.Collections.IEnumerable bayList
                && bayList.Cast<object>().FirstOrDefault() is { } bay)
            {
                double Get(string name) => (double)bay.GetType().GetProperty(name)!.GetValue(bay)!;
                bayTarget = new System.Numerics.Vector3((float)Get("X"), (float)(Get("Y") + 1.6 * Get("DoorY")), (float)Get("Z"));
            }
            foreach (var (tag, at, yaw, pitch, close) in new[] { ("out-iso", 3.0, 215f, 30f, 1f), ("out-close", 3.0, 215f, 30f, 0.3f), ("door-close", 0.5, 200f, 25f, 0.22f),
                ("out-top", 3.0, 90f, 89.5f, 1f), ("back-close", 7.5, 215f, 30f, 0.3f) })
            {
                if (show == null && tag != "out-iso" && tag != "out-close")
                    continue;
                clock?.SetValue(view3D, (double?)at);
                view3D.Camera.SetView(yaw, pitch);
                view3D.Camera.Distance = framed * close;
                view3D.Camera.Target = close < 1 ? bayTarget : framedTarget;
                yield return SettleFrames;
                Shot($"shuttles-designer-3d-{tag}");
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
