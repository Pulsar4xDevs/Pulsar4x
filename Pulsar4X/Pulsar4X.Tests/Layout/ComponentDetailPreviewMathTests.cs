using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Layout;

/// <summary>The read-only component detail preview in the Component Designer: live size, stepped scale, zones, armour line and masses.</summary>
[TestFixture]
public class ComponentDetailPreviewMathTests
{
    const double CanvasW = 400, CanvasH = 220;

    static ComponentShapeSpec Engine()
    {
        var spec = new ComponentShapeSpec
        {
            Envelope = new ShapeEnvelope { Aspect = 2.0 },
            Placement = new ShapePlacement { Exposure = ShapeExposure.External, Faces = ShapeFaces.Aft },
        };
        spec.Zones.Add(new ShapeZone { Id = "body", X = 0.4, W = 0.6, H = 1.0, Resources = { ["steel"] = 3 }, ArmorLineX = 0.4 });
        spec.Zones.Add(new ShapeZone { Id = "bell", X = 0.0, W = 0.4, H = 0.8, Resources = { ["steel"] = 1 } });
        spec.Hardpoints.Add(new ShapeHardpoint { Id = "mount", X = 1.0, Y = 0.5 });
        return spec;
    }

    [Test]
    public void FootprintGrowsSmoothlyAndMonotonicallyWithVolume()
    {
        double prevL = 0, prevW = 0;
        foreach (double v in new[] { 0.1, 0.5, 1, 2, 5, 10, 50, 100, 1000 })
        {
            var f = ComponentDetailPreviewMath.Footprint(v, 2.0);
            Assert.That(f.LengthM, Is.GreaterThan(prevL));
            Assert.That(f.WidthM, Is.GreaterThan(prevW));
            Assert.That(f.LengthM / f.WidthM, Is.EqualTo(2.0).Within(1e-9));
            Assert.That(f.LengthM * f.WidthM * f.DepthM, Is.EqualTo(v).Within(1e-9 * Math.Max(1, v)), "volume is recovered");
            prevL = f.LengthM;
            prevW = f.WidthM;
        }
        // Eight times the volume doubles every side.
        var a = ComponentDetailPreviewMath.Footprint(3, 1.5);
        var b = ComponentDetailPreviewMath.Footprint(24, 1.5);
        Assert.That(b.LengthM / a.LengthM, Is.EqualTo(2).Within(1e-9));
    }

    [Test]
    public void FootprintPlanMatchesTheShipDesignerLayoutSizing()
    {
        // The solver sizes a slot as area = V / sliceDepth, L = sqrt(area x aspect), W = sqrt(area / aspect).
        // With the part's own depth as the slice depth the preview gives the same plan.
        foreach (double v in new[] { 0.3, 4, 60 })
        foreach (double aspect in new[] { 0.5, 1, 3 })
        {
            var f = ComponentDetailPreviewMath.Footprint(v, aspect);
            double area = LayoutRules.SliceAreaM2(v, f.DepthM, 1.0);
            Assert.That(f.LengthM, Is.EqualTo(Math.Sqrt(area * aspect)).Within(1e-9));
            Assert.That(f.WidthM, Is.EqualTo(Math.Sqrt(area / aspect)).Within(1e-9));
        }
    }

    [Test]
    public void ZeroOrBadVolumeDoesNotBreakTheFootprint()
    {
        foreach (double v in new[] { 0, -5, double.NaN, double.PositiveInfinity })
        {
            var f = ComponentDetailPreviewMath.Footprint(v, 0);
            Assert.That(f.LengthM, Is.GreaterThan(0));
            Assert.That(double.IsFinite(f.WidthM), Is.True);
            var s = ComponentDetailPreviewMath.ScaleFor(f, CanvasW, CanvasH);
            Assert.That(s.PxPerM, Is.GreaterThan(0));
        }
    }

    [Test]
    public void SteppedSpanKeepsThePartGrowingWithinABracketAndStepsUpPastIt()
    {
        double? lastSpan = null;
        double lastPx = 0;
        int steps = 0;
        var spans = new HashSet<double>();
        for (double v = 0.05; v < 5000; v *= 1.05)
        {
            var f = ComponentDetailPreviewMath.Footprint(v, 2.0);
            double span = ComponentDetailPreviewMath.ReferenceSpanM(f, CanvasW, CanvasH);
            double px = f.LengthM * CanvasW / span;
            spans.Add(span);
            // The span is a 1, 2, 5 x 10^n step.
            double p = Math.Pow(10, Math.Floor(Math.Log10(span) + 1e-9));
            Assert.That(new[] { p, 2 * p, 5 * p }.Any(x => Math.Abs(x - span) < 1e-9 * span), Is.True, $"span {span}");
            // The part always fits on the canvas.
            Assert.That(px, Is.LessThanOrEqualTo(CanvasW * ComponentDetailPreviewMath.FillFraction + 1e-6));
            Assert.That(f.WidthM * CanvasW / span, Is.LessThanOrEqualTo(CanvasH * ComponentDetailPreviewMath.FillFraction + 1e-6));
            if (lastSpan != null)
            {
                if (span == lastSpan)
                    Assert.That(px, Is.GreaterThan(lastPx), "within a bracket the drawn size grows with the volume");
                else
                {
                    Assert.That(span, Is.GreaterThan(lastSpan), "the span only steps up as the part grows");
                    steps++;
                }
            }
            lastSpan = span;
            lastPx = px;
        }
        Assert.That(steps, Is.GreaterThan(3));
        Assert.That(spans.Count, Is.EqualTo(steps + 1));
    }

    [Test]
    public void ZonesArmourLineAndHardpointsAreProjectedNoseLeft()
    {
        var spec = Engine();
        var f = ComponentDetailPreviewMath.Footprint(16, spec.Envelope.Aspect);
        var placement = ComponentDetailPreviewMath.PlacementFor(f);
        var pieces = ShipLayoutShapes.Project(placement, spec);
        Assert.That(pieces.Count, Is.EqualTo(2));

        double cx = 200, cy = 110, ppm = 20;
        var body = pieces[0].Bounds;
        // The body runs from X 0.4 to 1.0 of the envelope, so its fore edge is the envelope's left (nose) edge.
        var (left, right) = ComponentDetailPreviewMath.EnvelopeX(f, cx, ppm);
        var fore = ComponentDetailPreviewMath.ToScreen(body.MaxX, 0, cx, cy, ppm);
        var aft = ComponentDetailPreviewMath.ToScreen(body.MinX, 0, cx, cy, ppm);
        Assert.That(fore.Px, Is.EqualTo(left).Within(1e-6));
        Assert.That(aft.Px, Is.GreaterThan(fore.Px));
        Assert.That((body.MaxX - body.MinX) * ppm, Is.EqualTo(0.6 * f.LengthM * ppm).Within(1e-6));

        // Port is down.
        var port = ComponentDetailPreviewMath.ToScreen(0, f.WidthM / 2, cx, cy, ppm);
        Assert.That(port.Py, Is.GreaterThan(cy));
        var back = ComponentDetailPreviewMath.ToPlan(port.Px, port.Py, cx, cy, ppm);
        Assert.That(back.Y, Is.EqualTo(f.WidthM / 2).Within(1e-9));

        // Armour line at X 0.4 lies on the body's aft edge.
        Assert.That(ComponentDetailPreviewMath.ArmorLineOf(spec), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.ArmorLinePx(0.4, f, cx, ppm), Is.EqualTo(aft.Px).Within(1e-6));
        Assert.That(ComponentDetailPreviewMath.ExposedAft(spec), Is.True);

        var hp = ShipLayoutShapes.Hardpoints(placement, spec).Single();
        Assert.That(ComponentDetailPreviewMath.ToScreen(hp.Point.X, hp.Point.Y, cx, cy, ppm).Px, Is.EqualTo(left).Within(1e-6));

        // Hovering the middle of the bell finds the bell.
        var bellCentre = pieces[1].Bounds.Centre;
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, bellCentre)!.Zone.Id, Is.EqualTo("bell"));
    }

    [Test]
    public void ArmourLineOnlyShowsForExternalComponents()
    {
        var spec = Engine();
        spec.Placement.Exposure = ShapeExposure.Internal;
        Assert.That(ComponentDetailPreviewMath.ArmorLineOf(spec), Is.Null);
        spec.Placement.Exposure = ShapeExposure.External;
        spec.Placement.Faces = ShapeFaces.Fore;
        Assert.That(ComponentDetailPreviewMath.ExposedAft(spec), Is.False);
        Assert.That(ComponentDetailPreviewMath.ExposureLabel(spec, true), Is.EqualTo("External (straddles hull)"));
    }

    [Test]
    public void ZoneMassFollowsTheLiveMassPerUnit()
    {
        var spec = Engine();
        var cost = new Dictionary<string, long> { ["steel"] = 400 };
        var m1 = ComponentDetailPreviewMath.ZoneMasses(spec, cost, 1000);
        Assert.That(m1.Count, Is.EqualTo(2));
        Assert.That(m1[0].Fraction, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(m1[1].Fraction, Is.EqualTo(0.25).Within(1e-9));
        Assert.That(m1[0].MassKg, Is.EqualTo(750).Within(1e-9));
        var m2 = ComponentDetailPreviewMath.ZoneMasses(spec, cost, 2000);
        Assert.That(m2[0].MassKg, Is.EqualTo(1500).Within(1e-9), "doubling the mass doubles each zone");
        Assert.That(m1.Sum(m => m.MassKg), Is.EqualTo(1000).Within(1e-9));

        string tip = ComponentDetailPreviewMath.ZoneTooltip(spec, 0, m1, ComponentDetailPreviewMath.Footprint(16, 2));
        Assert.That(tip, Does.Contain("body"));
        Assert.That(tip, Does.Contain("steel"));
        Assert.That(tip, Does.Contain("750 kg"));
    }

    [Test]
    public void TemplateWithoutShapeGetsTheDefaultBlock()
    {
        var spec = ComponentShapes.Default(new Dictionary<string, long> { ["steel"] = 10 });
        Assert.That(spec.Zones.Count, Is.EqualTo(1));
        Assert.That(ComponentDetailPreviewMath.ArmorLineOf(spec), Is.Null);
        Assert.That(ComponentDetailPreviewMath.ExposureLabel(spec, false), Does.Contain("no shape spec"));
        var f = ComponentDetailPreviewMath.Footprint(8, ComponentDetailPreviewMath.AspectOf(null, 1f));
        Assert.That(f.LengthM, Is.EqualTo(2).Within(1e-9));
        var pieces = ShipLayoutShapes.Project(ComponentDetailPreviewMath.PlacementFor(f), spec);
        Assert.That(pieces.Count, Is.EqualTo(1));
        Assert.That(ComponentDetailPreviewMath.ZoneMasses(spec, new Dictionary<string, long> { ["steel"] = 10 }, 500)[0].MassKg, Is.EqualTo(500).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.DimensionText(f), Does.Contain("L 2.00 m"));
    }

    [Test]
    public void GridAndScaleBarAreNiceSteps()
    {
        Assert.That(ComponentDetailPreviewMath.GridStepM(10), Is.EqualTo(1).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.GridStepM(2), Is.EqualTo(0.2).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.GridStepM(50), Is.EqualTo(5).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.ScaleBarM(10), Is.EqualTo(2).Within(1e-9));
        Assert.That(ComponentDetailPreviewMath.ScaleBarM(5), Is.EqualTo(1).Within(1e-9));
    }
}

