using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

[TestFixture]
public class MaterialKeysTests
{
    [Test]
    public void PlainResource_IsOnePartOfItself()
    {
        var info = MaterialKeys.Parse("stainless-steel");
        Assert.That(info.Kind, Is.EqualTo(MaterialKeyKind.Resource));
        Assert.That(info.Id, Is.EqualTo("stainless-steel"));
        Assert.That(info.Parts, Is.EqualTo(new[] { new MaterialPart("stainless-steel", 1) }));
        Assert.That(info.Dominant, Is.EqualTo(new MaterialPart("stainless-steel", 1)));
    }

    [Test]
    public void Composite_GivesItsMassFractions_InIdOrder_AndADominantPart()
    {
        var info = MaterialKeys.Parse("composite:copper=0.300|stainless-steel=0.700");
        Assert.That(info.Kind, Is.EqualTo(MaterialKeyKind.Composite));
        Assert.That(info.Id, Is.EqualTo("composite:copper=0.300|stainless-steel=0.700"));
        Assert.That(info.Parts.Select(p => p.Id), Is.EqualTo(new[] { "copper", "stainless-steel" }));
        Assert.That(info.Parts.Select(p => p.MassFraction), Is.EqualTo(new[] { 0.3, 0.7 }).Within(1e-12));
        Assert.That(info.Dominant!.Value.Id, Is.EqualTo("stainless-steel"));
    }

    [Test]
    public void Dominant_BreaksTiesByOrdinalId()
        => Assert.That(MaterialKeys.Parse("composite:b=0.500|a=0.500").Dominant!.Value.Id, Is.EqualTo("a"));

    [TestCase("armor:aluminium", MaterialKeyKind.Armor, "aluminium")]
    [TestCase("contents:xenon-gas", MaterialKeyKind.Contents, "xenon-gas")]
    public void PrefixedKeys_HaveTheirKindAndOneResource(string key, MaterialKeyKind kind, string id)
    {
        var info = MaterialKeys.Parse(key);
        Assert.That(info.Kind, Is.EqualTo(kind));
        Assert.That(info.Id, Is.EqualTo(id));
        Assert.That(info.Parts.Single().Id, Is.EqualTo(id));
    }

    [Test]
    public void ComponentKey_HasNoParts()
    {
        var info = MaterialKeys.Parse("component:engine-1");
        Assert.That(info.Kind, Is.EqualTo(MaterialKeyKind.Component));
        Assert.That(info.Id, Is.EqualTo("engine-1"));
        Assert.That(info.Parts, Is.Empty);
        Assert.That(info.Dominant, Is.Null);
    }

    [TestCase("composite:")]
    [TestCase("composite:a|b")]
    [TestCase("composite:a=x")]
    [TestCase("composite:a=-1")]
    [TestCase("composite:a=0.000")]
    [TestCase("")]
    public void AKeyItCannotRead_IsAPlainResource_AndNeverThrows(string key)
    {
        var info = MaterialKeys.Parse(key);
        Assert.That(info.Kind, Is.EqualTo(MaterialKeyKind.Resource));
        Assert.That(info.Id, Is.EqualTo(key));
    }

    [Test]
    public void Index_KeysTheSceneMaterials()
    {
        var steel = new MaterialProfile("steel", 7900, 500, 16, 1700, 2e8, 5e8, 200);
        var scene = new ShipScene("d", 1, "h", new[] { steel }, new[] { new SceneSlice("plan", 1, 1, 1, new Vec2d[0], new SceneBlock[0]) }, 0.1);
        Assert.That(MaterialKeys.Index(scene)["steel"], Is.SameAs(steel));
    }
}

