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
        /// With <see cref="Flag"/>: a ship put together on hull mounts in the real Ship Design window, by mouse (<see cref="HullMountsScript"/>):
        /// the parts of a stock ship are dragged from the parts list one by one, a ring between each two, then one is dragged off and undone,
        /// turned, and the ship saved. Then stock ships are put on mounts by the switch, and shown in the 3D Preview.
        /// </summary>
        public const string HullMountsFlag = "--dev-autotest-hull-mounts";

        static bool HullMountsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, HullMountsFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> HullMountsScript()
        {
            yield return 30;
            _window.Size = new System.Drawing.Size(1280, 720);
            yield return 10;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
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
            // Drags a part from the list, over the middle of the view, onto a point (the fore one) of part 'onto' (null: lets go in the middle).
            IEnumerable<int> DragPart(ComponentDesign part, int? onto, string? shot = null, string point = "fore")
            {
                foreach (int w in Search(part.Name))
                    yield return w;
                var from = Centre("part:" + part.Name);
                var middle = Centre("hull-canvas");
                foreach (int w in Press(from))
                    yield return w;
                foreach (int w in Move(from, middle))
                    yield return w;
                if (onto is int id)
                {
                    var target = Centre($"hull-point:{id}:{point}");
                    foreach (int w in Move(middle, target))
                        yield return w;
                }
                if (shot != null)
                    foreach (int w in Shoot(shot))
                        yield return w;
                io.AddMouseButtonEvent(0, false);
                yield return 5;
            }
            IEnumerable<int> Switch(bool onMounts)
            {
                DesignerUiHooks.TryGet("designer-hull", out var a, out var b);
                foreach (int w in Click(new Vector2(a.X + (b.X - a.X) * (onMounts ? 0.75f : 0.25f), (a.Y + b.Y) / 2)))
                    yield return w;
            }

            // ---- a ship from nothing ----
            designer.Open(null);
            yield return 10;
            foreach (int w in Switch(true))
                yield return w;
            Check(designer.AutotestWorkingDesign!.Hull != null, "the switch puts a new design on hull mounts");
            foreach (int w in Shoot("1-empty"))
                yield return w;
            var stock = info.ShipDesigns.Values.Where(d => d.IsValid && !d.IsObsolete && d.Components.Where(c => MountPoints.IsThruster(c.design)).Sum(c => c.count) == 1)
                .OrderBy(d => Math.Abs(d.Components.Sum(c => c.count) - 7)).First();
            Log($"building the parts of {stock.Name}: " + string.Join(", ", stock.Components.Select(c => $"{c.count} {c.design.Name}")));
            var line = stock.Components.SelectMany(c => Enumerable.Repeat(c.design, c.count)).Reverse().OrderBy(d => MountPoints.IsThruster(d) ? 0 : 1).ToList();
            var ring = info.ComponentDesigns["default-design-hull-ring-4"];
            int wanted = 0;
            int? last = null;
            foreach (var part in line)
            {
                if (last != null)
                {
                    foreach (int w in DragPart(ring, last, wanted == 1 ? "2-dragging-ring" : null))
                        yield return w;
                    wanted++;
                    Check(editor.Spec.Nodes.Count == wanted && editor.Problems.Count == 0, $"a ring on part {last}: {editor.Spec.Nodes.Count} of {wanted} parts, {string.Join(" ", editor.Problems)}");
                    last = editor.Selected;
                }
                foreach (int w in DragPart(part, last, wanted == 4 ? "3-dragging-part" : null))
                    yield return w;
                wanted++;
                Check(editor.Spec.Nodes.Count == wanted && editor.Problems.Count == 0, $"{part.Name}: {editor.Spec.Nodes.Count} of {wanted} parts, {string.Join(" ", editor.Problems)}");
                last = editor.Selected;
            }
            foreach (string warning in editor.Warnings)
                Log("  warning: " + warning);
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("4-built"))
                yield return w;
            var ship = designer.AutotestWorkingDesign!;
            Check(ship.Components.Sum(c => c.count) == wanted, $"the parts list has {ship.Components.Sum(c => c.count)} of {wanted}");

            // ---- a part picked up with what it holds, and put back ----
            var before = editor.Spec;
            int grabbed = editor.Assembly!.Parts[4].Id;
            var at = Centre("hull-part:" + grabbed);
            foreach (int w in Press(at))
                yield return w;
            foreach (int w in Move(at, at + new Vector2(0, 170)))
                yield return w;
            foreach (int w in Shoot("5-pulled-off"))
                yield return w;
            io.AddMouseButtonEvent(0, false);
            yield return 5;
            Check(editor.Problems.Count > 0, "pulled off and let go in space, it is loose: " + string.Join(" ", editor.Problems));
            foreach (int w in Shoot("6-loose"))
                yield return w;
            foreach (int w in Click(Centre("hull-undo")))
                yield return w;
            Check(ShipDesignEdit.SameHull(before, editor.Spec), "undo puts it back");
            at = Centre("hull-part:" + grabbed);
            foreach (int w in Press(at))
                yield return w;
            foreach (int w in Move(at, at + new Vector2(0, 100)))
                yield return w;
            foreach (int w in Key(ImGuiKey.Escape))
                yield return w;
            var eye = editor.Camera.Eye;
            foreach (int w in Move(at + new Vector2(0, 100), at + new Vector2(80, 100)))
                yield return w;
            io.AddMouseButtonEvent(0, false);
            yield return 5;
            Check(ShipDesignEdit.SameHull(before, editor.Spec) && eye == editor.Camera.Eye, "Esc puts a dragged part back, and the view stays");
            foreach (int w in Click(Centre("hull-part:" + grabbed)))
                yield return w;
            Check(editor.Selected != null, "a click selects a part");
            foreach (int w in Key(ImGuiKey.R))
                yield return w;
            Check(!ShipDesignEdit.SameHull(before, editor.Spec) && editor.Problems.Count == 0, "R rolls it");
            foreach (int w in Shoot("7-selected"))
                yield return w;

            // ---- saved, and read back ----
            var ids = info.ShipDesigns.Keys.ToHashSet();
            DesignerUiHooks.TryGet("window", out var wa, out var wb);
            foreach (int w in Click(Centre("save-ship-design")))
                yield return w;
            yield return 10;
            var saved = info.ShipDesigns.Values.FirstOrDefault(d => !ids.Contains(d.UniqueID));
            Check(saved is { IsValid: true, Hull: not null } && ShipDesignEdit.SameHull(saved.Hull, editor.Spec), $"saved: {saved?.Name}, valid {saved?.IsValid}, {saved?.Hull?.Nodes.Count} parts");
            foreach (int w in Shoot("8-saved"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            foreach (int w in Shoot("9-preview"))
                yield return w;

            // ---- a station round a hub, its arms filled in ----
            info.Data.Unlock("hull-hub");
            var hub = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(faction, info.Data,
                new Pulsar4X.Blueprints.ComponentDesignBlueprint { UniqueID = "autotest-hub", Name = "Hub Mount", TemplateId = "hull-hub" });
            designer.Open(null);
            yield return 10;
            Check(designer.AutotestWorkingDesign!.Hull is { Nodes.Count: 0 }, "the next new design starts on hull mounts too");
            DesignerUiHooks.TryGet("designer-mode", out var ma, out var mb);
            foreach (int w in Click(new Vector2(ma.X + (mb.X - ma.X) * 0.75f, (ma.Y + mb.Y) / 2)))
                yield return w;
            foreach (int w in DragPart(hub, null))
                yield return w;
            var arm = info.ComponentDesigns.Values.First(d => d.Name == "Cargo Hold 1000m^3");
            foreach (int w in DragPart(arm, editor.Selected, null, "port"))
                yield return w;
            Check(editor.Spec.Nodes.Count == 2 && editor.Problems.Count == 0, "an arm on the hub's port side");
            foreach (int w in Click(Centre("hull-do:Fill 3 matching")))
                yield return w;
            Check(editor.Spec.Nodes.Count == 5 && editor.Problems.Count == 0, "and one on each other side: " + string.Join(" ", editor.Problems.Concat(editor.Warnings)));
            foreach (int w in Shoot("10-station"))
                yield return w;

            // ---- solar arrays of one to four panels, in the line of a ship ----
            designer.AutotestSelect(stock); // leaves the unsaved station without its question
            yield return 5;
            designer.Open(null);
            yield return 10;
            int? end = null;
            int parts = 0;
            var tank = info.ComponentDesigns["default-design-fuel-tank-1500"];
            var arrays = new[] { "default-design_solarpanel", "default-design_solararray-2", "default-design_solararray-3", "default-design_solararray-4" }.Select(id => info.ComponentDesigns[id]);
            foreach (var part in arrays.SelectMany(a => new[] { tank, ring, a, ring }))
            {
                foreach (int w in DragPart(part, end, parts == 14 ? "12-dragging-array" : null))
                    yield return w;
                parts++;
                Check(editor.Spec.Nodes.Count == parts && editor.Problems.Count == 0 && editor.Warnings.Count == 0, $"{part.Name}: {editor.Spec.Nodes.Count} of {parts} parts, {string.Join(" ", editor.Problems.Concat(editor.Warnings))}");
                end = editor.Selected;
            }
            editor.Open();
            yield return 5;
            foreach (int w in Shoot("13-arrays"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;
            foreach (int w in Shoot("14-arrays-preview"))
                yield return w;
            foreach (int w in Click(Centre("ship-3d-preview")))
                yield return w;

            // The Component Designer's views follow the Panels slider.
            designer.SetActive(false);
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            Check(ComponentDesignWindow.SelectTemplate("solarArray"), "the solar array is on offer");
            yield return SettleFrames;
            foreach (int panels in new[] { 1, 3, 4 })
            {
                ComponentDesignDisplay.GetInstance().AutotestDesigner!.ComponentDesignProperties["Panels"].SetValueFromInput(panels);
                ComponentDetailPreview.AutotestShow3D = panels != 3;
                foreach (int w in Shoot($"15-component-{panels}"))
                    yield return w;
            }
            ComponentDetailPreview.AutotestShow3D = false;
            ComponentDesignWindow.GetInstance().SetActive(false);
            designer.SetActive();
            yield return SettleFrames;

            // ---- stock ships, by the switch ----
            // First with rings alone: a line has one stern, so a ship of two engines keeps one loose. Then with the Cluster Plate.
            var twin = info.ShipDesigns.Values.First(d => d.Name == "Freighter");
            designer.AutotestSelect(twin);
            yield return 10;
            foreach (int w in Switch(true))
                yield return w;
            Check(editor.Problems.Count == 1, "a two-engine ship on rings alone: " + string.Join(" ", editor.Problems));
            foreach (int w in Shoot("11-two-engines"))
                yield return w;
            foreach (int w in Switch(false))
                yield return w;
            info.Data.Unlock("hull-cluster");
            Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(faction, info.Data,
                new Pulsar4X.Blueprints.ComponentDesignBlueprint { UniqueID = "autotest-cluster", Name = "Cluster Plate", TemplateId = "hull-cluster" });
            yield return 5;
            foreach (string name in new[] { "Freighter", "Tanker", "Sanctum Adroit Gunship", "Miner" })
            {
                if (info.ShipDesigns.Values.FirstOrDefault(d => d.Name == name) is not { } design)
                    continue;
                designer.AutotestSelect(design);
                yield return 10;
                foreach (int w in Switch(true))
                    yield return w;
                yield return 5;
                Log($"{name}: {editor.Assembly?.Parts.Count} parts; " + string.Join(" ", editor.Problems.Concat(editor.Warnings)));
                Check(editor.Assembly!.Parts.Count > design.Components.Sum(c => c.count) && editor.Problems.Count == 0, name + " stacked in one piece");
                foreach (int w in Shoot("stock-" + name.Split(' ').Last().ToLowerInvariant()))
                    yield return w;
                foreach (int w in Switch(false))
                    yield return w;
                Check(designer.AutotestWorkingDesign!.Hull == null && designer.AutotestWorkingDesign.Components.All(c => !MountPoints.IsMount(c.design)), name + " back to its auto layout, no mounts left");
            }
            Log(failures == 0 ? "ALL OK" : $"{failures} WRONG");
        }
    }
}
