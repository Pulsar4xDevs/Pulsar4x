using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The Thrumbrood creature pack: one byRole file per growth stage plus the queen. No ImGui and no game.</summary>
[TestFixture]
public class PortraitThrumbroodTests
{
    static readonly string[] Roles =
        Enumerable.Range(1, 12).Select(i => "stage-" + i).Append("queen").ToArray();

    static PortraitCatalog Shipped()
    {
        string? dir = PortraitPickerTests.FindShippedPortraitsDir();
        Assert.That(dir, Is.Not.Null, "the shipped Portraits folder should be findable");
        return PortraitCatalog.Load(dir!);
    }

    [Test]
    public void Pack_DeclaresStageRoles_AndHasAFilePerRole()
    {
        var catalog = Shipped();
        var pack = catalog.ResolveSpecies(PortraitIdentity.ThrumbroodSpecies);
        Assert.That(pack.Id, Is.EqualTo("thrumbrood"));
        Assert.That(pack.Roles, Is.EqualTo(Roles));
        Assert.That(pack.PaletteOrder, Is.EqualTo(new[] { "hide", "plate", "glow" }));
        foreach (var layer in pack.Layers.Where(l => l.ByRole))
            foreach (var role in Roles)
                Assert.That(pack.FilesByFolder[layer.Folder], Does.Contain(PortraitCatalog.LayerPath(layer, role + ".png")),
                    $"{layer.Id}/{role}.png");
        Assert.That(File.Exists(Path.Combine(catalog.DirectoryPath, "species", "thrumbrood", "body", "queen.png")), Is.True);
    }

    [TestCase(1, false, "stage-1")]
    [TestCase(7, false, "stage-7")]
    [TestCase(12, false, "stage-12")]
    [TestCase(0, false, "stage-1")]
    [TestCase(40, false, "stage-12")]
    [TestCase(5, true, "queen")]
    public void Identity_MapsStageAndQueenToRole(int stage, bool queen, string role)
    {
        var portrait = PortraitIdentity.Thrumbrood(4711, stage, queen);
        Assert.That(portrait, Is.EqualTo(new PortraitRef(4711, role, "thrumbrood")));
        Assert.That(portrait.IsEmpty, Is.False);
    }

    [Test]
    public void Pick_UsesTheStageFile_AndUnknownRolesFallBackToStageOne()
    {
        var catalog = Shipped();
        var stage9 = PortraitPicker.Pick(catalog, 123, "stage-9", Vector4.One, "thrumbrood");
        Assert.That(stage9.Single(p => p.File?.Contains("/body/") == true).File, Does.EndWith("body/stage-9.png"));
        Assert.That(stage9.Single(p => p.File?.Contains("/body/") == true).FallbackFile, Does.EndWith("body/stage-1.png"));

        var captain = PortraitPicker.Pick(catalog, 123, "captain", Vector4.One, "thrumbrood");
        Assert.That(captain.Single(p => p.File?.Contains("/body/") == true).File, Does.EndWith("body/stage-1.png"));

        // The human pack keeps the shared leader roles and the civilian fallback.
        var human = PortraitPicker.Pick(catalog, 123, "stage-9", Vector4.One, "human");
        Assert.That(human.Where(p => p.File?.Contains("/uniform/") == true).Select(p => p.File), Has.All.EndWith("uniform/civilian.png"));
    }

    [Test]
    public void Seeds_VaryPalettesAndBackground_NotTheStageArt()
    {
        var catalog = Shipped();
        var picks = Enumerable.Range(1, 40)
            .Select(seed => PortraitPicker.Pick(catalog, seed * 7919, "stage-6", Vector4.One, "thrumbrood"))
            .ToList();
        Assert.That(picks.Select(p => p[2].Tint).Distinct().Count(), Is.GreaterThan(3), "hide tint varies by seed");
        Assert.That(picks.Select(p => p[0].File).Distinct().Count(), Is.GreaterThan(1), "background varies by seed");
        Assert.That(picks.Select(p => p[2].File).Distinct().Single(), Does.EndWith("body/stage-6.png"));
    }
}
