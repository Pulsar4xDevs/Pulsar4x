using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    public partial class BrowserDesignersTests
    {
        private static string ArmourTestDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

        private FactionInfoDB ArmourInfo()
        {
            _game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var info);
            return info!;
        }

        private double EngineArmourMass(ShipDesign design)
        {
            var info = ArmourInfo();
            return ShipDesign.GetArmorMass(design.DamageProfileDB, info.Data.CargoGoods, ShipDesignLayout.DataFor(info));
        }

        private async Task<JsonElement> BrowserArmour(BrowserTab tab, JsonElement designs)
        {
            var data = await tab.Ask("designData", new { });
            var first = await RunBrowserArmour(data.GetProperty("Json").GetString()!, designs, null);
            var previews = new List<JsonElement>();
            foreach (var name in new[] { "fresh", "edited", "bare", "held", "copy" })
                previews.Add(await tab.Ask("previewShipDesign", first.GetProperty(name).GetProperty("preview")));
            return await RunBrowserArmour(data.GetProperty("Json").GetString()!, designs, previews);
        }

        private async Task<JsonElement> RunBrowserArmour(string designData, JsonElement designs, List<JsonElement>? previews)
        {
            string dir = ArmourTestDir();
            string module = Path.GetFullPath(Path.Combine(dir, "..", "..", "Pulsar4X.Server.Web", "wwwroot", "js", "modules", "ship-designer.js"));
            var psi = new ProcessStartInfo("node")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            psi.ArgumentList.Add(Path.Combine(dir, "BrowserShipArmour.mjs"));
            psi.ArgumentList.Add(module);
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { Json = designData, Designs = designs, Faction = _human, Thickness = 6, Previews = previews }));
            process.StandardInput.Close();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); Assert.Fail("The browser ship designer did not finish in Node."); }
            Assert.That(process.ExitCode, Is.EqualTo(0), await error);
            using var json = JsonDocument.Parse(await output);
            return json.RootElement.Clone();
        }

        [Test]
        public async Task Newton_Tug_shows_its_armour_in_millimetres_with_a_realistic_mass()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var info = ArmourInfo();
            var tug = info.ShipDesigns.Values.First(d => d.Name == "Newton Tug");
            var page = await BrowserArmour(tab, designs);

            Assert.That(tug.Armor.thickness, Is.EqualTo(1f));
            double engine = EngineArmourMass(tug);
            var held = page.GetProperty("held");
            double shown = held.GetProperty("armorMass").GetDouble();
            TestContext.WriteLine($"Newton Tug: {tug.Armor.thickness} mm, browser armour {shown:0.##} kg, engine armour {engine:0.##} kg, ship {tug.MassPerUnit} kg, browser total {held.GetProperty("total").GetDouble():0.##} kg");

            Assert.That(held.GetProperty("label").GetString(), Is.EqualTo("Armour thickness (mm)"));
            Assert.That(held.GetProperty("thickness").GetDouble(), Is.EqualTo(1));
            Assert.That(held.GetProperty("inputValue").GetDouble(), Is.EqualTo(1));
            Assert.That(held.GetProperty("armorId").GetString(), Is.EqualTo(tug.Armor.type.UniqueID));
            Assert.That(page.GetProperty("copy").GetProperty("thickness").GetDouble(), Is.EqualTo(1));

            double volume = held.GetProperty("volume").GetDouble();
            double radius = Math.Cbrt(volume / (Math.PI * 6));
            double area = 2 * Math.PI * radius * (6 * radius) + 2 * Math.PI * radius * radius;
            Assert.That(held.GetProperty("estimatedArmorMass").GetDouble(), Is.EqualTo(area * 0.001 * tug.Armor.type.Density).Within(0.01));
            Assert.That(shown, Is.EqualTo(engine).Within(0.001));
            Assert.That(page.GetProperty("copy").GetProperty("armorMass").GetDouble(), Is.EqualTo(engine).Within(0.001));
            Assert.That(shown, Is.GreaterThan(0).And.LessThan(tug.MassPerUnit * 0.5));

            foreach (var stock in info.ShipDesigns.Values.Where(d => d.UniqueID.StartsWith("early-ship-design-", StringComparison.Ordinal) && d.Armor.thickness > 0))
            {
                double armour = EngineArmourMass(stock);
                Assert.That(stock.Armor.thickness, Is.InRange(0.1f, 100f), stock.Name);
                Assert.That(armour, Is.GreaterThan(0).And.LessThan(stock.MassPerUnit), stock.Name);
            }

            var preview = await tab.Ask("previewShipDesign", held.GetProperty("preview"));
            Assert.That(preview.GetProperty("Problem").GetString(), Is.Empty, preview.ToString());
            Assert.That(preview.GetProperty("DryMassKg").GetDouble(), Is.EqualTo(tug.MassPerUnit).Within(Math.Max(1, tug.MassPerUnit * 0.05)));
        }

        [Test]
        public async Task A_new_ship_class_previews_and_saves_its_armour_thickness_in_millimetres()
        {
            var (tab, designs) = await Join(_human);
            using var _ = tab;
            var info = ArmourInfo();
            var page = await BrowserArmour(tab, designs);
            var fresh = page.GetProperty("fresh");
            var edited = page.GetProperty("edited");
            var bare = page.GetProperty("bare");

            Assert.That(fresh.GetProperty("thickness").GetDouble(), Is.EqualTo(3), "the desktop designer's default, in mm");
            Assert.That(fresh.GetProperty("label").GetString(), Is.EqualTo("Armour thickness (mm)"));
            Assert.That(fresh.GetProperty("min").GetInt32(), Is.EqualTo(0));
            Assert.That(fresh.GetProperty("step").GetInt32(), Is.EqualTo(1));
            Assert.That(fresh.GetProperty("max").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(edited.GetProperty("thickness").GetDouble(), Is.EqualTo(6));
            Assert.That(edited.GetProperty("armorMass").GetDouble(), Is.EqualTo(2 * fresh.GetProperty("armorMass").GetDouble()).Within(0.01));
            Assert.That(bare.GetProperty("armorMass").GetDouble(), Is.EqualTo(0));

            var barePreview = await tab.Ask("previewShipDesign", bare.GetProperty("preview"));
            Assert.That(barePreview.GetProperty("Problem").GetString(), Is.Empty, barePreview.ToString());

            foreach (var (state, thickness) in new[] { (fresh, 3f), (edited, 6f) })
            {
                Assert.That(state.GetProperty("preview").GetProperty("ArmorThickness").GetSingle(), Is.EqualTo(thickness));
                var preview = await tab.Ask("previewShipDesign", state.GetProperty("preview"));
                Assert.That(preview.GetProperty("Problem").GetString(), Is.Empty, preview.ToString());

                string name = $"Browser Armour {thickness} mm";
                var command = JsonNode.Parse(state.GetProperty("command").GetRawText())!;
                Assert.That(command["ArmorThickness"]!.GetValue<float>(), Is.EqualTo(thickness));
                command["Name"] = name;
                using var body = JsonDocument.Parse(command.ToJsonString());
                Accepted(await tab.Ask("command", body.RootElement));

                var saved = info.ShipDesigns.Values.Single(d => d.Name == name);
                Assert.That(saved.Armor.thickness, Is.EqualTo(thickness));
                double armour = EngineArmourMass(saved);
                var vertices = saved.DamageProfileDB.ArmorVertex;
                double surface = 0;
                for (int i = 1; i < vertices.Count; i++)
                {
                    var (x1, r1) = vertices[i - 1];
                    var (x2, r2) = vertices[i];
                    double slope = Math.Sqrt((double)(x2 - x1) * (x2 - x1) + (double)(r1 - r2) * (r1 - r2));
                    surface += Math.PI * (r1 + r2) * slope;
                }
                double density = ShipDesign.ArmorDensity(saved.Armor.type, info.Data.CargoGoods, ShipDesignLayout.DataFor(info));
                double expected = surface * thickness / 1000.0 * density;
                Assert.That(armour, Is.EqualTo(expected).Within(0.01));
                Assert.That(armour, Is.GreaterThan(0).And.LessThan(saved.MassPerUnit));

                double dry = preview.GetProperty("DryMassKg").GetDouble();
                double added = dry - barePreview.GetProperty("DryMassKg").GetDouble();
                Assert.That(dry, Is.EqualTo(saved.MassPerUnit).Within(1));
                Assert.That(added, Is.EqualTo(armour).Within(Math.Max(2, armour * 0.05)), "the preview's mass grows by the armour's mass");
                double shown = state.GetProperty("armorMass").GetDouble();
                Assert.That(preview.GetProperty("ArmorMassKg").GetDouble(), Is.EqualTo(armour).Within(0.001));
                Assert.That(shown, Is.EqualTo(armour).Within(0.001));
                Assert.That(shown, Is.GreaterThan(0).And.LessThan(saved.MassPerUnit));
                TestContext.WriteLine($"New class: {thickness} mm, browser armour {shown:0.##} kg, engine armour {armour:0.##} kg, ship {saved.MassPerUnit} kg");

                var data = await tab.Ask("designData", new { });
                using var json = JsonDocument.Parse(data.GetProperty("Json").GetString()!);
                var stored = json.RootElement.GetProperty("ShipDesigns").GetProperty(saved.UniqueID);
                if (stored.TryGetProperty("$ref", out var reference))
                {
                    string id = reference.GetString()!;
                    stored = FindReference(json.RootElement, id);
                }
                Assert.That(stored.GetProperty("Armor").GetProperty("Item2").GetSingle(), Is.EqualTo(thickness));
            }
        }
        private static JsonElement FindReference(JsonElement element, string id)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("$id", out var found) && found.GetString() == id) return element;
                foreach (var property in element.EnumerateObject())
                {
                    var result = FindReference(property.Value, id);
                    if (result.ValueKind != JsonValueKind.Undefined) return result;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray())
                {
                    var result = FindReference(item, id);
                    if (result.ValueKind != JsonValueKind.Undefined) return result;
                }
            return default;
        }
    }
}
