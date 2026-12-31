using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>Item 64 round 3, slice 3: facility complexes (<see cref="FacilityComplexBlueprint"/>) reserved and kept by <see cref="ColonyComplexes"/>.</summary>
[TestFixture]
public class ColonyComplexTests
{
    const string Complex = "spaceport-complex";

    /// <summary>Only the stock complexes, read from the base mod's file.</summary>
    static ModDataStore Data()
    {
        var data = new ModDataStore();
        foreach (var item in JArray.Parse(File.ReadAllText("Data/basemod/facilityComplexes.json")).OfType<JObject>())
        {
            var bp = item["Payload"]!.ToObject<FacilityComplexBlueprint>()!;
            data.FacilityComplexes[bp.UniqueID] = bp;
        }
        return data;
    }

    static ColonyLayoutDB Founded(ColonyTerrain? terrain = null)
    {
        var layout = new ColonyLayoutDB(terrain ?? ColonyTerrain.Flat());
        Assert.That(ColonyComplexes.ReserveAtFounding(layout, Data()), Is.Null);
        return layout;
    }

    static ColonyPlot? Claim(ColonyLayoutDB layout, string id, string template, double length, double width, bool built = true)
        => Claim(layout, id, template, length, width, built, out _);

    static ColonyPlot? Claim(ColonyLayoutDB layout, string id, string template, double length, double width, bool built, out string? reason)
        => ColonyComplexes.Claim(layout, Data(), id, template + "-design", template, template, new FacilityFootprint(length, width, 10), built, out reason);

    static ColonyComplex Founding(ColonyLayoutDB layout) => layout.Complexes.Single(c => c.Founding);

    static Vec2 OutwardOf(ColonyComplex c) => new(-Math.Sin(c.Transform.HeadingRad), Math.Cos(c.Transform.HeadingRad));

    static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

    static string Json(ColonyLayoutDB db) => JToken.FromObject(db, JsonSerializer.Create(new JsonSerializerSettings { ContractResolver = new NonPublicResolver() })).ToString();

    [Test, Category("FastCheck")]
    public void TheStockComplexes_Load_AndPassValidation()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        Assert.That(store.FacilityComplexes.ContainsKey(Complex));
        Assert.That(ColonyComplexes.Validate(store), Is.Empty);
        Assert.That(store.FacilityComplexes[Complex].ReservedAtFounding);
    }

    [Test]
    public void Validation_RejectsAnAmbiguousMatch_AndAnEnvelopeSmallerThanItsTier()
    {
        var data = Data();
        var full = data.FacilityComplexes[Complex].Full;
        full.Members.First(m => m.Role == "airfield").TemplateIds.Add("shipyard");
        full.Members.First(m => m.Role == "shipyard").Envelopes[0].Width = 100;
        var errors = ColonyComplexes.Validate(data);
        Assert.That(errors.Any(e => e.Contains("template 'shipyard' matches both")), Is.True, string.Join("\n", errors));
        Assert.That(errors.Any(e => e.Contains("smaller than its largest facility")), Is.True, string.Join("\n", errors));

        // The reserved tier, checked against a facility's footprint.
        var bp = Data().FacilityComplexes[Complex];
        Assert.That(ColonyComplexes.CheckReservedSize(bp, "shipyard", "shipyard", new FacilityFootprint(362, 121, 20)), Is.Null);
        Assert.That(ColonyComplexes.CheckReservedSize(bp, "spaceport", "spaceport", new FacilityFootprint(1990, 995, 20)), Is.Not.Null);
    }

    [Test]
    public void Founding_ReservesTheWholeSpaceportComplex_SoAShipyardOrAirfieldBuiltFirstJoinsIt()
    {
        var layout = Founded();
        var complex = Founding(layout);
        Assert.That(layout.Plots.Where(p => p.ComplexId == complex.Id).Select(p => p.Role).OrderBy(r => r),
            Is.EqualTo(new[] { "airfield", "runway", "shipyard", "shipyard", "spaceport" }));
        Assert.That(layout.Plots.All(p => p.Status == PlotStatus.Reserved && p.InstallationId == null));

        var yard = Claim(layout, "yard-1", "shipyard", 362, 121)!;
        var airfield = Claim(layout, "air-1", "airfield", 380, 180)!;
        var port = Claim(layout, "port-1", "spaceport", 316, 158)!;
        Assert.That(layout.Complexes, Has.Count.EqualTo(1), "nothing rearranged, no second complex");
        Assert.That(new[] { yard, airfield, port }.Select(p => p.ComplexId), Is.All.EqualTo(complex.Id));
        Assert.That((yard.Role, airfield.Role, port.Role), Is.EqualTo(("shipyard", "airfield", "spaceport")));
        Assert.That(port.Status, Is.EqualTo(PlotStatus.Built));
        // Each footprint stands inside its envelope.
        foreach (var plot in new[] { yard, airfield, port })
            Assert.That(plot.Footprint!.Value.Corners().All(c => plot.Envelope.Expanded(1e-6).Contains(c)), plot.Role);
    }

    [Test]
    public void TheComplex_SharesOneRunway_WithApproachZones_AndPadsLaunchingAwayFromIt()
    {
        var layout = Founded();
        var complex = Founding(layout);
        var runway = layout.Plots.Single(p => p.Role == ColonyComplexes.RunwayRole);
        Assert.That((runway.Envelope.Length, runway.Envelope.Width), Is.EqualTo((900.0, 45.0)));
        var approaches = layout.ClearanceZones.Where(z => z.Kind == ClearanceKind.Approach).ToList();
        Assert.That(approaches, Has.Count.EqualTo(2));
        // Spaceport and airfield both stand directly beside the runway, on opposite sides.
        var port = layout.Plots.Single(p => p.Role == "spaceport");
        var airfield = layout.Plots.Single(p => p.Role == "airfield");
        Assert.That(port.Envelope.Expanded(25).Overlaps(runway.Envelope) && airfield.Envelope.Expanded(1).Overlaps(runway.Envelope));
        // Shipyards beside the spaceport on the side away from the runway.
        var outward = OutwardOf(complex);
        foreach (var yard in layout.Plots.Where(p => p.Role == "shipyard"))
            Assert.That(Dot(yard.Envelope.Centre - port.Envelope.Centre, outward), Is.GreaterThan(0));
        Assert.That(Dot(runway.Envelope.Centre - port.Envelope.Centre, outward), Is.LessThan(0));

        Assert.That(complex.LaunchPads, Has.Count.EqualTo(3));
        foreach (var pad in complex.LaunchPads)
        {
            Assert.That(port.Envelope.Contains(pad.PositionM), "on the spaceport");
            Assert.That(runway.Envelope.Expanded(50).Contains(pad.PositionM), Is.False, "clear of the runway");
            Assert.That(approaches.Any(z => ColonyGeometry.Contains(z.Polygon, pad.PositionM)), Is.False, "clear of the approaches");
            var downrange = new Vec2(Math.Cos(pad.DownrangeRad), Math.Sin(pad.DownrangeRad));
            Assert.That(Dot(downrange, pad.PositionM - runway.Envelope.Centre), Is.GreaterThan(0), "leads away from the runway");
        }
        // Nothing of the complex sits in its own approach zones.
        foreach (var plot in layout.Plots)
            foreach (var zone in approaches)
                Assert.That(ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), zone.Polygon), Is.False, plot.Role);
    }

    [Test]
    public void TheGrowthCorridor_KeepsOtherFacilitiesAndComplexesOut()
    {
        var layout = Founded();
        var complex = Founding(layout);
        var corridor = complex.GrowthCorridor!.Value;
        Assert.That(ColonyComplexes.IsFree(layout, corridor with { Length = 50, Width = 50 }), Is.False, "corridor");
        Assert.That(ColonyComplexes.IsFree(layout, layout.Plots.First(p => p.Role == "spaceport").Envelope with { Length = 10, Width = 10 }), Is.False, "reserved plot");
        Assert.That(ColonyComplexes.IsFree(layout, new RotatedRect(Founding(layout).Transform.OriginM - OutwardOf(complex) * 200, 50, 50, 0)), Is.True, "ground inside the colony");

        // A second complex keeps clear of the first's plot, approaches and corridor.
        var second = ColonyComplexes.Reserve(layout, Data().FacilityComplexes[Complex], out _)!;
        foreach (var plot in layout.Plots.Where(p => p.ComplexId == second.Id))
        {
            Assert.That(ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), corridor.Corners()), Is.False);
            Assert.That(ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), complex.ReservedBoundary), Is.False);
            Assert.That(layout.ClearanceZones.Where(z => z.ComplexId == complex.Id).Any(z => ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), z.Polygon)), Is.False);
        }
    }

    [Test]
    public void AnUpgradePastTheReservedTier_GrowsOutwardIntoTheCorridor_AndNothingBuiltMoves()
    {
        var layout = Founded();
        var complex = Founding(layout);
        var port = Claim(layout, "port-1", "spaceport", 600, 300)!;
        var airfield = Claim(layout, "air-1", "airfield", 380, 180)!;
        var outward = OutwardOf(complex);
        double anchor = Dot(port.Envelope.Centre, outward) - port.Envelope.Width / 2;
        var builtFootprint = port.Footprint!.Value;
        var airfieldBefore = (airfield.Envelope, airfield.Footprint);
        var runwayBefore = layout.Plots.Single(p => p.Role == ColonyComplexes.RunwayRole).Envelope;
        double corridorBefore = complex.GrowthCorridor!.Value.Width;
        int revision = layout.LayoutRevision;

        Assert.That(ColonyComplexes.CheckUpgrade(layout, "port-1", new FacilityFootprint(640, 420, 10)), Is.Null);
        Assert.That(ColonyComplexes.Upgrade(layout, "port-1", "port-2", "big-port", new FacilityFootprint(640, 420, 10)), Is.Null);

        Assert.That(port.InstallationId, Is.EqualTo("port-2"), "same plot, new instance");
        Assert.That(layout.Plots.Any(p => p.InstallationId == "port-1"), Is.False);
        Assert.That(port.Envelope.Width, Is.EqualTo(420).Within(1e-6));
        Assert.That(Dot(port.Envelope.Centre, outward) - port.Envelope.Width / 2, Is.EqualTo(anchor).Within(1e-6), "anchor edge fixed");
        Assert.That(Dot(port.Footprint!.Value.Centre, outward) - 210, Is.EqualTo(Dot(builtFootprint.Centre, outward) - builtFootprint.Width / 2).Within(1e-6));
        Assert.That((airfield.Envelope, airfield.Footprint), Is.EqualTo(airfieldBefore), "the airfield does not move");
        Assert.That(layout.Plots.Single(p => p.Role == ColonyComplexes.RunwayRole).Envelope, Is.EqualTo(runwayBefore), "the runway does not move");
        Assert.That(complex.GrowthCorridor!.Value.Width, Is.EqualTo(corridorBefore - 100).Within(1e-6));
        // The empty shipyard envelopes went out with it and still do not overlap it.
        foreach (var yard in layout.Plots.Where(p => p.Role == "shipyard"))
            Assert.That(yard.Envelope.Overlaps(port.Envelope), Is.False);
        Assert.That(layout.LayoutRevision, Is.GreaterThan(revision));
    }

    [Test]
    public void AnUpgradeThatDoesNotFit_IsRefused_AndTheLayoutIsAsItWas()
    {
        var layout = Founded();
        Claim(layout, "port-1", "spaceport", 600, 300);
        Claim(layout, "yard-1", "shipyard", 362, 121);
        string before = Json(layout);
        // A built shipyard stands outward of the spaceport: growing would move it.
        string? reason = ColonyComplexes.Upgrade(layout, "port-1", "port-2", "big-port", new FacilityFootprint(640, 420, 10));
        Assert.That(reason, Does.Contain("shipyard").And.Contain("another complex"));
        Assert.That(Json(layout), Is.EqualTo(before), "rolled back: nothing changed");
        // Longer than the plot along the complex: never shrunk silently.
        Assert.That(ColonyComplexes.CheckUpgrade(layout, "port-1", new FacilityFootprint(700, 300, 10)), Is.Not.Null);
        // Inside its envelope it simply swaps.
        Assert.That(ColonyComplexes.Upgrade(layout, "port-1", "port-2", "port", new FacilityFootprint(630, 310, 10)), Is.Null);
        Assert.That(layout.Plots.Single(p => p.Role == "spaceport").InstallationId, Is.EqualTo("port-2"));
    }

    [Test]
    public void AnUpgrade_IsRefused_WhenTheCorridorIsBlocked_OrOffTheMap()
    {
        // Blocked by something standing in the corridor.
        var layout = Founded();
        Claim(layout, "port-1", "spaceport", 600, 300);
        var corridor = Founding(layout).GrowthCorridor!.Value;
        layout.Plots.Add(new ColonyPlot { Id = "squatter", Role = "other", Status = PlotStatus.Built, InstallationId = "x", Envelope = corridor with { Length = 40, Width = corridor.Width } });
        Assert.That(ColonyComplexes.CheckUpgrade(layout, "port-1", new FacilityFootprint(640, 420, 10)), Does.Contain("blocked"));

        // The map's edge leaves no corridor at all.
        var tight = Founded(ColonyTerrain.Flat(2400, 2200));
        Assert.That(Founding(tight).GrowthCorridor, Is.Null);
        Claim(tight, "port-1", "spaceport", 600, 300);
        Assert.That(ColonyComplexes.Upgrade(tight, "port-1", "port-2", "big", new FacilityFootprint(640, 420, 10)), Does.Contain("no growth corridor"));
    }

    [Test]
    public void Queueing_Cancelling_Removing_AndASecondComplex()
    {
        var layout = Founded();
        var founding = Founding(layout);
        var queued = Claim(layout, "yard-1", "shipyard", 362, 121, built: false)!;
        Assert.That(queued.Status, Is.EqualTo(PlotStatus.Queued));
        Claim(layout, "yard-2", "shipyard", 362, 121);
        // Cancelling releases only that claim.
        ColonyComplexes.Cancel(layout, "yard-1");
        Assert.That(queued.Status, Is.EqualTo(PlotStatus.Reserved));
        Assert.That(queued.InstallationId, Is.Null);
        Assert.That(layout.Plots.Single(p => p.InstallationId == "yard-2").Status, Is.EqualTo(PlotStatus.Built));
        // The freed envelope is filled again in the same order.
        Assert.That(Claim(layout, "yard-3", "shipyard", 362, 121), Is.SameAs(queued));
        // A third shipyard starts a second complex.
        var third = Claim(layout, "yard-4", "shipyard", 362, 121)!;
        Assert.That(layout.Complexes, Has.Count.EqualTo(2));
        Assert.That(third.ComplexId, Is.Not.EqualTo(founding.Id));
        // Its last member gone, the second complex goes; the founding one stays when empty.
        ColonyComplexes.Remove(layout, "yard-4");
        Assert.That(layout.Complexes, Has.Count.EqualTo(1));
        Assert.That(layout.Plots.All(p => p.ComplexId == founding.Id));
        ColonyComplexes.Remove(layout, "yard-2");
        ColonyComplexes.Remove(layout, "yard-3");
        Assert.That(layout.Complexes.Single(), Is.SameAs(founding));
        Assert.That(layout.Plots.Count(p => p.Role == "shipyard" && p.Status == PlotStatus.Freed), Is.EqualTo(2));
    }

    [Test]
    public void AConstrainedSite_TakesTheCompactComplex_AndNoRoomIsRefusedWithAReason()
    {
        var compact = Founded(ColonyTerrain.Flat(2000, 1800));
        Assert.That(Founding(compact).Variant, Is.EqualTo("compact"));
        Assert.That(Claim(compact, "port-1", "spaceport", 316, 158), Is.Not.Null);

        var none = new ColonyLayoutDB(ColonyTerrain.Flat(1000, 1000));
        Assert.That(ColonyComplexes.ReserveAtFounding(none, Data()), Does.Contain("No room"));
        Assert.That(Claim(none, "port-1", "spaceport", 316, 158, true, out string? reason), Is.Null);
        Assert.That(reason, Does.Contain("No room"));
        Assert.That(none.Plots, Is.Empty);
    }

    [Test]
    public void TheSameCommands_GiveTheSameLayout_AndItComesBackFromASave()
    {
        ColonyLayoutDB Run()
        {
            var layout = Founded();
            Claim(layout, "port-1", "spaceport", 600, 300);
            Claim(layout, "yard-1", "shipyard", 362, 121, built: false);
            Claim(layout, "yard-2", "shipyard", 362, 121);
            Claim(layout, "yard-3", "shipyard", 362, 121);
            ColonyComplexes.MarkBuilt(layout, "yard-1");
            return layout;
        }
        var a = Run();
        Assert.That(Json(Run()), Is.EqualTo(Json(a)));

        var settings = new JsonSerializerSettings { PreserveReferencesHandling = PreserveReferencesHandling.Objects, TypeNameHandling = TypeNameHandling.Objects, ContractResolver = new NonPublicResolver() };
        var loaded = JsonConvert.DeserializeObject<ColonyLayoutDB>(JsonConvert.SerializeObject(a, settings), settings)!;
        Assert.That(Json(loaded), Is.EqualTo(Json(a)));
        Assert.That(Json((ColonyLayoutDB)a.Clone()), Is.EqualTo(Json(a)));
        // The loaded layout carries on as the original does.
        Assert.That(ColonyComplexes.Upgrade(loaded, "port-1", "port-2", "p", new FacilityFootprint(630, 310, 10)), Is.EqualTo(ColonyComplexes.Upgrade(a, "port-1", "port-2", "p", new FacilityFootprint(630, 310, 10))));
        Assert.That(Json(loaded), Is.EqualTo(Json(a)));
    }

    static readonly string[] Stock = { "spaceport-complex", "mining-complex", "industry-park", "military-base", "housing-district", "farming-water" };

    /// <summary>Slice 8: the six stock complexes load from the base mod, pass validation, and no template or kind is claimed twice.</summary>
    [Test, Category("FastCheck")]
    public void TheSixStockComplexes_Load_PassValidation_AndNoMemberMatchIsAmbiguous()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        Assert.That(store.FacilityComplexes.Keys.OrderBy(k => k), Is.EqualTo(Stock.OrderBy(k => k)));
        Assert.That(ColonyComplexes.Validate(store), Is.Empty);
        Assert.That(store.FacilityComplexes.Values.Where(b => b.ReservedAtFounding).Select(b => b.UniqueID), Is.EqualTo(new[] { Complex }), "only the spaceport is reserved at founding");
        var templates = store.FacilityComplexes.Values.SelectMany(b => b.Full.Members.SelectMany(m => m.TemplateIds)).ToList();
        Assert.That(templates, Is.Unique, "each template belongs to one member of one complex");
        Assert.That(templates.Where(id => !store.ComponentTemplates.ContainsKey(id)), Is.Empty, "every member names a real base mod template");

        // A template put in a second complex is rejected.
        store.FacilityComplexes["military-base"].Full.Members[0].TemplateIds.Add("factory");
        Assert.That(ColonyComplexes.Validate(store), Has.Some.Contains("template 'factory' is a member of both"));
    }

    /// <summary>Slice 8: each further complex is reserved whole by its first member, at the colony's edge clear of the founding spaceport, and its members fill its envelopes.</summary>
    [Test]
    public void EachFurtherComplex_IsReservedByItsFirstMember_AndPlacesItsMembersCleanly()
    {
        var layout = Founded();
        var builds = new (string Complex, string Template, double Length, double Width)[]
        {
            ("mining-complex", "dedicated-mine", 1225, 816), ("mining-complex", "smelter-foundry", 179, 112), ("mining-complex", "automine", 19, 11),
            ("industry-park", "factory-site", 200, 100), ("industry-park", "refinery-site", 179, 112), ("industry-park", "local-construction-site", 106, 76),
            ("industry-park", "fuel-farm", 365, 183), ("industry-park", "warehouse-site", 459, 183),
            ("military-base", "ground-training-base", 106, 76), ("military-base", "naval-academy", 118, 85),
            ("housing-district", "infrastructure-site", 245, 163), ("housing-district", "admin-complex", 84, 84), ("housing-district", "research-lab", 72, 55),
            ("farming-water", "farm-site", 400, 250), ("farming-water", "water-works-site", 122, 82),
        };
        int n = 0;
        foreach (var (complex, template, length, width) in builds)
        {
            var plot = ColonyComplexes.Claim(layout, Data(), $"i-{n++}", template + "-design", template, "", new FacilityFootprint(length, width, 10), true, out string? reason);
            Assert.That(plot, Is.Not.Null, $"{template}: {reason}");
            Assert.That(layout.Complexes.Single(c => c.Id == plot!.ComplexId).DefinitionId, Is.EqualTo(complex), template);
            Assert.That(plot!.Footprint!.Value.Corners().All(c => plot.Envelope.Expanded(1e-6).Contains(c)), template);
        }
        // Every kind is reserved. Members pack together from a complex's gate (follow-up C), so a long one that no longer fits beside them,
        // such as the warehouse beside a fuel farm, takes a second complex of its kind; nothing already placed is rearranged.
        Assert.That(layout.Complexes.Select(c => c.DefinitionId).Distinct().OrderBy(d => d), Is.EqualTo(Stock.OrderBy(d => d)), "one of each kind at least");
        Assert.That(layout.Complexes.Where(c => !c.Founding).All(c => c.Packed), "further complexes pack their members");

        // No two plots, and no plot and another complex's reserved ground, overlap.
        foreach (var plot in layout.Plots)
        {
            foreach (var other in layout.Plots.Where(p => p != plot))
                Assert.That(plot.Envelope.Overlaps(other.Envelope), Is.False, $"{plot.Id} and {other.Id}");
            foreach (var complex in layout.Complexes.Where(c => c.Id != plot.ComplexId))
                Assert.That(ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), complex.ReservedBoundary), Is.False, $"{plot.Id} on {complex.Id}");
            foreach (var zone in layout.ClearanceZones.Where(z => z.ComplexId != plot.ComplexId))
                Assert.That(ColonyGeometry.PolygonsOverlap(plot.Envelope.Corners(), zone.Polygon), Is.False, $"{plot.Id} in {zone.Id}");
        }

        // A facility no complex takes, a modded one, gets no plot and no reason: it stands alone.
        Assert.That(ColonyComplexes.Claim(layout, Data(), "odd", "odd-design", "odd-template", "", new FacilityFootprint(50, 50, 10), true, out string? none), Is.Null);
        Assert.That(none, Is.Null);
    }
}
