using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Damage;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the ship designer usability play test (designer overhaul phase 0, <see cref="DesignerPlayScript"/>).
        /// Six ships are built through the real Ship Design window (mouse clicks and typing through ImGui's input queue), then
        /// each is put through the moves a player makes; every step logs its errors and warnings before and after, parts that
        /// moved without being touched, actions that did nothing, the nose wanted and used, hull poke-through and the 3D view's share
        /// of the window. The steps also go to designer-play.md in the folder. Repeatable after the overhaul: controls added later
        /// (named in <see cref="DesignerUiHooks"/>) are used when they are drawn.
        /// </summary>
        public const string DesignerPlayFlag = "--dev-autotest-designer-play";

        static bool DesignerPlayFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DesignerPlayFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>One step of the play test, for the table in designer-play.md.</summary>
        sealed record PlayStep(string Ship, string Action, string ErrorsBefore, string ErrorsAfter, string NewIssues, int MovedUntouched,
            bool NoOp, string Note, double Ms);

        IEnumerable<int> DesignerPlayScript()
        {
            yield return 30;
            _window.Size = new System.Drawing.Size(1280, 720);
            yield return 10;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {Scenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var info = faction.GetDataBlob<FactionInfoDB>();
            var data = ShipDesignLayout.DataFor(info);
            DesignerUiHooks.Recording = true;
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            yield return SettleFrames;

            var steps = new List<PlayStep>();
            var Unreachable = new List<string>();
            var io = ImGui.GetIO();

            // ---- input through ImGui's queue, as a player's ----
            IEnumerable<int> MoveMouse(Vector2 at)
            {
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
            }
            IEnumerable<int> ClickAt(Vector2 at, int button = 0)
            {
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(button, true);
                yield return 2;
                io.AddMouseButtonEvent(button, false);
                yield return 3;
            }
            bool Has(string hook) => DesignerUiHooks.TryGet(hook, out _, out _);
            Vector2 Centre(string hook)
            {
                DesignerUiHooks.TryGet(hook, out var a, out var b);
                return (a + b) / 2;
            }
            IEnumerable<int> Click(string hook, int button = 0)
            {
                for (int tries = 0; tries < 10 && !Has(hook); tries++)
                    yield return 1;
                // In screen layouts A and C a control can sit on a tab not shown, or in a closed drawer: open it as a player would.
                string? tab = hook.StartsWith("add:") || hook == "component-search" ? "tab-parts"
                    : hook == "create-new" ? "tab-designs"
                    : hook.StartsWith("row-") ? "tab-design"
                    : hook == "fix-all" ? "tab-check"
                    : null;
                if (!Has(hook) && tab != null)
                {
                    string drawer = tab is "tab-parts" or "tab-designs" ? "left-toggle" : "right-toggle";
                    if (!Has(tab) && Has(drawer))
                    {
                        foreach (int w in ClickAt(Centre(drawer)))
                            yield return w;
                        yield return 15;
                    }
                    if (Has(tab))
                    {
                        foreach (int w in ClickAt(Centre(tab)))
                            yield return w;
                        yield return 3;
                    }
                }
                for (int tries = 0; tries < 20 && !Has(hook); tries++)
                    yield return 1;
                if (!Has(hook))
                {
                    Log($"  control '{hook}' not drawn: not clicked");
                    Unreachable.Add(hook + " (not drawn)");
                    yield break;
                }
                if (DesignerUiHooks.IsClipped(hook))
                {
                    Log($"  control '{hook}' is drawn but clipped out of view: a player cannot click it");
                    Unreachable.Add(hook + " (clipped)");
                    yield break;
                }
                foreach (int w in ClickAt(Centre(hook), button))
                    yield return w;
            }
            IEnumerable<int> Drag(Vector2 from, Vector2 to)
            {
                io.AddMousePosEvent(from.X, from.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                const int Steps = 12;
                for (int k = 1; k <= Steps; k++)
                {
                    var p = Vector2.Lerp(from, to, k / (float)Steps);
                    io.AddMousePosEvent(p.X, p.Y);
                    yield return 1;
                }
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return 4;
            }
            IEnumerable<int> Type(string hook, string text)
            {
                foreach (int w in Click(hook))
                    yield return w;
                io.AddKeyEvent(ImGuiKey.ModCtrl, true);
                io.AddKeyEvent(ImGuiKey.A, true);
                yield return 1;
                io.AddKeyEvent(ImGuiKey.A, false);
                io.AddKeyEvent(ImGuiKey.ModCtrl, false);
                yield return 1;
                io.AddKeyEvent(ImGuiKey.Backspace, true);
                yield return 1;
                io.AddKeyEvent(ImGuiKey.Backspace, false);
                yield return 1;
                io.AddInputCharactersUTF8(text);
                yield return 3;
            }
            IEnumerable<int> Run(params IEnumerable<int>[] parts)
            {
                foreach (var part in parts)
                    foreach (int w in part)
                        yield return w;
            }

            // ---- what the designer shows ----
            ShipDesign Design() => designer.AutotestWorkingDesign ?? throw new InvalidOperationException("no working design");
            ShipLayoutEditor Editor() => designer.AutotestLayoutEditor;
            string Issues(LayoutValidationResult r)
                => r.Errors.Count + r.Warnings.Count == 0 ? "none"
                    : string.Join("; ", r.Errors.Select(e => "E " + e.Code + " " + Short(e.SlotId)).Concat(r.Warnings.Select(e => "W " + e.Code + " " + Short(e.SlotId))));
            string Short(string slotId)
            {
                var names = ShipDesignLayout.SlotNames(Design());
                return names.TryGetValue(slotId, out var n) ? n : slotId;
            }
            HashSet<string> IssueKeys(LayoutValidationResult r)
                => r.Errors.Select(e => "E " + e.Code + " " + Short(e.SlotId)).Concat(r.Warnings.Select(e => "W " + e.Code + " " + Short(e.SlotId))).ToHashSet();
            // Placements keyed by component name and copy, so a list reorder (which renames slot ids) still compares like for like.
            Dictionary<string, SlotPlacement> ByPart(ShipDesign d)
            {
                var names = ShipDesignLayout.SlotNames(d);
                var map = new Dictionary<string, SlotPlacement>();
                foreach (var s in d.Layout?.Slots ?? Array.Empty<SlotPlacement>())
                    map[names.TryGetValue(s.SlotId, out var n) ? n : s.SlotId] = s;
                return map;
            }
            int Moved(Dictionary<string, SlotPlacement> before, Dictionary<string, SlotPlacement> after, ISet<string> touched, List<string>? which = null)
            {
                int n = 0;
                foreach (var (key, a) in after)
                {
                    if (touched.Contains(key) || !before.TryGetValue(key, out var b))
                        continue;
                    if ((a.RectM.Centre - b.RectM.Centre).Length > 0.01 || a.RotationDeg != b.RotationDeg)
                    {
                        n++;
                        which?.Add(key);
                    }
                }
                return n;
            }
            string NoseNote(ShipDesign d)
            {
                var wanted = ShipDesignLayout.StyleFor(d).Ends.Nose;
                var used = d.Layout?.Ends.Nose;
                return wanted == used ? $"nose {used}" : $"nose wanted {wanted}, used {used} (silent fallback)";
            }

            string currentShip = "";
            // Runs one action, timing it and logging what changed. touched: the part names the action means to move (and their
            // twin and stack, found after).
            IEnumerable<int> Act(string action, Func<IEnumerable<int>> body, Func<string, IEnumerable<string>>? touchedBy = null, string? target = null)
            {
                var d0 = Design();
                var check0 = d0.ValidateLayout(data);
                var before = ByPart(d0);
                var layout0 = d0.Layout;
                var clock = Stopwatch.StartNew();
                foreach (int w in body())
                    yield return w;
                yield return 3;
                var d1 = Design();
                var check1 = d1.ValidateLayout(data);
                var after = ByPart(d1);
                var touched = new HashSet<string>();
                if (target != null)
                {
                    touched.Add(target);
                    // Its twin and stack move with it by design: they are not "untouched".
                    var names = ShipDesignLayout.SlotNames(d1);
                    var id = names.FirstOrDefault(kv => kv.Value == target).Key;
                    if (id != null && d1.Layout != null)
                    {
                        if (ShipDesignLayout.MirrorTwinOf(layout0 ?? d1.Layout, id) is { } twin && names.TryGetValue(twin, out var tn))
                            touched.Add(tn);
                        foreach (var s in ShipDesignLayout.StackOf(layout0 ?? d1.Layout, id))
                            if (names.TryGetValue(s, out var sn))
                                touched.Add(sn);
                    }
                }
                var which = new List<string>();
                int moved = Moved(before, after, touched, which);
                bool noop = layout0 != null && d1.Layout != null && ShipDesignLayout.SamePlan(layout0, d1.Layout) && action != "build";
                var added = IssueKeys(check1);
                added.ExceptWith(IssueKeys(check0));
                string note = NoseNote(d1) + (which.Count > 0 ? "; moved untouched: " + string.Join(", ", which.Take(8)) + (which.Count > 8 ? ", ..." : "") : "");
                var step = new PlayStep(currentShip, action + (target != null ? $" [{target}]" : ""), Issues(check0), Issues(check1),
                    added.Count == 0 ? "-" : string.Join("; ", added), moved, noop, note, clock.Elapsed.TotalMilliseconds);
                steps.Add(step);
                Log($"  {step.Action}: {(noop ? "NO-OP; " : "")}errors {check0.Errors.Count}->{check1.Errors.Count}, warnings {check0.Warnings.Count}->{check1.Warnings.Count}, new: {step.NewIssues}; untouched moved {moved}; {note}");
            }

            IEnumerable<int> Shoot(string name)
            {
                yield return SettleFrames;
                Shot(name);
                yield return 2;
            }

            void Measure(string label)
            {
                if (!DesignerUiHooks.TryGet("canvas", out var a, out var b) || !DesignerUiHooks.TryGet("window", out var wa, out var wb))
                {
                    Log($"  {label}: canvas not drawn");
                    return;
                }
                var c = b - a;
                var win = wb - wa;
                double shareWindow = c.X * c.Y / (_window.Width * (double)_window.Height);
                double shareDesigner = c.X * c.Y / (win.X * (double)win.Y);
                string line = FormattableString.Invariant($"{label}: window {_window.Width}x{_window.Height}, designer {win.X:0}x{win.Y:0}, layout view {c.X:0}x{c.Y:0} = {100 * shareWindow:0.0}% of the window, {100 * shareDesigner:0.0}% of the designer");
                Log("  " + line);
                steps.Add(new PlayStep(currentShip, "measure " + label, "", "", "", 0, false, line, 0));
            }

            void PlaceDesigner()
            {
                var viewport = ImGui.GetMainViewport();
                designer.AutotestPlaceNext = (viewport.WorkPos + new Vector2(ShipDesignWindow.DesignerMargin, ShipDesignWindow.DesignerTop),
                    ShipDesignWindow.FitDesignerSize(new Vector2(_window.Width, _window.Height), ShipDesignWindow.SelectorWidth));
            }

            // ---- the parts on offer, by role ----
            var parts = info.ComponentDesigns.Values
                .Where(c => c.ComponentMountType.HasFlag(ComponentMountType.ShipComponent) && !c.IsObsolete)
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            Log($"{parts.Count} ship components on offer: " + string.Join(", ", parts.Select(c => $"{c.Name} ({ShipDesignLayout.CategoryOf(c)})")));
            bool IsLauncher(ComponentDesign c) => c.HasAttribute<MissileLauncherAtb>();
            ComponentDesign? Pick(string role)
            {
                var cat = new Func<ComponentDesign, CoreCategory>(ShipDesignLayout.CategoryOf);
                IEnumerable<ComponentDesign> q = role switch
                {
                    "bridge" => parts.Where(c => cat(c) == CoreCategory.Bridge),
                    "crew" => parts.Where(c => cat(c) == CoreCategory.Crew),
                    "reactor" => parts.Where(c => cat(c) == CoreCategory.Reactor).OrderBy(c => c.VolumePerUnit),
                    "battery" => parts.Where(c => cat(c) == CoreCategory.Other && c.HasAttribute<EnergyStoreAtb>()),
                    "fuel" => parts.Where(c => cat(c) == CoreCategory.Fuel).OrderBy(c => c.VolumePerUnit),
                    "engine" => parts.Where(c => cat(c) == CoreCategory.Engines && c.HasAttribute<NewtonionThrustAtb>()).OrderBy(c => c.VolumePerUnit),
                    "cargo" => parts.Where(c => cat(c) == CoreCategory.Cargo && c.TryGetAttribute<CargoStorageAtb>(out var s) && s.StoreTypeID != ShipDesignLayout.OrdnanceStoreTypeId),
                    "magazine" => parts.Where(c => c.TryGetAttribute<CargoStorageAtb>(out var s) && s.StoreTypeID == ShipDesignLayout.OrdnanceStoreTypeId),
                    "turret" => parts.Where(c => cat(c) == CoreCategory.Weapons && !IsLauncher(c))
                        .OrderBy(c => c.Name.Contains("Turret") || c.Name.Contains("Autocannon") ? 0 : 1).ThenBy(c => c.VolumePerUnit),
                    "pd" => parts.Where(c => c.Name.Contains("Point Defence") || c.Name.Contains("CIWS")),
                    "gun" => parts.Where(c => cat(c) == CoreCategory.Weapons && !IsLauncher(c)).OrderByDescending(c => c.VolumePerUnit),
                    "launcher" => parts.Where(IsLauncher),
                    "sensor" => parts.Where(c => cat(c) == CoreCategory.Sensors).OrderBy(c => c.VolumePerUnit),
                    "bay" => parts.Where(c => ShipDesignLayout.TemplateShapeOf(c, data)?.Placement.SpansBeam == true),
                    _ => Enumerable.Empty<ComponentDesign>(),
                };
                return q.FirstOrDefault();
            }

            var ships = new (string Name, string Tag, (string Role, int Count)[] Parts, bool Rounded)[]
            {
                ("Warship", "warship", new[] { ("bridge", 1), ("crew", 1), ("reactor", 1), ("battery", 1), ("fuel", 2), ("engine", 2), ("sensor", 1), ("gun", 1), ("turret", 4) }, false),
                ("Freighter", "freighter", new[] { ("bridge", 1), ("crew", 1), ("reactor", 1), ("battery", 1), ("cargo", 4), ("bay", 1), ("fuel", 2), ("engine", 2) }, false),
                ("Carrier", "carrier", new[] { ("bridge", 1), ("crew", 2), ("reactor", 2), ("battery", 1), ("bay", 2), ("fuel", 2), ("engine", 3), ("pd", 4), ("sensor", 1) }, false),
                ("Missile boat", "missileboat", new[] { ("bridge", 1), ("crew", 1), ("reactor", 1), ("battery", 1), ("launcher", 4), ("magazine", 2), ("sensor", 1), ("fuel", 1), ("engine", 2) }, false),
                ("Courier", "courier", new[] { ("bridge", 1), ("reactor", 1), ("battery", 1), ("fuel", 1), ("engine", 1) }, false),
                ("Rounded nose", "rounded", new[] { ("bridge", 1), ("crew", 1), ("reactor", 1), ("battery", 1), ("fuel", 1), ("engine", 2), ("sensor", 2), ("gun", 1) }, true),
            };

            int shipNo = 0;
            foreach (var ship in ships)
            {
                shipNo++;
                currentShip = ship.Name;
                string tag = $"{shipNo}-{ship.Tag}";
                Log($"==== {ship.Name} ====");
                _window.Size = new System.Drawing.Size(1280, 720);
                yield return 5;
                PlaceDesigner();
                yield return 5;
                // A new design through the window (Discard when it asks about the last one's unsaved edits).
                DesignerUiHooks.Clear();
                yield return 2;
                foreach (int w in Click("create-new"))
                    yield return w;
                yield return 5;
                if (Has("discard"))
                {
                    foreach (int w in Click("discard"))
                        yield return w;
                    yield return 5;
                }

                // Build it: type each part's name into the search box, press its + Add, then + on its row for the copies.
                var buildClock = Stopwatch.StartNew();
                int row = 0;
                foreach (var (role, count) in ship.Parts)
                {
                    var part = Pick(role);
                    if (part == null)
                    {
                        Log($"  no part for role {role}: left out");
                        continue;
                    }
                    foreach (int w in Run(Type("component-search", part.Name), Click("add:" + part.Name)))
                        yield return w;
                    yield return 4;
                    // The copies with + on the part's row; when + cannot be clicked, + Add again (a row per copy).
                    for (int k = 1; k < count; k++)
                    {
                        int had = Design().Components.Count > row ? Design().Components[row].count : 0;
                        foreach (int w in Click("row-plus:" + row))
                            yield return w;
                        if (Design().Components.Count > row && Design().Components[row].count > had)
                            continue;
                        foreach (int w in Click("add:" + part.Name))
                            yield return w;
                        row++;
                    }
                    row++;
                    yield return 2;
                }
                foreach (int w in Type("component-search", ""))
                    yield return w;
                yield return SettleFrames;
                var built = Design();
                Log($"  built {built.Components.Count} rows, {built.Components.Sum(c => c.count)} parts in {buildClock.Elapsed.TotalSeconds:0.0} s: " +
                    string.Join(", ", built.Components.Select(c => $"{c.design.Name} x{c.count}")));
                foreach (int w in Act("build", () => Enumerable.Empty<int>()))
                    yield return w;
                Measure("1280x720, normal");
                foreach (int w in Shoot($"{tag}-01-built-1280"))
                    yield return w;

                // 1. The list order: is the layout fore to aft in the list's order? Then move the first row down.
                string Order(ShipDesign d)
                {
                    var names = ShipDesignLayout.SlotNames(d);
                    return string.Join(" > ", d.Layout!.Slots.Where(s => s.Side == SlotSide.Inside)
                        .OrderByDescending(s => s.RectM.Centre.X).Select(s => names[s.SlotId]).Distinct());
                }
                Log("  internal fore to aft: " + Order(Design()));
                Log("  list order: " + string.Join(" > ", Design().Components.Select(c => c.design.Name)));
                foreach (int w in Act("list: move row 1 down", () => Click("row-down:0")))
                    yield return w;
                Log("  internal fore to aft after: " + Order(Design()));
                foreach (int w in Act("list: move it back up", () => Click("row-up:1")))
                    yield return w;

                // 2. Fore on the front part, Aft on the rear part (selected by clicking it on the plan).
                SlotPlacement? FrontPart() => Design().Layout!.Slots.OrderByDescending(s => s.RectM.MaxX).FirstOrDefault();
                SlotPlacement? RearPart() => Design().Layout!.Slots.OrderBy(s => s.RectM.MinX).FirstOrDefault();
                IEnumerable<int> Select(SlotPlacement slot)
                {
                    var t = Editor().AutotestTransform;
                    if (t == null)
                        yield break;
                    // The middle of the part's footprint, or of its smallest piece under the cursor.
                    foreach (int w in ClickAt(t.Value.ToScreen(slot.RectM.Centre)))
                        yield return w;
                    if (Editor().AutotestSelectedSlotId != slot.SlotId)
                        Log($"  clicking {Short(slot.SlotId)} selected {(Editor().AutotestSelectedSlotId is { } s ? Short(s) : "nothing")}");
                }
                var names0 = ShipDesignLayout.SlotNames(Design());
                if (FrontPart() is { } front)
                {
                    string name = names0[front.SlotId];
                    foreach (int w in Act("Fore on the front part", () => Run(Select(front), Click("snap-fore")), target: name))
                        yield return w;
                    Log("    message: " + (Editor().AutotestStatus ?? "(none)"));
                    foreach (int w in Act("Fore again", () => Click("snap-fore"), target: name))
                        yield return w;
                    Log("    message: " + (Editor().AutotestStatus ?? "(none)"));
                }
                if (RearPart() is { } rear)
                {
                    string name = names0[rear.SlotId];
                    foreach (int w in Act("Aft on the rear part", () => Run(Select(rear), Click("snap-aft")), target: name))
                        yield return w;
                    Log("    message: " + (Editor().AutotestStatus ?? "(none)"));
                }
                foreach (int w in Shoot($"{tag}-02-fore-aft"))
                    yield return w;

                // 3. Rotate the biggest internal part that is not an engine (the rotate buttons when drawn, else the right-click menu).
                var internalPart = Design().Layout!.Slots.Where(s => s.Side == SlotSide.Inside)
                    .Where(s => ShipDesignLayout.CategoryOf(Design().Components.First(c => c.design.UniqueID == s.ComponentDesignId).design) != CoreCategory.Engines)
                    .OrderByDescending(s => s.RectM.Area).FirstOrDefault();
                if (internalPart != null)
                {
                    string name = ShipDesignLayout.SlotNames(Design())[internalPart.SlotId];
                    var at = Editor().AutotestTransform?.ToScreen(internalPart.RectM.Centre) ?? Vector2.Zero;
                    IEnumerable<int> Rotate()
                    {
                        foreach (int w in Select(internalPart))
                            yield return w;
                        if (Has("rotate-cw"))
                        {
                            foreach (int w in Click("rotate-cw"))
                                yield return w;
                            yield break;
                        }
                        foreach (int w in ClickAt(at, 1))
                            yield return w;
                        yield return 3;
                        foreach (int w in Click(internalPart.RotationDeg % 180 == 0 ? "menu-rotate90" : "menu-rotate0"))
                            yield return w;
                    }
                    foreach (int w in Act("rotate a quarter turn", Rotate, target: name))
                        yield return w;
                    foreach (int w in Shoot($"{tag}-03-rotated"))
                        yield return w;
                }

                // 4. Drag a turret (else any weapon or launcher) to a few places on the plan and count the errors.
                var gun = Design().Layout!.Slots.Where(s => s.Side != SlotSide.Inside)
                    .Where(s => ShipDesignLayout.CategoryOf(Design().Components.First(c => c.design.UniqueID == s.ComponentDesignId).design) == CoreCategory.Weapons)
                    .OrderBy(s => s.RectM.Area).FirstOrDefault();
                if (gun != null)
                {
                    string name = ShipDesignLayout.SlotNames(Design())[gun.SlotId];
                    var bounds = Design().Layout!.ArmorOutlineM.Bounds;
                    var spots = new (string Label, Vec2 To)[]
                    {
                        ("midships, port armour", new Vec2((bounds.MinX + bounds.MaxX) / 2, bounds.MaxY)),
                        ("by the nose tip", new Vec2(bounds.MaxX - 0.5, 0)),
                        ("aft quarter, starboard armour", new Vec2(bounds.MinX + bounds.Length * 0.25, bounds.MinY)),
                        ("inside, on the centreline", new Vec2((bounds.MinX + bounds.MaxX) / 2, 0)),
                    };
                    foreach (var (label, to) in spots)
                    {
                        IEnumerable<int> DragIt()
                        {
                            var slot = Design().Layout!.Slots.FirstOrDefault(s => ShipDesignLayout.SlotNames(Design())[s.SlotId] == name);
                            var t = Editor().AutotestTransform;
                            if (slot == null || t == null)
                                yield break;
                            foreach (int w in Drag(t.Value.ToScreen(slot.RectM.Centre), t.Value.ToScreen(to)))
                                yield return w;
                        }
                        foreach (int w in Act("drag weapon " + label, DragIt, target: name))
                            yield return w;
                    }
                    foreach (int w in Shoot($"{tag}-04-weapon-dragged"))
                        yield return w;
                    // Fix all, when the drags left errors (the button is on the Check tab in layouts A and C; Click opens it).
                    if (Design().ValidateLayout(data).Errors.Count > 0)
                    {
                        foreach (int w in Act("Fix all", () => Click("fix-all")))
                            yield return w;
                        Log("    message: " + (Editor().AutotestStatus ?? "(none)"));
                        foreach (int w in Shoot($"{tag}-04b-fix-all"))
                            yield return w;
                        if (Has("tab-design"))
                            foreach (int w in Click("tab-design"))
                                yield return w;
                    }
                }

                // 5. The nose: what the default style wants and what the layout used; then Rounded set on the design's own rules.
                Log("  " + NoseNote(Design()));
                if (ship.Rounded)
                {
                    IEnumerable<int> SetRounded()
                    {
                        var d = Design();
                        var style = ShipDesignLayout.StyleFor(d);
                        var o = d.LayoutStyleOverrides ?? new LayoutStyle { Id = style.Id, Scope = LayoutStyleScope.Design };
                        d.LayoutStyleOverrides = o with { NoseShape = HullEndShape.Rounded };
                        d.Relayout(data);
                        yield return 3;
                    }
                    foreach (int w in Act("rules: nose Rounded (design rule)", SetRounded))
                        yield return w;
                    var showRules = ShipDesignWindow.ScreenLayout == ShipDesignWindow.DesignerScreenLayout.Columns
                        ? Run(Click("rules"), Shoot($"{tag}-05-rules-rounded"), Click("rules"))
                        : Run(Click("tab-rules"), Shoot($"{tag}-05-rules-rounded"), Click("tab-design"));
                    foreach (int w in showRules)
                        yield return w;
                }

                // 6. 3D: side, top and iso, the supports up close, and poke-through.
                var design = Design();
                var scene = ShipSceneBuilder.BuildForDesign(design, data!);
                if (scene != null)
                {
                    var inside = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
                    var pokes = HullPokeThrough.Measure(scene, inside);
                    string pokeLine = pokes.Count == 0 ? "no part pokes through the 3D hull"
                        : $"{pokes.Count} part(s) poke through the 3D hull: " + string.Join(", ", pokes.Select(p => FormattableString.Invariant($"{Short(p.SlotId)} {p.DepthM:0.00} m")));
                    Log("  " + pokeLine);
                    steps.Add(new PlayStep(currentShip, "3D poke-through", "", "", "", 0, false, pokeLine, 0));
                }
                foreach (int w in Click("view-toggle"))
                    yield return w;
                yield return SettleFrames;
                var view = Editor().AutotestView3D;
                Measure("1280x720, 3D");
                foreach (var (shot, yaw, pitch) in new[] { ("iso", 215f, 25f), ("side", 90f, 3f), ("top", 90f, 89f) })
                {
                    view.Camera.SetView(yaw, pitch);
                    foreach (int w in Shoot($"{tag}-06-3d-{shot}"))
                        yield return w;
                }
                var supports = ShipSupports.Of(design, design.Layout!, info.Data, data);
                if (supports.FirstOrDefault(s => !s.Radial) is { } support)
                {
                    float distance = view.Camera.Distance;
                    view.Camera.SetView(200f, 30f);
                    view.Camera.Target = new Vector3((float)support.PlanRect.Centre.X, (float)support.PlanRect.Centre.Y, 0);
                    view.Camera.Distance = (float)Math.Max(4, 3 * Math.Max(support.PlanRect.Length, support.PlanRect.Width));
                    foreach (int w in Shoot($"{tag}-07-3d-supports"))
                        yield return w;
                    view.Camera.Distance = distance;
                }
                // Expand exists in screen layout B only; A and C give the view its room already.
                if (ShipDesignWindow.ScreenLayout == ShipDesignWindow.DesignerScreenLayout.Columns)
                {
                    foreach (int w in Click("expand"))
                        yield return w;
                    view.Camera.SetView(215f, 25f);
                    yield return SettleFrames;
                    Measure("1280x720, 3D expanded");
                    foreach (int w in Shoot($"{tag}-08-3d-expanded-1280"))
                        yield return w;
                    foreach (int w in Click("expand"))
                        yield return w;
                }
                foreach (int w in Click("view-toggle"))
                    yield return w;

                // 7. The full window at 1920x1080 (first and last ship).
                if (shipNo == 1 || shipNo == ships.Length)
                {
                    _window.Size = new System.Drawing.Size(1920, 1080);
                    yield return 10;
                    PlaceDesigner();
                    yield return SettleFrames;
                    Measure("1920x1080, normal");
                    foreach (int w in Shoot($"{tag}-09-built-1920"))
                        yield return w;
                    _window.Size = new System.Drawing.Size(1280, 720);
                    yield return 10;
                }
            }

            // ---- each screen layout, with the last ship, at both sizes, in 2D and 3D ----
            currentShip = "Screen layouts";
            Log("==== Screen layouts ====");
            var layoutHooks = new[] { ("A", "layout-A"), ("B", "layout-B"), ("C", "layout-C") };
            foreach (var (size, w0, h0) in new[] { ("1280", 1280, 720), ("1920", 1920, 1080) })
            {
                _window.Size = new System.Drawing.Size(w0, h0);
                yield return 10;
                PlaceDesigner();
                yield return SettleFrames;
                foreach (var (letter, hook) in layoutHooks)
                {
                    if (!Has(hook))
                    {
                        Log($"  screen layout {letter}: no switch drawn");
                        continue;
                    }
                    foreach (int w in Click(hook))
                        yield return w;
                    yield return SettleFrames;
                    Measure($"{w0}x{h0}, layout {letter}, 2D");
                    foreach (int w in Shoot($"layout-{letter}-{size}-2d"))
                        yield return w;
                    foreach (int w in Click("view-toggle"))
                        yield return w;
                    Editor().AutotestView3D.Camera.SetView(215f, 25f);
                    yield return SettleFrames;
                    Measure($"{w0}x{h0}, layout {letter}, 3D");
                    foreach (int w in Shoot($"layout-{letter}-{size}-3d"))
                        yield return w;
                    foreach (int w in Click("view-toggle"))
                        yield return w;
                    if (letter == "B")
                    {
                        // Fold the upper panels away: the layout band takes the height.
                        foreach (int w in Run(Click("show-list"), Click("show-stats"), Click("show-designs")))
                            yield return w;
                        yield return SettleFrames;
                        Measure($"{w0}x{h0}, layout B, panels folded");
                        foreach (int w in Run(Shoot($"layout-B-{size}-folded"), Click("show-list"), Click("show-stats"), Click("show-designs")))
                            yield return w;
                    }
                    if (letter == "C")
                    {
                        foreach (int w in Run(Click("left-toggle"), Click("right-toggle")))
                            yield return w;
                        yield return 20;
                        foreach (int w in Run(Shoot($"layout-C-{size}-drawers"), Click("left-toggle"), Click("right-toggle")))
                            yield return w;
                        yield return 20;
                    }
                }
                foreach (int w in Click("layout-A"))
                    yield return w;
            }
            _window.Size = new System.Drawing.Size(1280, 720);
            yield return 10;

            // ---- the table ----
            using (var md = new StreamWriter(Path.Combine(_folder, "designer-play.md")))
            {
                md.WriteLine("| Ship | Action | No-op | Errors/warnings before | After | New issues | Untouched moved | Note | ms |");
                md.WriteLine("|---|---|---|---|---|---|---|---|---|");
                string Cell(string s) => s.Replace("|", "/").Replace("\n", " ");
                foreach (var s in steps)
                    md.WriteLine(FormattableString.Invariant($"| {s.Ship} | {Cell(s.Action)} | {(s.NoOp ? "YES" : "")} | {Cell(s.ErrorsBefore)} | {Cell(s.ErrorsAfter)} | {Cell(s.NewIssues)} | {s.MovedUntouched} | {Cell(s.Note)} | {s.Ms:0} |"));
            }
            Log($"{steps.Count} steps; {steps.Count(s => s.NoOp)} did nothing; {steps.Sum(s => s.MovedUntouched)} untouched part moves");
            Log("Controls a player could not click: " + (Unreachable.Count == 0 ? "none" : string.Join(", ", Unreachable.GroupBy(u => u).Select(g => $"{g.Key} x{g.Count()}"))));
            DesignerUiHooks.Recording = false;
        }
    }
}
