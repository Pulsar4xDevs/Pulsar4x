using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood slice H (docs/plans/thrumbrood-combat-plan.md): every organ is laid out with an organic shape that keeps its template's
/// placement, and every setting the plan lists (the Tweaker list) exists in <see cref="ThrumbroodSettings"/> with the listed default.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceHTests
{
    [Test]
    public void EveryOrgan_HasAnOrganicShape_ThatValidates()
    {
        var settings = new ThrumbroodSettings();
        var organs = settings.EvolutionOrgans.Concat(new[] { ThrumbroodGrowth.SolarWings, ThrumbroodGrowth.JumpOrgan, ThrumbroodGrowth.ReactorOrgan })
            .Where(id => id != ThrumbroodBody.Carapace) // armour, not a part (slice B)
            .Distinct().ToList();
        Assert.That(ThrumbroodShapes.ByOrgan.Keys, Is.SupersetOf(organs));
        foreach (var (id, shape) in ThrumbroodShapes.ByOrgan)
        {
            Assert.That(ComponentShapes.Validate(shape), Is.Empty, id);
            Assert.That(shape.Zones.Any(z => (z.Form ?? shape.Form) is ZoneForm.Sphere or ZoneForm.Bell || z.Domed || z.Dish || z.Op == ZoneOp.Disc), Is.True,
                id + ": something round");
        }
    }

    [Test]
    public void AGrownCreaturesOrgans_AreLaidOutWithTheirOrganicShapes()
    {
        var s = Build();
        s.BroodDB.CanGrowJumpDrive = true;
        s.BroodDB.CanGrowReactor = true;
        var creature = s.Creature(s.Settings.StageCount);
        if (!s.Brood.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = ShipDesignLayout.DataFor(factionInfoDB);

        foreach (var organ in Db(creature).Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
        {
            var design = Part(creature, organ.Id)!.Design;
            var shape = ShipDesignLayout.ShapeOf(design, data);
            Assert.That(shape.Zones.Select(z => z.Id), Is.EqualTo(ThrumbroodShapes.ByOrgan[organ.Id].Zones.Select(z => z.Id)), organ.Id);

            // slice B's layout is kept: the organ sits where its template's part would (a mandible has no template)
            if (data!.ComponentTemplates.TryGetValue(design.TemplateID, out var template) && template.Shape != null)
            {
                Assert.That(shape.Placement.Exposure, Is.EqualTo(template.Shape.Placement.Exposure), organ.Id);
                Assert.That(shape.Placement.Faces, Is.EqualTo(template.Shape.Placement.Faces), organ.Id);
                Assert.That(shape.Placement.SideDoors, Is.EqualTo(template.Shape.Placement.SideDoors), organ.Id);
                Assert.That(shape.Envelope.Aspect, Is.EqualTo(template.Shape.Envelope.Aspect), organ.Id);
            }
        }
        Assert.That(Db(creature).Organs.Select(o => o.Id), Does.Contain(ThrumbroodGrowth.JumpOrgan).And.Contain(ThrumbroodGrowth.ReactorOrgan));
    }

    [Test]
    public void AMachinesPart_KeepsItsTemplatesShape()
    {
        var s = Build();
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.ComponentDesigns.Values.First(d => d.TemplateID == "general-cargo-hold");
        var shape = ShipDesignLayout.ShapeOf(design, ShipDesignLayout.DataFor(info));
        Assert.That(shape.Zones.Select(z => z.Id), Does.Contain("cargo-handling"));
        Assert.That(ThrumbroodShapes.Of(design), Is.Null);
    }

    /// <summary>The "Every setting" table of the plan: each row's setting exists with that default, and every setting has a row.</summary>
    [Test]
    public void EverySettingInThePlan_ExistsWithItsDefault()
    {
        var doc = PlanDoc();
        var rows = Regex.Matches(doc, @"^\| `(\w+)`( \(static\))? \| `([^`]*)`", RegexOptions.Multiline)
            .Select(m => (Name: m.Groups[1].Value, Static: m.Groups[2].Success, Default: m.Groups[3].Value))
            .ToList();
        Assert.That(rows, Is.Not.Empty, "the plan's settings table");

        var fresh = new ThrumbroodSettings();
        const BindingFlags any = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var fields = typeof(ThrumbroodSettings).GetFields(any).Where(f => !f.IsLiteral).ToList();
        Assert.That(rows.Select(r => r.Name), Is.EquivalentTo(fields.Select(f => f.Name)), "one row per setting");

        foreach (var row in rows)
        {
            var field = fields.Single(f => f.Name == row.Name);
            Assert.That(field.IsStatic, Is.EqualTo(row.Static), row.Name);
            var value = field.GetValue(field.IsStatic ? null : fresh);
            string text = row.Default;
            if (text.StartsWith("("))
                continue; // a table or style, written out in the code
            if (value is IList list && value is not string)
            {
                var listed = text.Split(',').Select(t => Number(t)).ToList();
                Assert.That(list.Cast<object>().Select(Convert.ToDouble), Is.EqualTo(listed), row.Name);
            }
            else if (value is string str)
                Assert.That(str, Is.EqualTo(text.Trim('"')), row.Name);
            else if (value is TimeSpan span)
            {
                var m = Regex.Match(text, @"TimeSpan\.From(\w+)\(([\d.]+)\)");
                var expected = m.Groups[1].Value switch
                {
                    "Days" => TimeSpan.FromDays(Number(m.Groups[2].Value)),
                    "Hours" => TimeSpan.FromHours(Number(m.Groups[2].Value)),
                    "Seconds" => TimeSpan.FromSeconds(Number(m.Groups[2].Value)),
                    _ => throw new AssertionException(row.Name + ": " + text),
                };
                Assert.That(span, Is.EqualTo(expected), row.Name);
            }
            else
                Assert.That(Convert.ToDouble(value), Is.EqualTo(Number(text)).Within(Math.Abs(Number(text)) * 1e-12), row.Name);
        }
    }

    static double Number(string text) => double.Parse(text.Trim().Replace("_", "").TrimEnd('f'), CultureInfo.InvariantCulture);

    static string PlanDoc()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", "plans", "thrumbrood-combat-plan.md");
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        throw new FileNotFoundException("docs/plans/thrumbrood-combat-plan.md above " + TestContext.CurrentContext.TestDirectory);
    }
}
