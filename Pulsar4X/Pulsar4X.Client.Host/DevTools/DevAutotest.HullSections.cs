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
            // Symmetry by its key, with the mouse where it is.
            IEnumerable<int> Symmetry(int wanted)
            {
                for (int k = 0; k < 8 && editor.Symmetry != wanted; k++)
                    foreach (int w in Key(ImGuiKey.X))
                        yield return w;
                Check(editor.Symmetry == wanted, $"X gives symmetry {wanted}");
            }
            // Drags a part from the list onto a place in the view, by way of its middle.
            IEnumerable<int> DragPart(ComponentDesign part, Vector2? onto, string? shot = null, int symmetry = HullEdits.Single, ImGuiKey? turn = null)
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
                if (editor.Symmetry != symmetry)
                    foreach (int w in Symmetry(symmetry))
                        yield return w;
                if (turn is { } pressed)
                    foreach (int w in Key(pressed))
                        yield return w;
                if (shot != null)
                    foreach (int w in Shoot(shot))
                        yield return w;
                io.AddMouseButtonEvent(0, false);
                yield return 5;
                if (symmetry != HullEdits.Single)
                    foreach (int w in Symmetry(HullEdits.Single))
                        yield return w;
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
            foreach (int w in DragPart(raptor, End(booster, "aft"), "9-engines-on-boosters", 1))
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
            foreach (int w in Symmetry(1))
                yield return w;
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
            io.AddMousePosEvent(at.X, at.Y);
            yield return 2;
            foreach (int w in Symmetry(HullEdits.Single))
                yield return w;
            foreach (int w in Press(at))
                yield return w;
            foreach (int w in Move(at, new Vector2(ca.X - 60, (ca.Y + cb.Y) / 2)))
                yield return w;
            io.AddMouseButtonEvent(0, false);
            yield return 5;
            Check(Count(small) == 2 && Count(raptor) == 3, $"with symmetry off only the one is taken: {Count(small)} boosters left, {Count(raptor)} engines");
            foreach (int w in Click(Centre("hull-undo")))
                yield return w;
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

            // ---- a station of the shapes research opens, each made to size in the Component Designer ----
            foreach (string tech in new[] { "tech-industry-basics", "tech-hull-shapes", "tech-hull-ports", "tech-hull-bends", "tech-hull-spheres", "tech-hull-disks", "tech-hull-diameter", "tech-hull-diameter" })
                info.Data.IncrementTechLevel(tech);
            // As a lab tells the client.
            game.Events.Publish(Pulsar4X.Events.Event.Create(Pulsar4X.Events.EventType.ResearchCompleted, game.TimePulse.GameGlobalDateTime, "Hull shapes researched", faction.Id));
            yield return 5;
            designer.SetActive(false);
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            var made = new Dictionary<string, ComponentDesign>();
            foreach (var (template, sizes) in new[]
                     {
                         ("hull-disk", new[] { ("Diameter", 40.0), ("Thickness", 8) }), ("hull-sphere", new[] { ("Diameter", 20.0) }),
                         ("hull-port", new[] { ("Diameter", 6.5), ("Length", 3) }), ("hull-body", new[] { ("Diameter", 6.5), ("Length", 14) }),
                         ("hull-bend", new[] { ("Diameter", 6.5), ("Angle", 90), ("Length", 16) }),
                     })
            {
                Check(ComponentDesignWindow.SelectTemplate(template), template + " is on offer");
                yield return 6;
                foreach (var (name, value) in sizes)
                    ComponentDesignDisplay.GetInstance().AutotestDesigner!.ComponentDesignProperties[name].SetValueFromInput(value);
                ComponentDetailPreview.AutotestShow3D = true;
                foreach (int w in Shoot("20-" + template))
                    yield return w;
                ComponentDetailPreview.AutotestShow3D = false;
                var known = info.ComponentDesigns.Keys.ToHashSet();
                foreach (int w in Click(Centre("component-save")))
                    yield return w;
                yield return 10;
                var fresh = info.ComponentDesigns.Values.FirstOrDefault(d => !known.Contains(d.UniqueID));
                Check(fresh != null && SectionShape.Of(fresh) is { } s && Math.Abs(s.Atb.DiameterM - sizes[0].Item2) < 1e-9, $"saved {fresh?.Name}: {(fresh == null ? "" : fresh.GetAttribute<HullSectionAtb>().AtbDescription())}");
                if (fresh != null)
                    made[template] = fresh;
            }
            ComponentDesignWindow.GetInstance().SetActive(false);
            designer.SetActive();
            yield return SettleFrames;
            // Opened again, the last ship has no changes to ask about.
            designer.AutotestSelect(info.ShipDesigns.Values.First());
            yield return 5;
            designer.Open(null);
            yield return 10;
            if (designer.AutotestWorkingDesign!.Hull == null)
                foreach (int w in Switch(true))
                    yield return w;
            foreach (int w in Shoot("20-empty"))
                yield return w;
            Check(designer.AutotestWorkingDesign!.Hull != null, "a new design of hull sections");
            foreach (int w in DragPart(made["hull-disk"], null))
                yield return w;
            int disk = editor.Selected ?? -1;
            Check(editor.Assembly!.Find(disk)?.Design == made["hull-disk"] && Told() == "", "a disk to begin with: " + Told());
            // A port on its rim, four times round, a hull on that, a bend on the hull.
            while (editor.Symmetry != HullEdits.Single)
                foreach (int w in Click(Centre("hull-symmetry")))
                    yield return w;
            foreach (int w in DragPart(made["hull-port"], At(disk) + new Vector2(-68, 20), "21-ports-on-the-rim", 4))
                yield return w;
            int port = editor.Selected ?? -1;
            Check(Count(made["hull-port"]) == 4 && editor.Assembly!.Find(port)?.Node.ParentPoint == SectionShape.Side && Told() == "", $"{Count(made["hull-port"])} ports on the {editor.Assembly!.Find(port)?.Node.ParentPoint} of the disk: {Told()}");
            editor.Open();
            yield return 5;
            foreach (int w in DragPart(made["hull-body"], End(port, "fore"), "22-a-hull-on-each", 1))
                yield return w;
            int armId = editor.Selected ?? -1;
            Check(Count(made["hull-body"]) == 4 && Told() == "", $"{Count(made["hull-body"])} hulls branching off: {Told()}");
            editor.Open();
            yield return 5;
            foreach (int w in DragPart(made["hull-bend"], End(armId, "fore"), "23-a-bend-on-each", 1))
                yield return w;
            Check(Count(made["hull-bend"]) == 4 && Told() == "", $"{Count(made["hull-bend"])} bends: {Told()}");
            editor.Open();
            yield return 5;
            foreach (int w in DragPart(made["hull-sphere"], End(disk, "fore")))
                yield return w;
            Check(Count(made["hull-sphere"]) == 1 && Told() == "", "a sphere on its middle: " + Told());
            editor.Open();
            yield return 5;
            foreach (int w in DragPart(tank, At(disk), "24-a-tank-in-the-disk"))
                yield return w;
            Check(editor.Assembly!.Parts.Any(p => p.Design == tank && p.Inside) && Told() == "", "a tank inside: " + Told());
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("25-station"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            foreach (int w in Shoot("26-station-preview"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;

            // ---- symmetry off: every part by itself ----
            designer.AutotestSelect(info.ShipDesigns.Values.First());
            yield return 5;
            designer.Open(null);
            yield return 10;
            if (designer.AutotestWorkingDesign!.Hull == null)
                foreach (int w in Switch(true))
                    yield return w;
            foreach (int w in DragPart(made["hull-disk"], null))
                yield return w;
            int hub = editor.Selected ?? -1;
            foreach (int w in DragPart(made["hull-port"], At(hub) + new Vector2(-68, 20), null, 4))
                yield return w;
            int changed = editor.Selected ?? -1;
            editor.Open();
            yield return 5;
            foreach (int w in DragPart(made["hull-body"], End(changed, "fore"), "32-a-hull-on-one-port"))
                yield return w;
            Check(Count(made["hull-body"]) == 1 && Count(made["hull-port"]) == 4 && Told() == "", $"{Count(made["hull-body"])} hull on the one port of {Count(made["hull-port"])}: {Told()}");
            var others = editor.Spec.Nodes.Where(n => n.ComponentDesignId == made["hull-port"].UniqueID && n.Id != changed).ToList();
            editor.Open();
            yield return 5;
            int second = others.Select(n => n.Id).First(n => DesignerUiHooks.TryGet($"hull-end:{n}:fore", out _, out _));
            foreach (int w in DragPart(made["hull-sphere"], End(second, "fore")))
                yield return w;
            Check(Count(made["hull-sphere"]) == 1, "a sphere on another: " + Told());
            foreach (int w in Search(made["hull-body"].Name))
                yield return w;
            foreach (int w in Click(Centre("add:" + made["hull-body"].Name)))
                yield return w;
            Check(Count(made["hull-body"]) == 2, $"+ Add adds one: {Count(made["hull-body"])}");
            int bare = others.Select(n => n.Id).First(n => editor.Spec.Nodes.All(c => c.ParentId != n));
            editor.Selected = bare;
            yield return 2;
            foreach (int w in Click(Centre("hull-do:Remove")))
                yield return w;
            Check(Count(made["hull-port"]) == 3 && editor.Assembly!.Find(bare) == null, $"Remove takes the one: {Count(made["hull-port"])} ports left");
            editor.Selected = changed;
            yield return 2;
            var rolls = editor.Spec.Nodes.ToDictionary(n => n.Id, n => n.RollDeg);
            foreach (int w in Click(Centre("hull-do:Roll")))
                yield return w;
            Check(editor.Spec.Nodes.All(n => (n.RollDeg == rolls[n.Id]) == (n.Id != changed)), "Roll turns the one");
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("33-each-its-own"))
                yield return w;

            // ---- a disk level, upright and on its side ----
            designer.AutotestSelect(info.ShipDesigns.Values.First());
            yield return 5;
            designer.Open(null);
            yield return 10;
            if (designer.AutotestWorkingDesign!.Hull == null)
                foreach (int w in Switch(true))
                    yield return w;
            foreach (int w in DragPart(made["hull-body"], null))
                yield return w;
            int stem = editor.Selected ?? -1;
            foreach (int w in DragPart(made["hull-disk"], End(stem, "fore"), "27-a-disk-by-its-rim", HullEdits.Single, ImGuiKey.F))
                yield return w;
            int saucer = editor.Selected ?? -1;
            Check(Math.Abs(editor.Assembly!.Find(saucer)?.Pose.Fore.Z ?? 0) > 0.99 && Told() == "", "F in hand holds the disk level, by its rim: " + Told());
            editor.Open();
            yield return 5;
            string far = editor.Assembly!.Find(saucer)!.Ends.OrderByDescending(e => editor.Assembly.Find(saucer)!.Pose.Place(e.Position).X).First().Id;
            foreach (int w in DragPart(made["hull-body"], End(saucer, far)))
                yield return w;
            Check(Count(made["hull-body"]) == 2 && editor.Assembly!.Find(editor.Selected ?? -1)?.Pose.Fore.X > 0.99 && Told() == "", "a hull on the far side of its rim: " + Told());
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("28-level"))
                yield return w;
            foreach (int w in Click(At(saucer)))
                yield return w;
            foreach (int w in Key(ImGuiKey.R))
                yield return w;
            foreach (int w in Key(ImGuiKey.R))
                yield return w;
            Check(editor.Selected == saucer && Math.Abs(editor.Assembly!.Find(saucer)!.Pose.Fore.Y) > 0.99 && Told() == "", "R twice stands it upright: " + Told());
            foreach (int w in Shoot("29-upright"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            foreach (int w in Shoot("30-upright-preview"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            designer.AutotestSelect(info.ShipDesigns.Values.First());
            yield return 5;
            designer.Open(null);
            yield return 10;
            if (designer.AutotestWorkingDesign!.Hull == null)
                foreach (int w in Switch(true))
                    yield return w;
            foreach (int w in DragPart(made["hull-disk"], null))
                yield return w;
            int first = editor.Selected ?? -1;
            foreach (int w in Click(Centre("hull-do:Tilt")))
                yield return w;
            Check(Math.Abs(editor.Assembly!.Find(first)!.Pose.Fore.Z) > 0.99, "the Tilt button lays a first disk level");
            foreach (int w in Shoot("31-first-disk-level"))
                yield return w;
            Log(failures == 0 ? "ALL OK" : $"{failures} WRONG");
        }
    }
}
