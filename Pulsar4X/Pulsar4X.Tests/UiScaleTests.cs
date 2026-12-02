using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Scale clamping, font-pixel snapping, texture cap and window clamping. No ImGui.</summary>
[TestFixture]
public class UiScaleTests
{
    [TestCase(float.NaN, 1f)]
    [TestCase(float.PositiveInfinity, 1f)]
    [TestCase(float.NegativeInfinity, 1f)]
    [TestCase(0f, 0.5f)]
    [TestCase(-3f, 0.5f)]
    [TestCase(10f, 3f)]
    [TestCase(1.5f, 1.5f)]
    public void Sanitize_ClampsAndRejectsNonFinite(float input, float expected)
        => Assert.That(UiScale.Sanitize(input), Is.EqualTo(expected).Within(1e-6f));

    [Test]
    public void SnapToWholeFontPixels_LandsOnWholeDefaultFontPixels()
    {
        for (float s = UiScale.Min; s <= UiScale.Max; s += 0.013f)
        {
            float snapped = UiScale.SnapToWholeFontPixels(s);
            float px = UiScale.BaseFontPx * snapped;
            Assert.That(px, Is.EqualTo(System.MathF.Round(px)).Within(1e-3f), $"scale {s}");
            Assert.That(snapped, Is.InRange(UiScale.Min, UiScale.Max));
            Assert.That(snapped, Is.EqualTo(UiScale.Sanitize(snapped)).Within(1e-6f));
        }
    }

    [Test]
    public void SnapToWholeFontPixels_KeepsOneAndThreeExact()
    {
        Assert.That(UiScale.SnapToWholeFontPixels(1f), Is.EqualTo(1f));
        Assert.That(UiScale.SnapToWholeFontPixels(3f), Is.EqualTo(3f));
        // 1.5 x 13 = 19.5 px would be soft; it should move to 19 or 20 px.
        float px = UiScale.BaseFontPx * UiScale.SnapToWholeFontPixels(1.5f);
        Assert.That(px, Is.EqualTo(19f).Or.EqualTo(20f).Within(1e-3f));
    }

    [Test]
    public void MaxScaleForTexture_UnknownLimitMeansNoCap()
    {
        Assert.That(UiScale.MaxScaleForTexture(0), Is.EqualTo(UiScale.Max));
        Assert.That(UiScale.MaxScaleForTexture(-1), Is.EqualTo(UiScale.Max));
    }

    [Test]
    public void MaxScaleForTexture_SmallTexturesCapTheScale()
    {
        Assert.That(UiScale.MaxScaleForTexture(16384), Is.EqualTo(UiScale.Max));
        Assert.That(UiScale.MaxScaleForTexture(4096), Is.EqualTo(UiScale.Max));
        float cap1024 = UiScale.MaxScaleForTexture(1024);
        Assert.That(cap1024, Is.LessThan(UiScale.Max));
        Assert.That(cap1024, Is.GreaterThanOrEqualTo(UiScale.Min));
        // Never below the minimum even for a tiny texture.
        Assert.That(UiScale.MaxScaleForTexture(64), Is.EqualTo(UiScale.Min));
    }

    [Test]
    public void Effective_NeverExceedsTheTextureCapOrTheRange()
    {
        foreach (int tex in new[] { 0, 256, 512, 1024, 2048, 4096, 8192 })
        {
            foreach (float req in new[] { float.NaN, -1f, 0.5f, 0.77f, 1f, 1.37f, 2f, 2.9f, 3f, 99f })
            {
                float e = UiScale.Effective(req, tex);
                Assert.That(e, Is.InRange(UiScale.Min, UiScale.Max), $"tex {tex} req {req}");
                if (tex > 0 && UiScale.MaxScaleForTexture(tex) > UiScale.Min)
                    Assert.That(e, Is.LessThanOrEqualTo(UiScale.MaxScaleForTexture(tex) + 1e-4f), $"tex {tex} req {req}");
            }
        }
    }

    [Test]
    public void Effective_AtDefaultIsExactlyOne()
        => Assert.That(UiScale.Effective(1f, 8192), Is.EqualTo(1f));

    [Test]
    public void ScaledPx_RoundsAndIsAtLeastOne()
    {
        Assert.That(UiScale.ScaledPx(13f, 1f), Is.EqualTo(13f));
        Assert.That(UiScale.ScaledPx(16f, 1.5f), Is.EqualTo(24f));
        Assert.That(UiScale.ScaledPx(13f, 3f), Is.EqualTo(39f));
        Assert.That(UiScale.ScaledPx(0.1f, 0.5f), Is.EqualTo(1f));
        Assert.That(UiScale.ScaledPx(16f, float.NaN), Is.EqualTo(16f));
    }

    [Test]
    public void ScaleThickness_NeverDropsAVisibleLineBelowOnePixel()
    {
        Assert.That(UiScale.ScaleThickness(1f, 0.5f), Is.EqualTo(1f));
        Assert.That(UiScale.ScaleThickness(1f, 0.9f), Is.EqualTo(1f));
        Assert.That(UiScale.ScaleThickness(1f, 2.5f), Is.EqualTo(2f));
        Assert.That(UiScale.ScaleThickness(0f, 2f), Is.EqualTo(0f), "an invisible line stays invisible");
    }

    [Test]
    public void SafeSize_IsFiniteAndAtLeastOne()
    {
        Assert.That(UiScale.SafeSize(new Vector2(-5, 0)), Is.EqualTo(new Vector2(1, 1)));
        Assert.That(UiScale.SafeSize(new Vector2(float.NaN, float.PositiveInfinity)), Is.EqualTo(new Vector2(1, 1)));
        Assert.That(UiScale.SafeSize(new Vector2(30, 40)), Is.EqualTo(new Vector2(30, 40)));
    }

    [Test]
    public void ClampWindowSize_ShrinksOnlyTheAxesThatDoNotFit()
    {
        var vp = new Vector2(800, 600);
        Assert.That(UiScale.ClampWindowSize(new Vector2(1200, 300), vp), Is.EqualTo(new Vector2(800, 300)));
        Assert.That(UiScale.ClampWindowSize(new Vector2(500, 900), vp), Is.EqualTo(new Vector2(500, 600)));
        Assert.That(UiScale.ClampWindowSize(new Vector2(500, 300), vp), Is.EqualTo(new Vector2(500, 300)));
        Assert.That(UiScale.ClampWindowSize(new Vector2(float.NaN, -2), vp), Is.EqualTo(new Vector2(1, 1)));
    }

    [Test]
    public void ClampWindowSize_ZeroViewportDoesNotCollapseTheWindow()
        => Assert.That(UiScale.ClampWindowSize(new Vector2(400, 300), Vector2.Zero), Is.EqualTo(new Vector2(400, 300)));

    [Test]
    public void ClampWindowPos_PullsTheTitleBarBackOnScreen()
    {
        var vp = new Vector2(800, 600);
        var size = new Vector2(600, 700);
        // Above the top edge (the settings window used to open at y = -50).
        Assert.That(UiScale.ClampWindowPos(new Vector2(100, -50), size, vp).Y, Is.EqualTo(0f));
        // Far below the bottom.
        Assert.That(UiScale.ClampWindowPos(new Vector2(100, 2000), size, vp).Y, Is.EqualTo(600f - 48f));
        // Far to the right: some of it stays visible.
        Assert.That(UiScale.ClampWindowPos(new Vector2(5000, 10), size, vp).X, Is.EqualTo(800f - 48f));
        // Far to the left: its right edge keeps 48 px on screen.
        Assert.That(UiScale.ClampWindowPos(new Vector2(-5000, 10), size, vp).X, Is.EqualTo(48f - 600f));
    }

    [Test]
    public void ClampWindowPos_LeavesReachableWindowsAlone()
    {
        var vp = new Vector2(1280, 720);
        var pos = new Vector2(-100, 40); // partly off the left edge but its title bar is still reachable
        Assert.That(UiScale.ClampWindowPos(pos, new Vector2(500, 400), vp), Is.EqualTo(pos));
    }

    [Test]
    public void ClampWindowPos_NonFiniteBecomesOrigin()
        => Assert.That(UiScale.ClampWindowPos(new Vector2(float.NaN, float.PositiveInfinity), new Vector2(300, 200), new Vector2(800, 600)),
            Is.EqualTo(Vector2.Zero));

    [Test]
    public void ClampWindowPos_WindowNarrowerThanMinVisibleStaysInside()
    {
        var p = UiScale.ClampWindowPos(new Vector2(5000, 0), new Vector2(20, 20), new Vector2(800, 600));
        Assert.That(p.X, Is.LessThanOrEqualTo(800f - 20f + 0.001f));
    }

    [Test]
    public void StepUp_WalksEveryWholeFontPixelThenStops()
    {
        const int tex = 8192;
        float s = UiScale.Effective(UiScale.Min, tex);
        int steps = 0;
        float prev = s;
        while (UiScale.CanStepUp(s, tex))
        {
            s = UiScale.StepUp(s, tex);
            Assert.That(s, Is.GreaterThan(prev));
            float px = UiScale.BaseFontPx * s;
            Assert.That(px, Is.EqualTo(System.MathF.Round(px)).Within(1e-3f));
            prev = s;
            steps++;
            Assert.That(steps, Is.LessThan(100), "must terminate");
        }
        Assert.That(s, Is.EqualTo(UiScale.Effective(UiScale.Max, tex)));
        Assert.That(UiScale.StepUp(s, tex), Is.EqualTo(s));
        Assert.That(UiScale.CanStepUp(s, tex), Is.False);
        // 7 px through 39 px inclusive is 32 steps up from the minimum.
        Assert.That(steps, Is.EqualTo(32));
    }

    [Test]
    public void StepDown_WalksBackToTheMinimumThenStops()
    {
        const int tex = 8192;
        float s = UiScale.Effective(UiScale.Max, tex);
        int steps = 0;
        while (UiScale.CanStepDown(s, tex))
        {
            float next = UiScale.StepDown(s, tex);
            Assert.That(next, Is.LessThan(s));
            s = next;
            steps++;
            Assert.That(steps, Is.LessThan(100), "must terminate");
        }
        Assert.That(s, Is.EqualTo(UiScale.Effective(UiScale.Min, tex)));
        Assert.That(UiScale.StepDown(s, tex), Is.EqualTo(s));
        Assert.That(UiScale.CanStepDown(s, tex), Is.False);
        Assert.That(steps, Is.EqualTo(32));
    }

    [Test]
    public void StepDown_AndStepUp_FromOffStepGoToAdjacentSteps()
    {
        // 1.5 x 13 = 19.5 px snaps to 20 px; − goes to 19, + goes to 21.
        const float off = 1.5f;
        const int tex = 8192;
        float snapped = UiScale.Effective(off, tex);
        Assert.That(snapped, Is.EqualTo(20f / 13f).Within(1e-5f));
        Assert.That(UiScale.StepDown(off, tex), Is.EqualTo(19f / 13f).Within(1e-5f));
        Assert.That(UiScale.StepUp(off, tex), Is.EqualTo(21f / 13f).Within(1e-5f));
        Assert.That(UiScale.CanStepDown(off, tex), Is.True);
        Assert.That(UiScale.CanStepUp(off, tex), Is.True);
    }

    [Test]
    public void Step_RespectsTextureCap()
    {
        const int tex = 1024;
        float cap = UiScale.Effective(UiScale.Max, tex);
        Assert.That(cap, Is.LessThan(UiScale.Max));
        Assert.That(UiScale.CanStepUp(cap, tex), Is.False);
        Assert.That(UiScale.StepUp(cap, tex), Is.EqualTo(cap));
        Assert.That(UiScale.CanStepDown(cap, tex), Is.True);
        Assert.That(UiScale.StepDown(cap, tex), Is.LessThan(cap));
    }

    [Test]
    public void Percent_IsTheSnappedScaleAsAWholeNumber()
    {
        Assert.That(UiScale.Percent(1f, 8192), Is.EqualTo(100));
        Assert.That(UiScale.Percent(1.5f, 8192), Is.EqualTo(154)); // 20/13
        Assert.That(UiScale.Percent(3f, 8192), Is.EqualTo(300));
        Assert.That(UiScale.Percent(UiScale.Min, 8192), Is.EqualTo(54)); // 7/13
    }

    [Test]
    public void UsePixelFont_FixedChoicesIgnoreScale()
    {
        foreach (float scale in new[] { 0.5f, 1f, 20f / 13f, 2f, 3f })
        {
            Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.ProggyClean, scale), Is.True, $"clean {scale}");
            Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.ProggyForever, scale), Is.False, $"forever {scale}");
        }
    }

    [Test]
    public void UsePixelFont_Auto_UsesCleanOnExact13PxMultiples()
    {
        const int tex = 8192;
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(1f, tex)), Is.True);   // 13 px, 100%
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(2f, tex)), Is.True);   // 26 px, 200%
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(3f, tex)), Is.True);   // 39 px, 300%
        Assert.That(UiScale.IsMultipleOfBaseFontPx(1f), Is.True);
        Assert.That(UiScale.IsMultipleOfBaseFontPx(2f), Is.True);
        Assert.That(UiScale.IsMultipleOfBaseFontPx(3f), Is.True);
    }

    [Test]
    public void UsePixelFont_Auto_UsesForeverOffThe13PxGrid()
    {
        const int tex = 8192;
        // 154% is 20 px; 54% is 7 px; 108% is 14 px.
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(20f / 13f, tex)), Is.False);
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(UiScale.Min, tex)), Is.False);
        Assert.That(UiScale.UsePixelFont(UiScale.UiFontMode.Auto, UiScale.Effective(14f / 13f, tex)), Is.False);
        Assert.That(UiScale.IsMultipleOfBaseFontPx(20f / 13f), Is.False);
        Assert.That(UiScale.IsMultipleOfBaseFontPx(7f / 13f), Is.False);
    }

    [Test]
    public void SanitizeFont_UnknownValuesBecomeProggyClean()
    {
        Assert.That(UiScale.SanitizeFont(UiScale.UiFontMode.Auto), Is.EqualTo(UiScale.UiFontMode.Auto));
        Assert.That(UiScale.SanitizeFont((UiScale.UiFontMode)99), Is.EqualTo(UiScale.UiFontMode.ProggyClean));
        Assert.That(UiScale.UsePixelFont((UiScale.UiFontMode)99, 20f / 13f), Is.True);
    }
}

