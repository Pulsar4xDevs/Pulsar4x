using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the spaceport-shuttlebay-1219 job's shots (<see cref="SpaceportShuttlebayScript"/>): the Component
        /// Designer on the Cargo Shuttlebay (the Shuttle Class dropdown, the trimmed stats, one shuttle, then six and the drop class),
        /// its 2D detail and its 3D detail from the front, side, iso, rear and top, the Spaceport designer, and the cargo transfer
        /// window refusing to lift cargo off an Earth with no Spaceport.
        /// </summary>
        public const string SpaceportShuttlebayFlag = "--dev-autotest-spaceport-shuttlebay";

        static bool SpaceportShuttlebayFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, SpaceportShuttlebayFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> SpaceportShuttlebayScript()
        {
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            // ---- the Component Designer on the Cargo Shuttlebay ----
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            if (!ComponentDesignWindow.SelectTemplate("cargo-Shuttlebay"))
                throw new InvalidOperationException("the Cargo Shuttlebay template is not in the Component Designer");
            yield return SettleFrames;
            var designer = ComponentDesignDisplay.GetInstance().AutotestDesigner ?? throw new InvalidOperationException("no designer");
            void Set(string name, double value)
            {
                if (designer.TryGetProperty(name, out var p))
                    p.SetValueFromInput(value);
                else
                    Log($"No property {name}");
            }
            string Stats() => string.Join(", ", designer.ComponentDesignProperties.Values
                .Where(p => p.GuiHint == Pulsar4X.DataStructures.GuiHint.GuiTextDisplay)
                .Select(p => FormattableString.Invariant($"{p.Name} {p.Value:0.###}")));

            ComponentDetailPreview.AutotestShow3D = false;
            yield return SettleFrames;
            Log($"Shuttlebay default: Shuttle Count {designer.ComponentDesignProperties["Shuttle Count"].Value}, Shuttle Class {designer.ComponentDesignProperties["Shuttle Class"].Value}; shown stats: {Stats()}");
            Shot("sb-designer-default-1-shuttle-2d");
            yield return 2;

            foreach (var (count, cls, tag) in new[] { (6, 2, "6-standard"), (2, 0, "2-drop"), (3, 1, "3-light") })
            {
                Set("Shuttle Count", count);
                Set("Shuttle Class", cls);
                ComponentDetailPreview.AutotestShow3D = false;
                yield return SettleFrames;
                Log($"Shuttlebay {tag}: {Stats()}; volume {designer.VolumeM3Value:0} m3");
                Shot($"sb-designer-{tag}-2d");
                yield return 2;
            }

            // The 3D detail, from several angles, for one and for six shuttles.
            foreach (var (count, tag) in new[] { (1, "1-standard"), (6, "6-standard") })
            {
                Set("Shuttle Count", count);
                Set("Shuttle Class", 2);
                ComponentDetailPreview.AutotestShow3D = true;
                yield return SettleFrames;
                var view = ComponentDetailPreview.AutotestView3D;
                foreach (var (angle, yaw, pitch) in new[] { ("iso", 215f, 25f), ("front", 0f, 8f), ("side", 90f, 8f), ("rear", 180f, 8f), ("iso-front", 325f, 25f), ("top", 90f, 89.5f) })
                {
                    view.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"sb-designer-{tag}-3d-{angle}");
                    yield return 2;
                }
            }
            ComponentDetailPreview.AutotestShow3D = false;

            // ---- the Spaceport designer ----
            if (ComponentDesignWindow.SelectTemplate("spaceport"))
            {
                yield return SettleFrames;
                var port = ComponentDesignDisplay.GetInstance().AutotestDesigner;
                if (port != null)
                    Log("Spaceport: " + string.Join(", ", port.ComponentDesignProperties.Values
                        .Where(p => p.GuiHint == Pulsar4X.DataStructures.GuiHint.GuiTextDisplay)
                        .Select(p => FormattableString.Invariant($"{p.Name} {p.Value:0.###}"))));
                Shot("sp-designer-spaceport");
                yield return 2;
            }
            else
                Log("The Spaceport template is not in the Component Designer");
            if (ComponentDesignWindow.SelectTemplate("planetary-spaceport-crate"))
            {
                yield return SettleFrames;
                Shot("sp-designer-prefab-spaceport");
                yield return 2;
            }
            ComponentDesignWindow.GetInstance().SetActive(false);

            // ---- the cargo transfer window: Earth with no Spaceport cannot lift cargo to a ship in orbit ----
            int player = lifecycle.Faction?.Id ?? -1;
            var sol = game.Systems.FirstOrDefault(s => s.ID == activation.SystemId);
            var earth = sol?.GetAllEntitiesWithDataBlob<ColonyInfoDB>().FirstOrDefault(c => c.FactionOwnerID == player
                && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity is { IsValid: true } body && (body.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
            var ship = earth == null ? null : sol!.GetAllEntitiesWithDataBlob<ShipInfoDB>().FirstOrDefault(s => s.FactionOwnerID == player
                && s.HasDataBlob<CargoStorageDB>() && s.GetSOIParentEntity() == (earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB) ? earthColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity);
            if (earth == null || ship == null)
            {
                Log("No player Earth colony or ship at Earth for the transfer shot");
                yield break;
            }
            Log(FormattableString.Invariant($"Transfer: {earth.GetName(player)} to {ship.GetName(player)}, {CargoTransferProcessor.CalcDVDifference_m(earth, ship):0} m/s"));
            if (earth.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                foreach (var port in instances.ComponentsByDesign.Values.SelectMany(l => l).Where(c => c.Design.HasAttribute<CargoTransferAtb>()).ToList())
                {
                    earth.RemoveComponent(port);
                    // RemoveComponent runs the hook before it takes the part out (agent-notes): recalculate again now it is gone.
                    port.Design.GetAttribute<CargoTransferAtb>().OnComponentUninstallation(earth, port);
                }
            Log("Removed Earth's Spaceport for the shot: " + (SurfaceLaunch.BlockedReason(earth, ship, player) ?? "(not blocked)"));
            if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var item = cargoStorageDB.TypeStores.Values.SelectMany(t => t.CurrentStoreInUnits.Where(u => u.Value > 0)
                .Select(u => t.GetCargoables()[u.Key])).FirstOrDefault(c => c is not ComponentInstance);
            var transfer = CreateTransferWindow.GetInstance();
            transfer.SetLeft(earth.Id, activation.SystemId);
            transfer.SetRight(ship.Id);
            transfer.SetActive(true);
            yield return SettleFrames;
            if (item != null)
            {
                transfer.AutotestSubmit(earth.Id, ship.Id, item.ID, 1);
                yield return 60;
            }
            Shot("sp-transfer-blocked-no-spaceport");
            yield return 2;
            transfer.SetActive(false);
        }
    }
}
