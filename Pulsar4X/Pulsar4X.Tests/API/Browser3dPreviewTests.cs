using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>The browser designers' 3D previews: the shapes the bridge sends for a ship class and a ground unit, who may ask for
    /// them, and the page's files that draw them.</summary>
    [TestFixture]
    public class Browser3dPreviewTests
    {
        private Game _game = null!;
        private EngineGameServer _server = null!;
        private int _human;
        private FactionInfoDB _info = null!;
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private HttpClient _http = null!;

        [OneTimeSetUp]
        public void SetUpHost()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242);
            _game = created.Game;
            _game.Settings.EnforceSingleThread = true;
            _human = created.Faction.Id;
            _game.LocalHumanFactionId = _human;
            Assert.That(created.Faction.TryGetDataBlob(out _info), Is.True);
            _server = new EngineGameServer(_game);
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0, false, false);
            _web.Start();
            _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
        }

        [OneTimeTearDown]
        public void TearDownHost()
        {
            _http.Dispose();
            _host.Dispose();
            _web.Dispose();
            _server.Dispose();
        }

        private static Ship3dSpec SpecOf(Pulsar4X.Ships.ShipDesign d, double? thickness = null, string? id = null)
            => new(id, d.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList(), d.Armor.type.UniqueID, thickness ?? d.Armor.thickness, d.Station);

        private Preview3d Ship(Ship3dSpec spec) => Web3dPreview.Of(_game, _human, new Preview3dRequest(Ship: spec));

        private Preview3d Ground(string species, params string[] parts)
            => Web3dPreview.Of(_game, _human, new Preview3dRequest(Ground: new GroundDesignSpec("Test", species, parts, 1)));

        /// <summary>How many of a component are drawn. Several of one are numbered: "Raptor #2".</summary>
        private static int Drawn(Preview3d shown, string name) => shown.Parts.Count(p => p.Name == name || p.Name.StartsWith(name + " #", StringComparison.Ordinal));

        private static bool Finite(IEnumerable<double> numbers) => numbers.All(double.IsFinite);

        /// <summary>Everything the page's mesh maker relies on.</summary>
        private static void Sound(Preview3d shown, string what)
        {
            Assert.That(shown.Problem, Is.Empty, what);
            Assert.That(shown.Parts, Is.Not.Empty, what);
            if (shown.Hull is { } hull)
            {
                Assert.That(hull.Points.Length % 3, Is.Zero, what);
                Assert.That(hull.Triangles, Has.Length.EqualTo(3 * hull.PlateOf.Length), what);
                Assert.That(hull.Triangles, Is.All.InRange(0, hull.Points.Length / 3 - 1), what);
                Assert.That(hull.PlateOf, Is.All.InRange(0, hull.Plates.Count - 1), what);
                Assert.That(Finite(hull.Points), Is.True, what);
            }
            foreach (var part in shown.Parts)
            {
                Assert.That(part.Name, Is.Not.Empty, what);
                Assert.That(Finite(part.Min.Concat(part.Max)), Is.True, $"{what}: {part.Slot}");
                Assert.That(part.Min.Zip(part.Max).All(p => p.First <= p.Second), Is.True, $"{what}: {part.Slot}");
                foreach (var s in part.Solids ?? Array.Empty<Solid3d>())
                    Assert.That((s.At.Length, s.Axis.Length, s.Size.Length, Finite(s.At.Concat(s.Axis).Concat(s.Size))), Is.EqualTo((3, 3, 3, true)), $"{what}: {part.Slot}");
            }
        }

        /// <summary>Six times the volume a closed skin holds: above 0 when its triangles are counter-clockwise from outside.</summary>
        private static double Volume(Hull3d hull)
        {
            double sum = 0;
            for (int t = 0; t < hull.Triangles.Length; t += 3)
            {
                double P(int corner, int axis) => hull.Points[3 * hull.Triangles[t + corner] + axis];
                sum += P(0, 0) * (P(1, 1) * P(2, 2) - P(1, 2) * P(2, 1)) + P(0, 1) * (P(1, 2) * P(2, 0) - P(1, 0) * P(2, 2)) + P(0, 2) * (P(1, 0) * P(2, 1) - P(1, 1) * P(2, 0));
            }
            return sum;
        }

        [Test]
        public void Every_ship_class_we_hold_is_drawn_with_all_its_components()
        {
            Assert.That(_info.ShipDesigns, Is.Not.Empty);
            foreach (var design in _info.ShipDesigns.Values)
            {
                var shown = Ship(SpecOf(design, id: design.UniqueID));
                Sound(shown, design.Name);
                foreach (var (part, count) in design.Components)
                    Assert.That(Drawn(shown, part.Name), Is.GreaterThanOrEqualTo(count), $"{design.Name}: {part.Name}");
            }
        }

        [Test]
        public void The_parts_of_a_ship_look_as_in_the_desktops_view_and_each_shape_is_sent_once()
        {
            var design = _info.ShipDesigns.Values.Where(d => d.Hull == null).MaxBy(d => d.Components.Sum(c => c.count))!;
            var shown = Ship(SpecOf(design, id: design.UniqueID));
            var desktop = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _game.StartingGameData)!);
            Assert.That(shown.Parts.Count(p => p.Figure != null), Is.EqualTo(desktop.Modules.Count(m => m.Solids is { Count: > 0 } s && ShipPartFigures.Of(s, false, new()) != null)).And.Positive);
            Assert.That(shown.Parts.Select(p => p.Figure?.Index).OfType<int>().Distinct().Count(), Is.EqualTo(shown.Figures.Count));
            foreach (var part in shown.Parts.Where(p => p.Figure != null))
            {
                var (at, figure) = (part.Figure!, shown.Figures[part.Figure!.Index]);
                Assert.That(figure.Triangles, Has.Length.EqualTo(3 * figure.Paints.Length).And.All.InRange(0, figure.Points.Length / 3 - 1), part.Name);
                Assert.That(figure.Paints, Is.All.InRange(0, Enum.GetValues<ShipPartPaint>().Length - 1), part.Name);
                for (int i = 0; i < figure.Points.Length; i += 3)
                    for (int axis = 0; axis < 3; axis++)
                        Assert.That(at.At[axis] + figure.Points[i] * at.Axis[axis] + figure.Points[i + 1] * at.Across[axis] + figure.Points[i + 2] * at.Up[axis],
                            Is.InRange(part.Min[axis] - 0.05, part.Max[axis] + 0.05), $"{part.Name} stands in its own box");
            }
            // The page has a colour for each of them, in the same order.
            Assert.That(PageScript("ship-3d.js"), Does.Contain("const PAINTS = [" + string.Join(", ", Enum.GetNames<ShipPartPaint>().Select(n => $"'{n}'")) + "]"));
            foreach (var d in _info.ShipDesigns.Values)
                TestContext.Out.WriteLine($"{d.Name}: {JsonSerializer.Serialize(Ship(SpecOf(d, id: d.UniqueID)), WireJson.Options).Length / 1000} kB");
        }

        private string PageScript(string name) => _http.GetStringAsync("/js/modules/" + name).Result;

        [Test]
        public void An_armoured_ship_has_the_desktop_views_hull_and_a_bare_one_has_none()
        {
            var design = _info.ShipDesigns.Values.First(d => d.Hull == null && !d.Station && !d.IsUnarmoured);
            var shown = Ship(SpecOf(design, id: design.UniqueID));
            var desktop = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _game.StartingGameData)!);
            Assert.That(shown.Hull!.PlateOf, Has.Length.EqualTo(desktop.Plates.Count));
            Assert.That(shown.Hull.Points.Where((_, i) => i % 3 == 0).Max(), Is.EqualTo(desktop.Plates.SelectMany(p => new[] { p.A, p.B, p.C }).Max(v => desktop.Vertices[v].X)).Within(1e-3));
            Assert.That(Volume(shown.Hull), Is.Positive, "its triangles face outwards");
            Assert.That(shown.Hull.Plates.Select(p => p.Place), Does.Contain("Bow").And.Contain("Stern"));
            Assert.That(shown.Hull.Plates[0].Layers[0], Does.StartWith($"{design.Armor.thickness:0.##} mm "), "a class's armour is in millimetres");
            Assert.That(shown.Parts.Select(p => p.Category), Does.Contain("Engine"));

            var bare = Ship(SpecOf(design, thickness: 0));
            Sound(bare, "unarmoured");
            Assert.That(bare.Hull, Is.Null);
        }

        [Test]
        public void A_preview_is_not_saved_and_follows_the_parts()
        {
            var design = _info.ShipDesigns.Values.First(d => d.Hull == null && !d.Station && !d.IsUnarmoured);
            var (designs, layout) = (_info.ShipDesigns.Keys.ToList(), design.Layout);
            var spec = SpecOf(design, id: design.UniqueID);
            var first = spec.Components![0];
            var more = Ship(spec with { Components = spec.Components.Select((c, i) => i == 0 ? c with { Count = c.Count + 1 } : c).ToList() });
            Sound(more, "one more");
            string name = _info.ComponentDesigns[first.ComponentDesignId].Name;
            Assert.That(Drawn(more, name), Is.EqualTo(Drawn(Ship(spec), name) + 1));
            Assert.That(_info.ShipDesigns.Keys, Is.EquivalentTo(designs));
            Assert.That(design.Layout, Is.SameAs(layout));
        }

        [Test]
        public void What_cannot_be_drawn_is_refused_in_words()
        {
            var spec = SpecOf(_info.ShipDesigns.Values.First());
            foreach (var bad in new[]
                     {
                         spec with { Components = Array.Empty<ShipComponentCount>() }, spec with { Components = null }, spec with { ArmorId = "no-such" }, spec with { ArmorId = null },
                         spec with { ArmorThickness = double.NaN }, spec with { ArmorThickness = -1 },
                         spec with { Components = new[] { new ShipComponentCount("no-such", 1) } },
                         spec with { Components = new[] { spec.Components![0] with { Count = int.MaxValue }, spec.Components[0] with { Count = int.MaxValue } } },
                     })
            {
                var shown = Ship(bad);
                Assert.That((shown.Problem != "", shown.Parts.Count), Is.EqualTo((true, 0)), bad.ToString());
            }
            Assert.That(Ground("").Problem, Is.Not.Empty);
            Assert.That(Ground("", "no-such").Problem, Is.Not.Empty);
            Assert.That(Web3dPreview.Of(_game, _human, null).Problem, Is.Not.Empty);
            Assert.That(Web3dPreview.Of(_game, 987654, new Preview3dRequest(Ship: spec)).Problem, Is.Not.Empty);
        }

        [Test]
        public void Every_stock_ground_unit_is_drawn()
        {
            var designs = _game.StartingGameData.GroundDesigns.Values.Where(d => d.OwnerFactionId == null && !d.Deleted).ToList();
            Assert.That(designs, Is.Not.Empty);
            foreach (var design in designs)
            {
                var shown = Ground(design.Species, design.Components.ToArray());
                Sound(shown, design.Name);
                Assert.That(shown.Hull, Is.Not.Null, design.Name);
                Assert.That(shown.Person, Is.EqualTo(design.Species != ""), design.Name);
                Assert.That(shown.Hull!.Plates.Any(p => p.Layers.Count > 0 && p.SteelMm > 0), Is.True, design.Name);
            }
        }

        [Test]
        public void A_ground_units_parts_say_what_figure_to_draw()
        {
            var data = _game.StartingGameData;
            var shown = data.GroundDesigns.Values.Where(d => d.OwnerFactionId == null && !d.Deleted && d.Species == "")
                .SelectMany(d => Ground("", d.Components.ToArray()).Parts).Select(p => p.Ground).OfType<Ground3dPart>().ToList();
            Assert.That(shown.Any(g => g.Kind == GroundComponentKind.RunningGear && g.Wheels > 1 && g.WheelM > 0 && g.RoomMin != null), Is.True, "tracks beside the hull");
            Assert.That(shown.Any(g => g.Kind == GroundComponentKind.Gun && g.Template != "" && g.Values.Count > 0), Is.True, "a gun by its template");
            Assert.That(shown.Any(g => g.Kind == GroundComponentKind.Crew), Is.True, "crew");
            Assert.That(shown.Any(g => g.Lift == GroundLiftKind.Wings), Is.True, "wings");
            Assert.That(shown.Any(g => g.Kind == GroundComponentKind.Ammunition && g.Rounds > 0 && g.FiredBy != ""), Is.True, "ammunition, and the weapon that fires it");
            // No stock unit has a rotor, but there is one to build with.
            Assert.That(shown.Where(g => g.HeadAhead != 0).Select(g => g.HeadAhead), Is.EqualTo(new[] { 1 }), "the head of the harvester, in front of it");

            string rotor = data.GroundComponents.Values.First(c => c.Lift == GroundLiftKind.Rotors && c.OwnerFactionId == null).UniqueID, post = data.GroundComponents.Values.First(c => c.Kind == GroundComponentKind.Crew).UniqueID;
            var craft = Ground("", rotor, post).Parts.Select(p => p.Ground).OfType<Ground3dPart>().ToList();
            Assert.That(craft.Any(g => g.Lift == GroundLiftKind.Rotors && g.BladeM > 0 && g.RoomMin != null), Is.True, "a rotor over the hull");
        }

        [Test]
        public async Task The_page_draws_what_moves_a_unit_where_the_server_has_it()
        {
            var parts = _game.StartingGameData.GroundComponents.Values.Where(c => c.OwnerFactionId == null && !c.Deleted && !c.Superseded).ToList();
            string First(Func<GroundComponentBlueprint, bool> fits) => parts.First(fits).UniqueID;
            string post = First(c => c.Kind == GroundComponentKind.Crew), deck = First(c => c.DeckKg > 0), boat = First(c => c.Mobility == GroundMobility.Boat && c.Blades > 0);
            string track = First(c => c.Kind == GroundComponentKind.RunningGear && c.Mobility == GroundMobility.Tracks);
            // Unit, the part whose figure is looked at, and the fewest triangles that it is made of: a plain box has 12.
            var units = new (string Name, string Part, int Triangles, string[] Parts)[]
            {
                ("walker", First(c => c.Legs > 0), 200, new[] { First(c => c.Legs > 0), First(c => c.Legs > 0), post }),
                ("screw", boat, 60, new[] { boat, post }),
                ("waterjet", First(c => c.Mobility == GroundMobility.Boat && c.Blades == 0), 100, new[] { First(c => c.Mobility == GroundMobility.Boat && c.Blades == 0), post }),
                ("landing craft", deck, 100, new[] { boat, deck, post }),
                ("hovercraft", First(c => c.Mobility == GroundMobility.Hover), 500, new[] { First(c => c.Mobility == GroundMobility.Hover), First(c => c.Propulsion == GroundPropulsionKind.ThrustFan), post }),
                ("thrust fan", First(c => c.Propulsion == GroundPropulsionKind.ThrustFan), 200, new[] { First(c => c.Mobility == GroundMobility.Hover), First(c => c.Propulsion == GroundPropulsionKind.ThrustFan), post }),
                ("swimmer", First(c => c.Propulsion == GroundPropulsionKind.SwimDrive), 20, new[] { track, track, First(c => c.Propulsion == GroundPropulsionKind.SwimDrive), post }),
                ("fan pods", First(c => c.Lift == GroundLiftKind.FanPods), 500, Enumerable.Repeat(First(c => c.Lift == GroundLiftKind.FanPods), 4).Append(post).ToArray()),
                ("flapping wings", First(c => c.Lift == GroundLiftKind.FlappingWings), 300, Enumerable.Repeat(First(c => c.Lift == GroundLiftKind.FlappingWings), 4).Append(post).ToArray()),
                ("rotor", First(c => c.Lift == GroundLiftKind.Rotors), 100, new[] { First(c => c.Lift == GroundLiftKind.Rotors), post }),
                ("fuel tank", First(c => c.Kind == GroundComponentKind.FuelTank), 40, new[] { track, track, First(c => c.Kind == GroundComponentKind.FuelTank), post }),
                ("power supply", First(c => c.Kind == GroundComponentKind.PowerSupply), 40, new[] { track, track, First(c => c.Kind == GroundComponentKind.PowerSupply), post }),
                ("harvester", First(c => c.HarvestKgPerDay > 0), 1000, new[] { track, track, First(c => c.HarvestKgPerDay > 0), post }),
                ("sight", First(GroundGunMounts.IsSight), 40, new[] { track, track, First(GroundGunMounts.IsSight), First(c => c.Kind == GroundComponentKind.Gun && c.Template != "" && !GroundDesigner.ForSoldiers(c)), post }),
            };
            var previews = units.Select(u => (u.Name, Shown: Ground("", u.Parts))).ToList();
            foreach (var (name, shown) in previews)
                Sound(shown with { Problem = "" }, name);   // some are no finished unit, which it says
            // And everything that comes with the game.
            var stock = _game.StartingGameData.GroundDesigns.Values.Where(d => d.OwnerFactionId == null && !d.Deleted)
                .Select(d => (d.Name, Shown: Web3dPreview.Of(_game, _human, new Preview3dRequest(Ground: new GroundDesignSpec("Test", d.Species, d.Components, 1) { CustomHull = null })))).ToList();

            var forces = _server.GetGroundForces(_server.Connect(new ConnectRequest { PlayerName = "t", FactionId = _human }).Session);
            var drawn = await PageFigures(forces, previews.Concat(stock));
            foreach (var unit in drawn.EnumerateArray())
            {
                string name = unit.GetProperty("name").GetString()!;
                Assert.That(unit.GetProperty("finite").GetBoolean(), Is.True, name);
                foreach (var part in unit.GetProperty("parts").EnumerateArray())
                    Assert.That(part.GetProperty("triangles").GetInt32(), Is.GreaterThan(0), $"{name}: {part}");
            }
            for (int i = 0; i < units.Length; i++)
            {
                var (name, component, triangles, _) = units[i];
                var shown = previews[i].Shown.Parts.Select((p, n) => (Part: p, Drawn: drawn[i].GetProperty("parts")[n])).Where(p => p.Part.Ground?.Component == component).ToList();
                Assert.That(shown, Is.Not.Empty, name);
                Assert.That(shown.Sum(p => p.Drawn.GetProperty("triangles").GetInt32()), Is.GreaterThan(triangles), name);
                foreach (var (part, figure) in shown)
                {
                    double Low(int axis) => Math.Min(part.Min[axis], part.Ground!.RoomMin?[axis] ?? double.MaxValue);
                    double High(int axis) => Math.Max(part.Max[axis], part.Ground!.RoomMax?[axis] ?? double.MinValue);
                    // Half a metre for an axle stub or a rudder, and more for a long blade that is drawn raised.
                    double slack = 0.5 + 0.25 * Enumerable.Range(0, 3).Max(axis => High(axis) - Low(axis));
                    for (int axis = 0; axis < 3; axis++)
                    {
                        double low = Low(axis), high = High(axis);
                        Assert.That(figure.GetProperty("low")[axis].GetDouble(), Is.GreaterThan(low - slack), $"{name}: {part.Slot} axis {axis}");
                        Assert.That(figure.GetProperty("high")[axis].GetDouble(), Is.LessThan(high + slack), $"{name}: {part.Slot} axis {axis}");
                    }
                }
            }
        }

        private static async Task<JsonElement> PageFigures(GroundForcesView forces, IEnumerable<(string Name, Preview3d Shown)> units, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
        {
            string dir = System.IO.Path.GetDirectoryName(here)!;
            var psi = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(System.IO.Path.Combine(dir, "BrowserGroundFigures.mjs"));
            psi.ArgumentList.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, "..", "..", "Pulsar4X.Server.Web", "wwwroot", "js", "modules")));
            using var process = System.Diagnostics.Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { Forces = forces, Units = units.Select(u => new { u.Name, Preview = u.Shown }) }, WireJson.Options));
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); Assert.Fail("The page's figures were not finished in Node."); }
            Assert.That(process.ExitCode, Is.Zero, await error);
            using var json = JsonDocument.Parse(await output);
            return json.RootElement.Clone();
        }

        [Test]
        public void Another_factions_ground_kit_is_not_shown()
        {
            var parts = _game.StartingGameData.GroundComponents;
            var stock = parts.Values.First(p => p.Kind == GroundComponentKind.Crew);
            var theirs = JsonSerializer.Deserialize<GroundComponentBlueprint>(JsonSerializer.Serialize(stock))!;
            (theirs.UniqueID, theirs.OwnerFactionId) = ("their-secret", _human + 1);
            parts["their-secret"] = theirs;
            try
            {
                var shown = Ground("", "their-secret");
                Assert.That((shown.Problem, shown.Parts.Count), Is.EqualTo((Ground("", "no-such").Problem, 0)));
            }
            finally { parts.Remove("their-secret"); }
        }

        [Test]
        public async Task The_browser_asks_over_its_game_connection()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            Assert.That((await tab.Connect(_human, _tokens.GetOrCreate(_human))).GetProperty("Success").GetBoolean(), Is.True);
            var design = _info.ShipDesigns.Values.First(d => d.Hull == null && !d.Station && !d.IsUnarmoured);
            var ship = await tab.Ask("preview3d", new { Ship = SpecOf(design) });
            Assert.That(ship.GetProperty("Problem").GetString(), Is.Empty);
            Assert.That(ship.GetProperty("Hull").GetProperty("Triangles").GetArrayLength(), Is.GreaterThan(0));
            // The names the page reads them by.
            var solid = ship.GetProperty("Parts").EnumerateArray().First(p => p.TryGetProperty("Solids", out _)).GetProperty("Solids")[0];
            Assert.That(solid.GetProperty("Form").GetString(), Is.AnyOf("Cuboid", "Cylinder", "Sphere", "Bell", "Torus"));

            var tank = _game.StartingGameData.GroundDesigns.Values.First(d => d.Species == "" && d.OwnerFactionId == null);
            var unit = await tab.Ask("preview3d", new { Ground = new GroundDesignSpec("Test", "", tank.Components, 1) });
            Assert.That(unit.GetProperty("Problem").GetString(), Is.Empty);
            Assert.That(unit.GetProperty("Parts").EnumerateArray().Any(p => p.TryGetProperty("Ground", out var g) && g.GetProperty("Kind").ValueKind == JsonValueKind.String), Is.True);

            Assert.That((await tab.Ask("preview3d", "nonsense")).GetProperty("Problem").GetString(), Is.Not.Empty);
            Assert.That((await tab.Ask("groundForces", new { })).TryGetProperty("Components", out _), Is.True, "every other request still goes to the game server");
        }

        [Test]
        public async Task There_is_no_preview_without_a_faction()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            await tab.Send("preview3d", new { Ship = SpecOf(_info.ShipDesigns.Values.First()) }, 7);
            Assert.That(await tab.OnlyAnswersLobby(), Is.True);
            Assert.That((await tab.Connect(_human, "not-the-token")).GetProperty("Success").GetBoolean(), Is.False);
            await tab.Send("preview3d", new { Ship = SpecOf(_info.ShipDesigns.Values.First()) }, 8);
            Assert.That(await tab.OnlyAnswersLobby(), Is.True);
        }

        [TestCase("/css/viewer-3d.css", "text/css")]
        [TestCase("/js/modules/webgl-engine.js", "text/javascript")]
        [TestCase("/js/modules/ship-3d.js", "text/javascript")]
        [TestCase("/js/modules/ground-3d.js", "text/javascript")]
        public async Task Serves_the_3d_files_and_they_keep_to_the_content_policy(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            string text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Match(@"innerHTML|outerHTML|insertAdjacentHTML|\beval\(|new Function|https?://"), "no HTML from strings, and nothing from elsewhere");
            Assert.That(text, Does.Not.Match(@"(?<![\w-])style:|setAttribute\('style'|h\('style'"), "no inline style");
            foreach (Match import in Regex.Matches(text, @"from '([^']+)'"))
                Assert.That((await _http.GetAsync(new Uri(new Uri(_http.BaseAddress!, path), import.Groups[1].Value))).StatusCode, Is.EqualTo(HttpStatusCode.OK), import.Value);
        }

        [Test]
        public async Task The_designers_mount_the_3d_views()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("href=\"/css/viewer-3d.css\""));
            Assert.That(await _http.GetStringAsync("/js/modules/ship-designer.js"), Does.Contain("ship-3d.js").And.Contain("dz-silhouette"), "the 2D side view stays as the fallback");
            Assert.That(await _http.GetStringAsync("/js/modules/ordnance-ground-designer.js"), Does.Contain("ground-3d.js"));
        }
    }
}
