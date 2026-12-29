using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>The browser's Design window over real HTTP and WebSockets: the designs it is sent, the component preview it asks for,
    /// and the design commands and ground previews it sends.</summary>
    [TestFixture]
    public partial class BrowserDesignersTests
    {
        // One Early Tech game for the fixture: a faction with templates, component designs and ship classes, as a player has.
        // Each test saves designs under names of its own.
        private Game _game = null!;
        private EngineGameServer _server = null!;
        private int _human;
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private HttpClient _http = null!;
        private List<string> _ordnance = null!;

        [OneTimeSetUp]
        public void SetUpHost()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242);
            _game = created.Game;
            _game.Settings.EnforceSingleThread = true;
            _human = created.Faction.Id;
            _game.LocalHumanFactionId = _human;
            // No research unlocks the missile templates in Early Tech; the scenarios that use them unlock them as this does.
            created.Faction.TryGetDataBlob<FactionInfoDB>(out var info);
            _ordnance = info.Data.LockedComponentTemplates.Values.Where(t => t.MountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.Missile))
                .Select(t => t.UniqueID).ToList();
            foreach (var id in _ordnance)
                info.Data.Unlock(id);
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

        /// <summary>Joins and returns the tab with the faction's designs as the join sent them.</summary>
        private async Task<(BrowserTab Tab, JsonElement Designs)> Join(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            var designs = await tab.Event("ComponentDesignsChanged");
            return (tab, designs.GetProperty("ComponentDesigns"));
        }

        /// <summary>Sends a command as the page does: one JSON object tagged with its "$type".</summary>
        private static Task<JsonElement> Command(BrowserTab tab, GameCommand command)
        {
            var body = JsonDocument.Parse(WireJson.Serialize<GameCommand>(command)).RootElement;
            Assert.That(body.GetProperty("$type").GetString(), Is.EqualTo(command.GetType().Name));
            return tab.Ask("command", body);
        }

        /// <summary>The faction's designs once they fit: the server pushes them before it answers the command, so they may be in already.</summary>
        private static async Task<JsonElement> Designs(BrowserTab tab, Func<JsonElement, bool> fits)
        {
            foreach (var raw in tab.Raw.ToList())
            {
                var frame = JsonDocument.Parse(raw).RootElement;
                if (frame.GetProperty("Op").GetString() == "event" && frame.GetProperty("Body").GetProperty("Type").GetString() == "ComponentDesignsChanged"
                    && fits(frame.GetProperty("Body").GetProperty("ComponentDesigns")))
                    return frame.GetProperty("Body").GetProperty("ComponentDesigns");
            }
            return (await tab.Event("ComponentDesignsChanged", e => fits(e.GetProperty("ComponentDesigns")))).GetProperty("ComponentDesigns");
        }

        private static void Accepted(JsonElement result)
            => Assert.That(result.GetProperty("Accepted").GetBoolean(), Is.True, result.ToString());

        /// <summary>A template with a slider whose ends differ, and that slider.</summary>
        private static async Task<(string Template, JsonElement Preview, JsonElement Slider)> Slider(BrowserTab tab, JsonElement designs)
        {
            var seen = new List<string>();
            foreach (var template in designs.GetProperty("Templates").EnumerateArray())
            {
                string id = template.GetProperty("Id").GetString()!;
                var preview = await tab.Ask("previewComponentDesign", new { TemplateId = id, Inputs = Array.Empty<object>() });
                string problem = preview.GetProperty("Problem").GetString()!;
                seen.Add($"{id}: {problem} [{string.Join(", ", preview.GetProperty("Properties").EnumerateArray().Select(p => p.GetProperty("Hint").GetString()))}]");
                if (problem != "") continue;
                foreach (var p in preview.GetProperty("Properties").EnumerateArray())
                    if (p.GetProperty("Hint").GetString() is "GuiSelectionMaxMin" or "GuiSelectionMaxMinInt" && p.GetProperty("Enabled").GetBoolean() && p.TryGetProperty("Value", out _)
                        && p.GetProperty("Max").GetDouble() > p.GetProperty("Min").GetDouble())
                        return (id, preview, p);
            }
            Assert.Fail("no template with a slider:\n" + string.Join("\n", seen.Take(8)));
            return default;
        }

        [Test]
        public async Task The_join_sends_the_designs_and_templates()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            Assert.That(designs.GetProperty("Templates").GetArrayLength(), Is.GreaterThan(0));
            Assert.That(designs.GetProperty("Designs").GetArrayLength(), Is.GreaterThan(0));
            Assert.That(designs.TryGetProperty("ShipDesigns", out var ships) && ships.ValueKind == JsonValueKind.Array, Is.True);
        }

        [Test]
        public async Task A_component_preview_follows_the_inputs_and_clamps_them()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var (template, preview, slider) = await Slider(tab, designs);
            Assert.That(preview.GetProperty("MassPerUnit").GetInt64(), Is.GreaterThan(0));
            Assert.That(preview.GetProperty("Inputs").GetArrayLength(), Is.GreaterThan(0));

            string name = slider.GetProperty("Name").GetString()!;
            double max = slider.GetProperty("Max").GetDouble();
            var after = await tab.Ask("previewComponentDesign", new { TemplateId = template, Inputs = new[] { new DesignerInput(name, max * 10 + 1) } });
            var set = after.GetProperty("Properties").EnumerateArray().Single(p => p.GetProperty("Name").GetString() == name);
            Assert.That(set.GetProperty("Value").GetDouble(), Is.EqualTo(max).Within(1e-6), "clamped to the slider's end");
            Assert.That(after.GetProperty("Inputs").EnumerateArray().Single(i => i.GetProperty("PropertyName").GetString() == name)
                .GetProperty("NumericValue").GetDouble(), Is.EqualTo(max).Within(1e-6));
        }

        [Test]
        public async Task An_unknown_template_is_refused_in_words()
        {
            var (tab, _) = await Join(_human);
            using var __ = tab;
            var preview = await tab.Ask("previewComponentDesign", new { TemplateId = "no-such-template", Inputs = Array.Empty<object>() });
            Assert.That(preview.GetProperty("Problem").GetString(), Is.Not.Empty);
        }

        [Test]
        public async Task A_preview_before_joining_gets_no_answer()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            await tab.Send("previewComponentDesign", new { TemplateId = "x", Inputs = Array.Empty<object>() }, 7);
            Assert.That(await tab.OnlyAnswersLobby(), Is.True);
        }

        [Test]
        public async Task A_previewed_component_saves_and_the_new_list_comes()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var (template, preview, _) = await Slider(tab, designs);
            var inputs = preview.GetProperty("Inputs").Deserialize<List<DesignerInput>>(WireJson.Options)!;
            Accepted(await Command(tab, new CreateComponentDesignCommand(_human, template, "Browser Test Part", inputs)));
            var changed = await Designs(tab, c => c.GetProperty("Designs").EnumerateArray().Any(d => d.GetProperty("Name").GetString() == "Browser Test Part"));
            var saved = changed.GetProperty("Designs").EnumerateArray().Single(d => d.GetProperty("Name").GetString() == "Browser Test Part");

            Accepted(await Command(tab, new SetComponentDesignObsoleteCommand(_human, saved.GetProperty("Id").GetString()!)));
            await Designs(tab, c => c.GetProperty("Designs").EnumerateArray()
                .Any(d => d.GetProperty("Name").GetString() == "Browser Test Part" && d.GetProperty("IsObsolete").GetBoolean()));
        }

        [Test]
        public async Task A_ship_class_saves_with_an_armour_from_the_design_data_then_goes_obsolete()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            // As ship-designer.js reads it: Data.Armor, keys that do not start with '$'.
            var data = await tab.Ask("designData", new { });
            using var json = JsonDocument.Parse(data.GetProperty("Json").GetString()!);
            var armor = json.RootElement.GetProperty("Data").GetProperty("Armor").EnumerateObject().First(p => !p.Name.StartsWith('$'));
            string armorId = armor.Value.TryGetProperty("UniqueID", out var uid) ? uid.GetString()! : armor.Name;

            var ship = designs.GetProperty("ShipDesigns").EnumerateArray().First(s => s.GetProperty("Parts").GetArrayLength() > 0);
            var parts = ship.GetProperty("Parts").EnumerateArray()
                .Select(p => new ShipComponentCount(p.GetProperty("DesignId").GetString()!, p.GetProperty("Count").GetInt32())).ToList();
            Accepted(await Command(tab, new SaveShipDesignCommand(_human, null, "Browser Class", parts, armorId, 3f, false)));
            var changed = await Designs(tab, c => c.GetProperty("ShipDesigns").EnumerateArray().Any(d => d.GetProperty("Name").GetString() == "Browser Class"));
            var made = changed.GetProperty("ShipDesigns").EnumerateArray().Single(d => d.GetProperty("Name").GetString() == "Browser Class");
            Assert.That(made.GetProperty("Parts").EnumerateArray().Select(p => p.GetProperty("DesignId").GetString()), Is.EquivalentTo(parts.Select(p => p.ComponentDesignId).Distinct()));
            string id = made.GetProperty("Id").GetString()!;

            Accepted(await Command(tab, new SetShipDesignObsoleteCommand(_human, id)));
            await Designs(tab, c => c.GetProperty("ShipDesigns").EnumerateArray()
                .Any(d => d.GetProperty("Id").GetString() == id && d.GetProperty("IsObsolete").GetBoolean()));
        }

        [Test]
        public async Task The_ground_designers_queries_answer_over_the_socket()
        {
            var (tab, _) = await Join(_human);
            using var __ = tab;
            var forces = await tab.Ask("groundForces", new { });
            Assert.That(forces.TryGetProperty("Components", out var parts) && parts.ValueKind == JsonValueKind.Array, Is.True);
            Assert.That(forces.TryGetProperty("Species", out var species) && species.ValueKind == JsonValueKind.Array, Is.True);

            string speciesId = species.GetArrayLength() > 0 ? species[0].GetProperty("Item1").GetString()! : "";
            var unit = await tab.Ask("previewGroundDesign", new { Design = new GroundDesignSpec("Test", speciesId, Array.Empty<string>(), 1) });
            Assert.That(unit.TryGetProperty("Problem", out _), Is.True, unit.ToString());

            var templates = forces.GetProperty("KitTemplates");
            if (templates.GetArrayLength() == 0) return;
            var template = templates[0];
            var values = template.GetProperty("Properties").EnumerateArray().ToDictionary(p => p.GetProperty("Id").GetString()!, p => p.GetProperty("Default").GetDouble());
            var kit = await tab.Ask("previewGroundKit", new { Kit = new GroundKitSpec("Test kit", template.GetProperty("Id").GetString()!, values) });
            Assert.That(kit.GetProperty("Problem").GetString(), Is.Empty, kit.ToString());
            Assert.That(kit.GetProperty("MassKg").GetDouble(), Is.GreaterThan(0));
        }

        /// <summary>The ordnance designer's filter (isOrdnance in ordnance-ground-designer.js): the template mounts in a missile.</summary>
        private static bool IsOrdnance(JsonElement template)
            => template.GetProperty("MountFlags").GetString()!.Split(',').Any(f => f.Trim() == "Missile");

        [Test]
        public async Task The_ordnance_templates_reach_the_ordnance_designer_preview_and_save()
        {
            Assert.That(_ordnance, Does.Contain("missile-warhead-he"));
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var ordnance = designs.GetProperty("Templates").EnumerateArray().Where(IsOrdnance).Select(t => t.GetProperty("Id").GetString()!).ToList();
            Assert.That(ordnance, Is.EquivalentTo(_ordnance), "the missile templates, and only they, pass the ordnance filter");

            var preview = await tab.Ask("previewComponentDesign", new { TemplateId = "missile-warhead-he", Inputs = Array.Empty<object>() });
            Assert.That(preview.GetProperty("Problem").GetString(), Is.Empty, preview.ToString());
            Assert.That(preview.GetProperty("MassPerUnit").GetInt64(), Is.GreaterThan(0));
            var inputs = preview.GetProperty("Inputs").Deserialize<List<DesignerInput>>(WireJson.Options)!;
            Accepted(await Command(tab, new CreateComponentDesignCommand(_human, "missile-warhead-he", "Browser Test Warhead", inputs)));
            await Designs(tab, c => c.GetProperty("Designs").EnumerateArray().Any(d => d.GetProperty("Name").GetString() == "Browser Test Warhead"));
        }

        [Test]
        public async Task A_ship_preview_gives_fuel_delta_v_burn_time_and_acceleration()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var data = await tab.Ask("designData", new { });
            using var json = JsonDocument.Parse(data.GetProperty("Json").GetString()!);
            var armor = json.RootElement.GetProperty("Data").GetProperty("Armor").EnumerateObject().First(p => !p.Name.StartsWith('$'));
            string armorId = armor.Value.TryGetProperty("UniqueID", out var uid) ? uid.GetString()! : armor.Name;

            // A stock class with an engine and a tank of its fuel.
            var seen = new List<string>();
            foreach (var ship in designs.GetProperty("ShipDesigns").EnumerateArray().Where(s => !s.GetProperty("IsStation").GetBoolean()))
            {
                var parts = ship.GetProperty("Parts").EnumerateArray()
                    .Select(p => new ShipComponentCount(p.GetProperty("DesignId").GetString()!, p.GetProperty("Count").GetInt32())).ToList();
                var preview = await tab.Ask("previewShipDesign", new ShipDesignPreviewBody(parts, armorId, 3f, false));
                Assert.That(preview.GetProperty("Problem").GetString(), Is.Empty, preview.ToString());
                seen.Add($"{ship.GetProperty("Name").GetString()}: {preview}");
                if (preview.GetProperty("ThrustN").GetDouble() <= 0 || preview.GetProperty("FuelVolumeM3").GetDouble() <= 0) continue;

                double dry = preview.GetProperty("DryMassKg").GetDouble(), wet = preview.GetProperty("WetMassKg").GetDouble();
                double ve = preview.GetProperty("ExhaustVelocityMps").GetDouble(), thrust = preview.GetProperty("ThrustN").GetDouble();
                double burn = (wet - dry) * ve / thrust;
                Assert.That(dry, Is.GreaterThan(0));
                Assert.That(wet - dry, Is.EqualTo(preview.GetProperty("FuelMassKg").GetDouble()).Within(1e-6).And.GreaterThan(0));
                Assert.That(preview.GetProperty("FuelName").GetString(), Is.Not.Empty);
                Assert.That(preview.GetProperty("DeltaVMps").GetDouble(), Is.EqualTo(ve * Math.Log(wet / dry)).Within(1e-6).And.GreaterThan(0));
                Assert.That(preview.GetProperty("BurnTimeS").GetDouble(), Is.EqualTo(burn).Within(1e-6 * burn).And.GreaterThan(0));
                Assert.That(preview.GetProperty("WetAccelerationMps2").GetDouble(), Is.EqualTo(thrust / wet).Within(1e-9));
                Assert.That(preview.GetProperty("MaxAccelerationMps2").GetDouble(), Is.EqualTo(thrust / dry).Within(1e-9));
                return;
            }
            Assert.Fail("no stock class with an engine and fuel:\n" + string.Join("\n", seen));
        }

        [Test]
        public async Task A_ship_preview_without_an_armour_is_refused_in_words()
        {
            var (tab, _) = await Join(_human);
            using var __ = tab;
            var preview = await tab.Ask("previewShipDesign", new ShipDesignPreviewBody(Array.Empty<ShipComponentCount>(), "no-such-armour", 0.1f, false));
            Assert.That(preview.GetProperty("Problem").GetString(), Is.Not.Empty);
            Assert.That(preview.GetProperty("DeltaVMps").GetDouble(), Is.EqualTo(0));
        }

        [Test]
        public async Task A_ground_unit_is_saved_with_its_settings_changed_put_aside_and_deleted()
        {
            var (tab, _) = await Join(_human);
            using var __ = tab;
            async Task<JsonElement> Order(string type, object body)
            {
                var command = JsonSerializer.SerializeToElement(body, WireJson.Options).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                command["$type"] = type;
                command["TargetEntityId"] = _human;
                return await tab.Ask("command", command);
            }
            async Task<JsonElement> Mine() => (await tab.Ask("groundForces", new { })).GetProperty("Designs").EnumerateArray().FirstOrDefault(d => d.GetProperty("Yours").GetBoolean() && d.GetProperty("Name").GetString() == "Page truck");

            // As the page makes one from a stock truck: with the hull that it has, a setting of its engine, and no list of picked ammunition.
            var forces = await tab.Ask("groundForces", new { });
            var components = forces.GetProperty("Components").EnumerateArray().ToDictionary(c => c.GetProperty("Id").GetString()!);
            var truck = forces.GetProperty("Designs").EnumerateArray().First(d => !d.GetProperty("OutOfSight").GetBoolean() && d.GetProperty("Species").GetString() == "" && d.GetProperty("Components").EnumerateArray().Any(c => components[c.GetString()!].GetProperty("Kind").GetString() == "Engine"));
            var engine = truck.GetProperty("Components").EnumerateArray().Select(c => components[c.GetString()!]).First(c => c.GetProperty("Kind").GetString() == "Engine");
            var power = forces.GetProperty("Fittings").EnumerateArray().First(f => f.GetProperty("Id").GetString() == engine.GetProperty("Fitting").GetString()).GetProperty("Properties").EnumerateArray().First(p => p.GetProperty("Id").GetString() == "PowerKw");
            double wanted = power.GetProperty("Min").GetDouble() + 20 * power.GetProperty("Step").GetDouble();
            object Design(double kw) => new
            {
                Design = new
                {
                    Name = "Page truck", Species = "", Components = truck.GetProperty("Components"), Members = 2, AmmoPickedFor = Array.Empty<string>(), CustomHull = truck.GetProperty("CustomHull"),
                    Fittings = new Dictionary<string, object> { [engine.GetProperty("Id").GetString()!] = new Dictionary<string, double> { ["PowerKw"] = kw } },
                },
            };

            var saved = await Order("SaveGroundDesignCommand", Design(wanted));
            Assert.That(saved.GetProperty("Accepted").GetBoolean(), Is.True, saved.ToString());
            var mine = await Mine();
            Assert.That(mine.GetProperty("Fittings").GetProperty(engine.GetProperty("Id").GetString()!).GetProperty("PowerKw").GetDouble(), Is.EqualTo(wanted));
            string id = mine.GetProperty("Id").GetString()!;

            // The same name again changes it, and no second one comes.
            Assert.That((await Order("SaveGroundDesignCommand", Design(wanted + power.GetProperty("Step").GetDouble()))).GetProperty("Accepted").GetBoolean(), Is.True);
            forces = await tab.Ask("groundForces", new { });
            Assert.That(forces.GetProperty("Designs").EnumerateArray().Count(d => d.GetProperty("Name").GetString() == "Page truck" && !d.GetProperty("Deleted").GetBoolean()), Is.EqualTo(1));
            id = (await Mine()).GetProperty("Id").GetString()!;

            Assert.That((await Order("SetGroundDesignObsoleteCommand", new { DesignId = id, Obsolete = true })).GetProperty("Accepted").GetBoolean(), Is.True);
            Assert.That((await Mine()).GetProperty("Obsolete").GetBoolean(), Is.True);
            Assert.That((await Order("DeleteGroundDesignCommand", new { DesignId = id })).GetProperty("Accepted").GetBoolean(), Is.True);
            forces = await tab.Ask("groundForces", new { });
            Assert.That(forces.GetProperty("Designs").EnumerateArray().Any(d => d.GetProperty("Name").GetString() == "Page truck" && !d.GetProperty("Deleted").GetBoolean()), Is.False);

            // A stock design is nobody's to put aside, and its name is taken.
            var refused = await Order("SetGroundDesignObsoleteCommand", new { DesignId = truck.GetProperty("Id").GetString(), Obsolete = true });
            Assert.That(refused.GetProperty("Accepted").GetBoolean(), Is.False);
            Assert.That(refused.GetProperty("RejectionReason").GetString(), Is.Not.Empty);
        }

        [TestCase("/css/designers.css", "text/css")]
        [TestCase("/js/modules/designers.js", "text/javascript")]
        [TestCase("/js/modules/component-designer.js", "text/javascript")]
        [TestCase("/js/modules/ship-designer.js", "text/javascript")]
        [TestCase("/js/modules/ordnance-ground-designer.js", "text/javascript")]
        public async Task Serves_the_designer_files(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
        }

        [Test]
        public async Task The_page_links_the_designers()
        {
            var page = await _http.GetStringAsync("/");
            Assert.That(page, Does.Contain("href=\"/css/designers.css\"").And.Contain("id=\"designers\"").And.Contain("id=\"designers-open\""));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/designers.js"));
        }
    }
}
