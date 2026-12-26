using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the designer-fixes-1218 job's shots of the Early Tech quickstart's Newton Tug in the ship
        /// designer's layout editor, the plan (2D) and the 3D view: as designed, with the solar panel moved aft beside the bridge and
        /// beside the fuel tank, and with the passive sensor moved aft (still in front of the bridge) (<see cref="TugScript"/>).
        /// </summary>
        public const string TugFlag = "--dev-autotest-tug";

        const string TugScenario = "Pulsar4x.Scenario.EarlyTech";

        static bool TugFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, TugFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> TugScript()
        {
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {TugScenario}");
            var activation = lifecycle.QuickstartScenario(TugScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var data = game.StartingGameData;
            var faction = game.Factions.Values.First(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.ShipDesigns.Values.Any(d => d.Name == "Newton Tug"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var stock = info.ShipDesigns.Values.First(d => d.Name == "Newton Tug");
            var window = Designer3DAutotestWindow.GetInstance();
            window.SetActive();

            foreach (var (tag, edit) in new (string, Action<ShipDesign>)[]
                     {
                         ("default", _ => { }),
                         ("solar-beside-bridge", d => TugMoves.SolarBeside(d, data, "Cockpit")),
                         ("solar-beside-fuel", d => TugMoves.SolarBeside(d, data, "fuel-tank")),
                         ("sensor-aft", d => TugMoves.SensorAft(d, data, 3.0)),
                     })
            {
                var design = stock.Clone(info);
                design.Recalculate(info);
                design.GetOrCreateLayout(data);
                edit(design);
                foreach (var s in design.Layout!.Slots)
                    Log(FormattableString.Invariant($"{tag}: {s.SlotId} x {s.RectM.MinX:0.00}..{s.RectM.MaxX:0.00} y {s.RectM.MinY:0.00}..{s.RectM.MaxY:0.00} rot {s.RotationDeg} {s.Side}"));
                Log(FormattableString.Invariant($"{tag}: nose tip {design.Layout.ArmorOutlineM.Bounds.MaxX:0.00}; supports: ")
                    + string.Join(", ", ShipSupports.Of(design, design.Layout, info.Data, data).Select(s => $"{s.ForeSlotId} -> {s.AftSlotId ?? "keel"}")));
                window.ShowPlan(design, data, info);
                window.Editor.AutotestShow2D();
                yield return SettleFrames;
                Shot($"tug-{tag}-2d");
                yield return 2;
                window.Editor.AutotestShow3D();
                yield return SettleFrames;
                var view = window.Editor.AutotestView3D;
                view.HullAlpha = 0.25f;
                foreach (var (shot, yaw, pitch) in new[] { ("iso", 215f, 25f), ("top", 90f, 89.5f) })
                {
                    view.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"tug-{tag}-3d-{shot}");
                    yield return 2;
                }
            }
        }
    }

    /// <summary>The designer-fixes-1218 moves of the Newton Tug's parts, as the player drags them in the layout editor: moved (the
    /// armour following), then dropped, settled against the layout from before the drag.</summary>
    internal static class TugMoves
    {
        static string SlotOf(ShipDesign design, string part)
            => design.Layout!.Slots.First(s => s.ComponentDesignId.Contains(part, StringComparison.OrdinalIgnoreCase)).SlotId;

        /// <summary>The solar panel dragged aft beside <paramref name="part"/>, just off its port side, and dropped (snapping).</summary>
        public static void SolarBeside(ShipDesign design, ModDataStore data, string part)
        {
            var layout = design.Layout!;
            var start = layout;
            var solar = layout.Find(SlotOf(design, "solar"))!;
            var by = layout.Find(SlotOf(design, part))!;
            double y = layout.ArmorOutlineM.Bounds.MaxY > 0 ? Math.Max(by.RectM.MaxY, 0) + 1.0 + solar.RectM.Width / 2 : solar.RectM.Centre.Y;
            ShipDesignLayout.MoveSlot(design, solar.SlotId, ShipDesignLayout.MirrorTwinOf(layout, solar.SlotId), by.RectM.Centre.X, y);
            design.Layout = ShipDesignLayout.Recontour(design, design.Layout!, data);
            ShipDesignLayout.DropSlot(design, solar.SlotId, data, true, ShipDesignLayout.MirrorTwinOf(layout, solar.SlotId), out _, start);
        }

        /// <summary>The passive sensor dragged <paramref name="metres"/> aft and dropped (snapping).</summary>
        public static void SensorAft(ShipDesign design, ModDataStore data, double metres)
        {
            var start = design.Layout!;
            var sensor = start.Find(SlotOf(design, "sensor"))!;
            ShipDesignLayout.MoveSlot(design, sensor.SlotId, null, sensor.RectM.Centre.X - metres, sensor.RectM.Centre.Y);
            design.Layout = ShipDesignLayout.Recontour(design, design.Layout!, data);
            ShipDesignLayout.DropSlot(design, sensor.SlotId, data, true, null, out _, start);
        }
    }
}
