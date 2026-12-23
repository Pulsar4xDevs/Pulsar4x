using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

/// <summary>
/// Sensor phase 4, answer 1: a sensor band may not lie in or span the stretch no researched detector covers (radio
/// without Bolometers leaves 14 µm to 1 mm uncovered at the Warp Tech start). The rules (<see cref="RangeGap"/>), the
/// gap the passive sensor and the missile seeker declare, and the server refusing such a design.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorBandGapTests
{
    [Test]
    public void RangeGap_SnapsAHandleToTheNearerEdge_AndKeepsTheBandOnOneSide()
    {
        const double gapMin = 14_000, gapMax = 1_000_000;
        Assert.That(RangeGap.SnapOutOfGap(20_000, gapMin, gapMax, logScale: true), Is.EqualTo(gapMin));
        Assert.That(RangeGap.SnapOutOfGap(500_000, gapMin, gapMax, logScale: true), Is.EqualTo(gapMax), "nearer by ratio on a log track");
        Assert.That(RangeGap.SnapOutOfGap(500_000, gapMin, gapMax, logScale: false), Is.EqualTo(gapMin), "nearer by difference on a linear one");
        Assert.That(RangeGap.SnapOutOfGap(10_000, gapMin, gapMax, logScale: true), Is.EqualTo(10_000), "a covered value stays");
        Assert.That(RangeGap.SnapOutOfGap(20_000, 0, 0, logScale: true), Is.EqualTo(20_000), "no gap");

        Assert.That(RangeGap.ClampHigh(2e6, low: 7_000, gapMin, gapMax, logScale: true), Is.EqualTo(gapMin), "the upper edge may not cross");
        Assert.That(RangeGap.ClampLow(5_000, high: 2e6, gapMin, gapMax, logScale: true), Is.EqualTo(gapMax), "nor the lower edge");
        Assert.That(RangeGap.ClampLow(1.5e6, high: 2e6, gapMin, gapMax, logScale: true), Is.EqualTo(1.5e6));

        // Shifting the whole band: it jumps over once its middle has passed the gap's middle.
        Assert.That(RangeGap.ShiftDelta(7_000, 14_000, 1_000, gapMin, gapMax, logScale: true), Is.EqualTo(0), "pinned against the lower edge");
        Assert.That(RangeGap.ShiftDelta(7_000, 14_000, 200_000, gapMin, gapMax, logScale: true), Is.EqualTo(gapMax - 7_000), "jumped to the far side");
        Assert.That(RangeGap.ShiftDelta(7_000, 14_000, 2e6, gapMin, gapMax, logScale: true), Is.EqualTo(2e6), "clear of the gap");

        Assert.That(RangeGap.Problem(7_000, 14_000, gapMin, gapMax), Is.Null);
        Assert.That(RangeGap.Problem(1e6, 2e6, gapMin, gapMax), Is.Null);
        Assert.That(RangeGap.Problem(20_000, 30_000, gapMin, gapMax), Is.Not.Null);
        Assert.That(RangeGap.Problem(10_000, 20_000, gapMin, gapMax), Is.Not.Null);
        Assert.That(RangeGap.Problem(10_000, 2e6, gapMin, gapMax), Is.Not.Null, "spanning it");
    }

    [Test]
    public void RadioWithoutBolometers_RefusesABandInOrAcrossTheGap_ForTheSensorAndTheSeeker()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var game = created.Game;
        var faction = created.Faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        info.Data.Unlock("missile-electronics-suite");

        foreach (var templateId in new[] { "passive-sensor", "missile-electronics-suite" })
        {
            var low = Designer(templateId).ComponentDesignProperties["Min Detection Wavelength"];
            low.SetGap();
            Assert.That(RangeGap.IsOpen(low.GapMinValue, low.GapMaxValue), Is.False, templateId + ": no radio, no gap");
        }

        info.Data.IncrementTechLevel("tech-detector-radio");
        foreach (var templateId in new[] { "passive-sensor", "missile-electronics-suite" })
        {
            var low = Designer(templateId).ComponentDesignProperties["Min Detection Wavelength"];
            low.SetGap();
            Assert.That(low.GapMinValue, Is.EqualTo(14_000), templateId + ": the top of HgCdTe");
            Assert.That(low.GapMaxValue, Is.EqualTo(1_000_000), templateId + ": radio starts at 1 mm");
        }

        var ir = Create("passive-sensor", "Gap IR", 7_000, 14_000);
        Assert.That(ir.Accepted, Is.True, ir.RejectionReason);
        var radio = Create("passive-sensor", "Gap radio", 1e6, 1.5e6);
        Assert.That(radio.Accepted, Is.True, radio.RejectionReason);
        var inGap = Create("passive-sensor", "Gap blind", 20_000, 30_000);
        Assert.That(inGap.Accepted, Is.False, "a band in the gap is refused");
        TestContext.Out.WriteLine(inGap.RejectionReason);
        var straddle = Create("passive-sensor", "Gap straddle", 10_000, 20_000);
        Assert.That(straddle.Accepted, Is.False, "a band with one edge in the gap is refused");
        var seeker = Create("missile-electronics-suite", "Gap seeker", 20_000, 30_000, new DesignerInput("Passive Seeker", 1));
        Assert.That(seeker.Accepted, Is.False, "the seeker too");
        Assert.That(info.InternalComponentDesigns.Values.Count(d => d.Name.StartsWith("Gap ")), Is.EqualTo(2), "only the two covered bands were made");

        info.Data.IncrementTechLevel("tech-detector-bolometer");
        var bolometer = Create("passive-sensor", "Gap bolometer", 20_000, 30_000);
        Assert.That(bolometer.Accepted, Is.True, "Bolometers close the gap: " + bolometer.RejectionReason);

        ComponentDesigner Designer(string templateId) =>
            new ComponentDesigner(info.Data.ComponentTemplates[templateId], info.Data, techs, "gap-" + templateId);

        CommandResult Create(string templateId, string name, double min, double max, params DesignerInput[] extra) =>
            new CommandTranslator(game).Translate(faction, faction, new CreateComponentDesignCommand(faction.Id, templateId, name,
                extra.Concat(new[] { new DesignerInput("Min Detection Wavelength", min), new DesignerInput("Max Detection Wavelength", max) }).ToList()));
    }

    [Test]
    public void RadioWithoutBolometers_RefusesAFireControlTorchWavelengthInTheGap()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var game = created.Game;
        var faction = created.Faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));

        var torch = new ComponentDesigner(info.Data.ComponentTemplates["beam-fire-control"], info.Data, techs, "gap-fc")
            .ComponentDesignProperties["Torch Wavelength"];
        torch.SetGap();
        Assert.That(RangeGap.IsOpen(torch.GapMinValue, torch.GapMaxValue), Is.False, "no radio, no gap");

        info.Data.IncrementTechLevel("tech-detector-radio");
        torch.SetGap();
        Assert.That(torch.GapMinValue, Is.EqualTo(14_000), "the top of HgCdTe");
        Assert.That(torch.GapMaxValue, Is.EqualTo(1_000_000), "radio starts at 1 mm");

        var ir = Create("Gap torch IR", 10_000);
        Assert.That(ir.Accepted, Is.True, ir.RejectionReason);
        var radio = Create("Gap torch radio", 2e6);
        Assert.That(radio.Accepted, Is.True, radio.RejectionReason);
        var inGap = Create("Gap torch blind", 100_000);
        Assert.That(inGap.Accepted, Is.False, "a torch in the gap is refused");
        TestContext.Out.WriteLine(inGap.RejectionReason);

        info.Data.IncrementTechLevel("tech-detector-bolometer");
        var bolometer = Create("Gap torch bolometer", 100_000);
        Assert.That(bolometer.Accepted, Is.True, "Bolometers close the gap: " + bolometer.RejectionReason);

        CommandResult Create(string name, double wavelength) =>
            new CommandTranslator(game).Translate(faction, faction, new CreateComponentDesignCommand(faction.Id, "beam-fire-control", name,
                new[] { new DesignerInput("Torch Wavelength", wavelength) }.ToList()));
    }
}
