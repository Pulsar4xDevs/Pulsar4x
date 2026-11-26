using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Pure layout for the peaked range tags shared by the designer and warehouse sliders.</summary>
[TestFixture]
public class PeakedLabelUiTests
{
    static PeakedLabelBoxSize Box(float width, float inset = 8f)
        => new(width, 16f, inset);

    static void AssertNoOverlap(IReadOnlyList<PeakedLabelPlacement> placed, float gap = 4f)
    {
        for (int i = 0; i < placed.Count; i++)
        {
            Assert.That(placed[i].Left, Is.GreaterThanOrEqualTo(0).Within(0.01));
            for (int j = i + 1; j < placed.Count; j++)
            {
                if (placed[i].Line != placed[j].Line)
                    continue;
                float a0 = placed[i].Left, a1 = placed[i].Left + placed[i].Width;
                float b0 = placed[j].Left, b1 = placed[j].Left + placed[j].Width;
                Assert.That(a1 <= b0 + 0.01f || b1 <= a0 + 0.01f, Is.True,
                    $"tags {i} and {j} overlap on line {placed[i].Line}");
            }
        }
    }

    [Test]
    public void Measure_MatchesTheDesignerBoxRules()
    {
        var box = PeakedLabelUi.Measure(20f, 10f, 6f, 3f);
        Assert.That(box.Width, Is.EqualTo(32f));
        Assert.That(box.Height, Is.EqualTo(16f));
        Assert.That(box.PeakInset, Is.EqualTo(8f));

        var narrow = PeakedLabelUi.Measure(0f, 10f, 6f, 3f);
        Assert.That(narrow.Width, Is.EqualTo(26f), "minimum width");
        Assert.That(narrow.PeakInset, Is.EqualTo(MathF.Min(8f, 26f * 0.5f - 2f)));
    }

    [Test]
    public void PreferredLeft_HangsMinLeftAndMaxRightOfThePeak()
    {
        var box = Box(40f, 8f);
        Assert.That(PeakedLabelUi.PreferredLeft(100f, box, PeakedLabelHang.HangLeft), Is.EqualTo(68f), "peak on the right edge");
        Assert.That(PeakedLabelUi.PreferredLeft(100f, box, PeakedLabelHang.HangRight), Is.EqualTo(92f), "peak on the left edge");
    }

    [Test]
    public void PushPairApart_PushesMinLeftAndMaxRight_AndStaysInClip()
    {
        // Two 60-wide tags both wanting to sit at the same 100 peak on a 0-200 clip, with the
        // designer's 12px mid-triangle gap: they must be pushed to either side without leaving the clip.
        float low = PeakedLabelUi.ClampLeft(PeakedLabelUi.PreferredLeft(100f, Box(60f, 8f), PeakedLabelHang.HangLeft), 60f, 0f, 200f);
        float high = PeakedLabelUi.ClampLeft(PeakedLabelUi.PreferredLeft(100f, Box(60f, 8f), PeakedLabelHang.HangRight), 60f, 0f, 200f);
        PeakedLabelUi.PushPairApart(ref low, 60f, ref high, 60f, 0f, 200f, PeakedLabelUi.DesignerPairGap);
        Assert.That(low, Is.GreaterThanOrEqualTo(0f));
        Assert.That(high + 60f, Is.LessThanOrEqualTo(200f));
        Assert.That(low + 60f + PeakedLabelUi.DesignerPairGap, Is.LessThanOrEqualTo(high + 0.01f));
    }

    [Test]
    public void Place_PushesStackedTagsApart_WithoutMerging()
    {
        // Four warehouse tags all at the left end, like Buy 0 / Make 0 / Recycle 0 / a far Sell.
        var stacked = new[]
        {
            new PeakedLabelSpec(10f, Box(40f), PeakedLabelHang.HangLeft, 0),
            new PeakedLabelSpec(10f, Box(44f), PeakedLabelHang.HangLeft, 1),
            new PeakedLabelSpec(10f, Box(56f), PeakedLabelHang.HangRight, 2),
        };
        var placed = PeakedLabelUi.Place(stacked, 0f, 400f, 4f);
        Assert.That(placed, Has.Count.EqualTo(3));
        AssertNoOverlap(placed);
        foreach (var p in placed)
        {
            Assert.That(p.Left, Is.GreaterThanOrEqualTo(0f));
            Assert.That(p.Left + p.Width, Is.LessThanOrEqualTo(400f));
        }
    }

    [Test]
    public void Place_WrapsToASecondLine_WhenTheyCannotFitSideBySide()
    {
        var tight = new[]
        {
            new PeakedLabelSpec(5f, Box(20f), PeakedLabelHang.HangLeft, 0),
            new PeakedLabelSpec(8f, Box(20f), PeakedLabelHang.HangLeft, 1),
        };
        var placed = PeakedLabelUi.Place(tight, 0f, 30f, 2f);
        Assert.That(placed, Has.Count.EqualTo(2));
        Assert.That(placed[0].Line != placed[1].Line, Is.True, "overflow uses a second line");
        AssertNoOverlap(placed, 2f);
        foreach (var p in placed)
        {
            Assert.That(p.Left, Is.GreaterThanOrEqualTo(0f));
            Assert.That(p.Left + p.Width, Is.LessThanOrEqualTo(30f));
        }
    }

    [Test]
    public void Place_LeavesFarApartTagsOnTheirPeaks()
    {
        var box = Box(30f, 8f);
        var specs = new[]
        {
            new PeakedLabelSpec(10f, box, PeakedLabelHang.HangLeft, 0),
            new PeakedLabelSpec(180f, box, PeakedLabelHang.HangRight, 1),
        };
        var placed = PeakedLabelUi.Place(specs, 0f, 200f, 4f);
        Assert.That(placed, Has.Count.EqualTo(2));
        Assert.That(placed[0].Line, Is.EqualTo(0));
        Assert.That(placed[1].Line, Is.EqualTo(0));
        Assert.That(placed[0].Left, Is.EqualTo(PeakedLabelUi.ClampLeft(PeakedLabelUi.PreferredLeft(10f, box, PeakedLabelHang.HangLeft), 30f, 0f, 200f)));
        Assert.That(placed[1].Left, Is.EqualTo(PeakedLabelUi.ClampLeft(PeakedLabelUi.PreferredLeft(180f, box, PeakedLabelHang.HangRight), 30f, 0f, 200f)));
        AssertNoOverlap(placed);
    }
}
