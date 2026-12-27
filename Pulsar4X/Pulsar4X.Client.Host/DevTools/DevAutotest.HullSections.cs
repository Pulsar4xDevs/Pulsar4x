using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: a ship put together from hull sections in the real Ship Design window, by mouse (<see cref="HullSectionsScript"/>),
        /// at the Early Tech start: sections end to end, tanks and cabins dropped into them, an engine, panels and boosters onto their skin with
        /// symmetry; parts pulled off, undone, taken out; the ship saved. Then stock ships are given a hull by the switch, and shown in the 3D Preview.
        /// </summary>
        public const string HullSectionsFlag = "--dev-autotest-hull-sections";

        static bool HullSectionsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, HullSectionsFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> HullSectionsScript()
        {
            yield return 30;
            _window.Size = new System.Drawing.Size(1280, 720);
            yield return 10;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            DesignerUiHooks.Recording = true;
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            var io = ImGui.GetIO();
            var work = ImGui.GetMainViewport().WorkPos;
            designer.AutotestPlaceNext = (work + new Vector2(60, 44), new Vector2(1212, 670));
            yield return SettleFrames;
            var editor = designer.AutotestHullEditor;
            int failures = 0;
            void Check(bool ok, string what)
            {
                Log((ok ? "ok: " : "WRONG: ") + what);
                if (!ok)
                    failures++;
            }
            Vector2 Centre(string hook) => DesignerUiHooks.TryGet(hook, out var a, out var b) ? (a + b) / 2 : throw new KeyNotFoundException($"'{hook}' is not drawn");
            IEnumerable<int> Press(Vector2 at)
            {
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
            }
            IEnumerable<int> Click(Vector2 at)
            {
                foreach (int w in Press(at))
                    yield return w;
                io.AddMouseButtonEvent(0, false);
                yield return 4;
            }
            IEnumerable<int> Move(Vector2 from, Vector2 to)
            {
                for (int k = 1; k <= 8; k++)
                {
                    var p = Vector2.Lerp(from, to, k / 8f);
                    io.AddMousePosEvent(p.X, p.Y);
                    yield return 1;
                }
                yield return 2;
            }
            IEnumerable<int> Key(ImGuiKey key)
            {
                io.AddKeyEvent(key, true);
                yield return 2;
                io.AddKeyEvent(key, false);
                yield return 2;
            }
            IEnumerable<int> Search(string text)
            {
                foreach (int w in Click(Centre("component-search")))
                    yield return w;
                io.AddKeyEvent(ImGuiKey.ModCtrl, true);
                io.AddKeyEvent(ImGuiKey.A, true);
                yield return 2;
                io.AddKeyEvent(ImGuiKey.A, false);
                io.AddKeyEvent(ImGuiKey.ModCtrl, false);
                yield return 2;
                foreach (int w in Key(ImGuiKey.Backspace))
                    yield return w;
                io.AddInputCharactersUTF8(text);
                yield return 4;
            }
            IEnumerable<int> Shoot(string name)
            {
                yield return SettleFrames;
                Shot(name);
                yield return 2;
            }
            // Drags a part from the list onto a place in the view, by way of its middle.
            IEnumerable<int> DragPart(ComponentDesign part, Vector2? onto, string? shot = null, int symmetry = 1)
            {
                foreach (int w in Search(part.Name))
                    yield return w;
                var from = Centre("part:" + part.Name);
                var middle = Centre("hull-canvas");
                foreach (int w in Press(from))
                    yield return w;
                foreach (int w in Move(from, middle))
                    yield return w;
                if (onto is { } target)
                    foreach (int w in Move(middle, target))
                        yield return w;
                for (int k = 1; k < symmetry; k++)
                    foreach (int w in Key(ImGuiKey.X))
                        yield return w;
                if (shot != null)
                    foreach (int w in Shoot(shot))
                        yield return w;
                io.AddMouseButtonEvent(0, false);
                yield return 5;
                for (int k = 1; k < symmetry; k++)
                {
                    io.AddKeyEvent(ImGuiKey.ModShift, true);
                    foreach (int w in Key(ImGuiKey.X))
                        yield return w;
                    io.AddKeyEvent(ImGuiKey.ModShift, false);
                    yield return 2;
                }
            }
            IEnumerable<int> Switch(bool onSections)
            {
                DesignerUiHooks.TryGet("designer-hull", out var a, out var b);
                foreach (int w in Click(new Vector2(a.X + (b.X - a.X) * (onSections ? 0.75f : 0.25f), (a.Y + b.Y) / 2)))
                    yield return w;
            }

            // ---- a ship from nothing ----
            designer.Open(null);
            yield return 10;
            foreach (int w in Switch(true))
                yield return w;
            Check(designer.AutotestWorkingDesign!.Hull != null, "the switch gives a new design a hull");
            foreach (int w in Shoot("1-empty"))
                yield return w;
            Check(editor.Spec.Nodes.Count == 0, "with nothing in it yet");
            ComponentDesign Named(string name) => info.ComponentDesigns.Values.First(d => d.Name == name);
            var body = info.ComponentDesigns["default-design-hull-body-9-24"];
            var small = info.ComponentDesigns["default-design-hull-body-9-12"];
            var nose = info.ComponentDesigns["default-design-hull-nose-9"];
            var raptor = info.ComponentDesigns["default-design-raptor"];
            Log("parts on offer: " + string.Join(", ", info.ComponentDesigns.Values.Where(d => d.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipComponent)).Select(d => $"{d.Name}{(HullParts.GoesInside(d, game.StartingGameData) ? " (in)" : "")}")));
            int Count(ComponentDesign d) => editor.Spec.Nodes.Count(n => n.ComponentDesignId == d.UniqueID);
            Vector2 End(int id, string end) => Centre($"hull-end:{id}:{end}");
            Vector2 At(int id) => Centre("hull-part:" + id);
            string Told() => string.Join(" ", editor.Problems.Concat(editor.Warnings));

            foreach (int w in DragPart(body, null, "2-first-section"))
                yield return w;
            int lower = editor.Selected ?? -1;
            Check(Count(body) == 1 && Told() == "", "the first section: " + Told());
            foreach (int w in DragPart(body, End(lower, "fore"), "3-section-on-the-end"))
                yield return w;
            int upper = editor.Selected ?? -1;
            Check(Count(body) == 2 && Told() == "", "a second on its fore end: " + Told());
            foreach (int w in DragPart(nose, End(upper, "fore")))
                yield return w;
            Check(Count(nose) == 1 && Told() == "", "a nose on that: " + Told());
            var tank = Named("Fuel Tank 1000m^3");
            foreach (int w in DragPart(tank, At(lower), "4-tank-inside"))
                yield return w;
            int tankId = editor.Selected ?? -1;
            Check(editor.Assembly!.Find(tankId) is { Inside: true, Node.ParentId: var t } && t == lower && Told() == "", $"a tank in the lower section, {editor.Assembly.UsedOf(lower):0%} full: {Told()}");
            foreach (string name in new[] { "Ship Bridge", "Crew Bunk 7", "Battery 2t" })
            {
                if (info.ComponentDesigns.Values.FirstOrDefault(d => d.Name == name) is not { } part)
                {
                    Log("no " + name);
                    continue;
                }
                foreach (int w in DragPart(part, At(upper), name == "Battery 2t" ? "5-battery-inside" : null))
                    yield return w;
                Check(editor.Assembly!.Parts.Any(p => p.Design == part && p.Inside) && Told() == "", $"{name} in the upper section, {editor.Assembly.UsedOf(upper):0%} full: {Told()}");
            }
            foreach (int w in DragPart(raptor, End(lower, "aft"), "6-engine-on-the-stern"))
                yield return w;
            Check(editor.Assembly!.Parts.Any(p => p.Design == raptor && p.Node is { ParentPoint: "aft", Along: 0 }) && Told() == "", "an engine on the stern: " + Told());
            var panel = info.ComponentDesigns["default-design_solarpanel"];
            foreach (int w in DragPart(panel, At(upper), "7-panels-by-symmetry", 2))
                yield return w;
            Check(Count(panel) == 2 && Told() == "", $"{Count(panel)} panels, one each side: {Told()}");
            foreach (int w in DragPart(small, At(lower) + new Vector2(0, 2), "8-boosters", 3))
                yield return w;
            int booster = editor.Selected ?? -1;
            Check(Count(small) == 3, $"{Count(small)} boosters round the lower section: {Told()}");
            foreach (int w in DragPart(raptor, End(booster, "aft"), "9-engines-on-boosters"))
                yield return w;
            Check(Count(raptor) == 4, $"an engine on each: {Count(raptor)} engines: {Told()}");
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("10-built"))
                yield return w;
            var ship = designer.AutotestWorkingDesign!;
            Check(ship.Components.Sum(c => c.count) == editor.Spec.Nodes.Count, $"the parts list has {ship.Components.Sum(c => c.count)} of {editor.Spec.Nodes.Count}");

            // ---- parts picked up ----
            var before = editor.Spec;
            var at = At(booster);
            foreach (int w in Press(at))
                yield return w;
            foreach (int w in Move(at, at + new Vector2(0, 150)))
                yield return w;
            foreach (int w in Shoot("11-pulled-off"))
                yield return w;
            foreach (int w in Key(ImGuiKey.Escape))
                yield return w;
            var eye = editor.Camera.Eye;
            foreach (int w in Move(at + new Vector2(0, 150), at + new Vector2(60, 150)))
                yield return w;
            io.AddMouseButtonEvent(0, false);
            yield return 5;
            Check(ShipDesignEdit.SameHull(before, editor.Spec) && eye == editor.Camera.Eye, "Esc puts a dragged part back, and the view stays");
            DesignerUiHooks.TryGet("hull-canvas", out var ca, out var cb);
            foreach (int w in Press(at))
                yield return w;
            foreach (int w in Move(at, new Vector2(ca.X - 60, (ca.Y + cb.Y) / 2)))
                yield return w;
            foreach (int w in Shoot("12-off-the-view"))
                yield return w;
            io.AddMouseButtonEvent(0, false);
            yield return 5;
            Check(Count(small) == 0 && Count(raptor) == 1, $"dropped off the view, the boosters are gone: {Count(small)} left, {Count(raptor)} engine");
            foreach (int w in Click(Centre("hull-undo")))
                yield return w;
            Check(ShipDesignEdit.SameHull(before, editor.Spec), "undo puts them back");
            foreach (int w in Click(at))
                yield return w;
            Check(editor.Selected != null && editor.Assembly!.Find(editor.Selected.Value)!.Section != null, "a click chooses a section");
            at = At(upper) + new Vector2(6, 0);
            foreach (int w in Click(at))
                yield return w;
            foreach (int w in Shoot("13-section-chosen"))
                yield return w;
            yield return 30; // not a double click
            foreach (int w in Click(at))
                yield return w;
            Check(editor.Selected is int inner && editor.Assembly!.Find(inner)!.Inside, $"a second click, what is in it: {(editor.Selected is int i ? editor.Assembly!.Find(i)!.Design.Name : "nothing")}");
            foreach (int w in Shoot("14-inside-chosen"))
                yield return w;

            // ---- saved, and read back ----
            var ids = info.ShipDesigns.Keys.ToHashSet();
            foreach (int w in Click(Centre("save-ship-design")))
                yield return w;
            yield return 10;
            var saved = info.ShipDesigns.Values.FirstOrDefault(d => !ids.Contains(d.UniqueID));
            Check(saved is { IsValid: true, Hull: not null } && ShipDesignEdit.SameHull(saved.Hull, editor.Spec), $"saved: {saved?.Name}, valid {saved?.IsValid}, {saved?.Hull?.Nodes.Count} parts");
            foreach (int w in Shoot("15-saved"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            foreach (int w in Shoot("16-preview"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;

            // ---- a hull section in the Component Designer ----
            designer.SetActive(false);
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            Check(ComponentDesignWindow.SelectTemplate("hull-body"), "the hull section is on offer");
            yield return SettleFrames;
            ComponentDetailPreview.AutotestShow3D = true;
            foreach (int w in Shoot("17-component"))
                yield return w;
            Check(ComponentDesignDisplay.GetInstance().AutotestDesigner!.ComponentDesignProperties["Diameter"].MaxValue == 9, "9 m is the widest there is");
            ComponentDetailPreview.AutotestShow3D = false;
            ComponentDesignWindow.GetInstance().SetActive(false);
            designer.SetActive();
            yield return SettleFrames;

            // ---- stock ships, by the switch ----
            foreach (var design in info.ShipDesigns.Values.Where(d => ids.Contains(d.UniqueID)).ToList())
            {
                designer.AutotestSelect(design);
                yield return 10;
                foreach (int w in Switch(true))
                    yield return w;
                yield return 5;
                Log($"{design.Name}: {editor.Assembly?.Parts.Count} parts; " + Told());
                Check(editor.Assembly!.Parts.Count > design.Components.Sum(c => c.count) && Told() == "", design.Name + " in a hull of its own");
                foreach (int w in Shoot("stock-" + design.Name.Split(' ').Last().ToLowerInvariant()))
                    yield return w;
                foreach (int w in Switch(false))
                    yield return w;
                Check(designer.AutotestWorkingDesign!.Hull == null && designer.AutotestWorkingDesign.Components.All(c => !HullParts.IsSection(c.design)), design.Name + " back to its auto layout, no sections left");
            }
            Log(failures == 0 ? "ALL OK" : $"{failures} WRONG");
        }
    }
}
