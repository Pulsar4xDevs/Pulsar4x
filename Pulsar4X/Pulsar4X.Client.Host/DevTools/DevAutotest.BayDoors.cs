using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the bay-doors-1218 job's shots of the Warp Tech start's Freighter (a shuttlebay and a 5000 m³ cargo
        /// hold) in the ship designer's layout editor: the plan, its armour outline broken over each door, and the 3D view, its
        /// skin open over each door and the bays lozenges front-on (<see cref="BayDoorsScript"/>).
        /// </summary>
        public const string BayDoorsFlag = "--dev-autotest-bay-doors";

        /// <summary>As <see cref="BayDoorsFlag"/>, the Early Tech start's Starship (its cargo hold's doors), and the Starship with the 5000 m³ shuttlebay added.</summary>
        public const string BayDoorsEarlyFlag = "--dev-autotest-bay-doors-early";

        static bool BayDoorsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, BayDoorsFlag, StringComparison.OrdinalIgnoreCase)
                                                                             || string.Equals(a, BayDoorsEarlyFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> BayDoorsScript()
        {
            bool early = Environment.GetCommandLineArgs().Any(a => string.Equals(a, BayDoorsEarlyFlag, StringComparison.OrdinalIgnoreCase));
            string scenario = early ? "Pulsar4x.Scenario.EarlyTech" : "Pulsar4x.Scenario.WarpTechStart";
            string ship = early ? "Starship" : "Freighter";
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {scenario}");
            var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var data = game.StartingGameData;
            var faction = game.Factions.Values.First(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.ShipDesigns.Values.Any(d => d.Name == ship));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var stock = info.ShipDesigns.Values.First(d => d.Name == ship);
            var window = Designer3DAutotestWindow.GetInstance();
            window.SetActive();

            var variants = new List<(string Tag, Action<ShipDesign> Edit)> { ("default", _ => { }) };
            if (early)
                variants.Add(("with-shuttlebay", d => d.Components.Add((info.ComponentDesigns["default-design-shuttlebay"], 1))));
            foreach (var (tag, edit) in variants)
            {
                var design = stock.Clone(info);
                edit(design);
                design.Recalculate(info);
                design.GetOrCreateLayout(data);
                string name = $"{ship.ToLowerInvariant()}-{tag}";
                var doors = BayDoorSpans.Of(design.Layout!, ShipDesignLayout.SlotInputs(design, data), ShipDesignLayout.StyleFor(design).ArmorClearanceM);
                foreach (var d in doors)
                    Log(FormattableString.Invariant($"{name}: door {d.SlotId} {d.ZoneId} x {d.MinX:0.00}..{d.MaxX:0.00} side {d.Side} door {d.DoorY:0.00} armour {d.ArmourY:0.00}"));
                var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
                var inside = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
                var poke = HullPokeThrough.Measure(scene, inside);
                Log(FormattableString.Invariant($"{name}: {scene.Hull!.Openings?.Count ?? 0} openings in the skin, {poke.Count} parts poke through")
                    + string.Concat(poke.Select(p => FormattableString.Invariant($" {p.SlotId} {p.DepthM:0.000} m"))));
                Log($"{name}: layout errors: " + string.Join("; ", design.ValidateLayout(data).Errors.Select(e => $"{e.Code} {e.SlotId}")));

                window.ShowPlan(design, data, info);
                window.Editor.AutotestShow2D();
                yield return SettleFrames;
                Shot($"{name}-2d");
                yield return 2;
                window.Editor.AutotestShow3D();
                yield return SettleFrames;
                var view = window.Editor.AutotestView3D;
                foreach (var (shot, yaw, pitch, alpha) in new[]
                         {
                             ("iso", 215f, 25f, 0.9f), ("side", 270f, 8f, 0.9f), ("other-side", 90f, 8f, 0.9f), ("front", 180f, 3f, 0.9f), ("iso-xray", 215f, 25f, 0.25f),
                         })
                {
                    view.HullAlpha = alpha;
                    view.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"{name}-3d-{shot}");
                    yield return 2;
                }
            }
        }
    }
}
