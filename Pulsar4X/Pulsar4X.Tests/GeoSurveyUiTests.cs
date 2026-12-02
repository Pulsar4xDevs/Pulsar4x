using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Level-aware survey checks, layer grouping and install-refusal notices. No ImGui and no game.</summary>
[TestFixture]
public class GeoSurveyUiTests
{
    static GeoSurveyView Geo(int level, int cap = 1, bool started = false, double percent = 0,
        bool complete = false, params GeoSurveyLayerView[] layers)
        => new(complete, started, percent, started ? 100 : 0, (long)percent, level, cap,
            layers.Length == 0 ? null : layers);

    static GeoSurveyLayerView Layer(DepositLayer layer, bool done = false, bool started = false, double percent = 0)
        => new(layer, done, started, done ? 100 : percent);

    static MineralDepositRow Deposit(string name, DepositLayer layer, DepositAccess access = DepositAccess.Full, long amount = 1000)
        => new(1, name, access, amount, 0.5, layer);

    static MineralMiningRow Mining(string name, DepositLayer layer, long? available = 500)
        => new(1, name, "", 0, available, 0.5, 0, false, layer);

    // ---- needs survey vs done at cap ----------------------------------------------------

    [Test]
    public void UnsurveyedBodyNeedsAShipAndHasNoBasics()
    {
        var geo = Geo(0);
        Assert.That(GeoSurveyUi.NeedsShipSurvey(geo), Is.True);
        Assert.That(GeoSurveyUi.DoneAtShipCap(geo), Is.False);
        Assert.That(GeoSurveyUi.HasRecon(geo), Is.False);
        Assert.That(GeoSurveyUi.ShowMinerals(geo), Is.False);
        Assert.That(GeoSurveyUi.CanFoundColony(geo), Is.False);
    }

    [Test]
    public void ReconIsDoneForAShipWithoutCrustTech()
    {
        var geo = Geo(1, cap: 1);
        Assert.That(GeoSurveyUi.NeedsShipSurvey(geo), Is.False);
        Assert.That(GeoSurveyUi.DoneAtShipCap(geo), Is.True);
        Assert.That(GeoSurveyUi.IsCappedBelowCrust(geo), Is.True);
        Assert.That(GeoSurveyUi.HasRecon(geo), Is.True);
        Assert.That(GeoSurveyUi.HasCrust(geo), Is.False);
        Assert.That(GeoSurveyUi.ShowMinerals(geo), Is.True);
        Assert.That(GeoSurveyUi.MineralsArePartial(geo), Is.True);
        Assert.That(GeoSurveyUi.CanFoundColony(geo), Is.True);
    }

    [Test]
    public void ReconStillNeedsAShipOnceCrustTechArrives()
    {
        var geo = Geo(1, cap: 2);
        Assert.That(GeoSurveyUi.NeedsShipSurvey(geo), Is.True);
        Assert.That(GeoSurveyUi.DoneAtShipCap(geo), Is.False);
        Assert.That(GeoSurveyUi.IsCappedBelowCrust(geo), Is.False);
        Assert.That(GeoSurveyUi.NextStageName(geo), Is.EqualTo("Crust"));
    }

    [Test]
    public void CrustIsDoneAtEitherCapAndMineralsAreFull()
    {
        foreach (var cap in new[] { 1, 2 })
        {
            var geo = Geo(2, cap);
            Assert.That(GeoSurveyUi.NeedsShipSurvey(geo), Is.False, "cap " + cap);
            Assert.That(GeoSurveyUi.DoneAtShipCap(geo), Is.True, "cap " + cap);
            Assert.That(GeoSurveyUi.HasCrust(geo), Is.True);
            Assert.That(GeoSurveyUi.MineralsArePartial(geo), Is.False);
            Assert.That(GeoSurveyUi.NextStageName(geo), Is.Empty);
        }
    }

    [Test]
    public void OldCompleteFlagStillCountsAsCrust()
    {
        var geo = Geo(0, complete: true);
        Assert.That(GeoSurveyUi.EffectiveLevel(geo), Is.EqualTo(2));
        Assert.That(GeoSurveyUi.HasCrust(geo), Is.True);
    }

    [Test]
    public void NullViewIsNotSurveyable()
    {
        Assert.That(GeoSurveyUi.NeedsShipSurvey(null), Is.False);
        Assert.That(GeoSurveyUi.DoneAtShipCap(null), Is.False);
        Assert.That(GeoSurveyUi.HasRecon(null), Is.False);
        Assert.That(GeoSurveyUi.Summary(null), Is.EqualTo("Not surveyable"));
        Assert.That(GeoSurveyUi.Badge(null), Is.Empty);
    }

    [Test]
    public void ShipCapIsClampedToOneOrTwo()
    {
        Assert.That(GeoSurveyUi.ShipCap(Geo(0, cap: 0)), Is.EqualTo(1));
        Assert.That(GeoSurveyUi.ShipCap(Geo(0, cap: 9)), Is.EqualTo(2));
    }

    [Test]
    public void TierNoteAppearsOnlyWhenSomeBodyIsCappedAtRecon()
    {
        Assert.That(GeoSurveyUi.TierNote(new[] { Geo(0), Geo(2) }), Is.Null);
        Assert.That(GeoSurveyUi.TierNote(new[] { Geo(0), Geo(1, 1) }), Is.Not.Null.And.Contains("Crust Survey"));
        Assert.That(GeoSurveyUi.TierNote(new[] { Geo(1, 2) }), Is.Null);
    }

    // ---- words --------------------------------------------------------------------------

    [Test]
    public void SummaryAndBadgeReadByLevel()
    {
        Assert.That(GeoSurveyUi.Summary(Geo(0)), Is.EqualTo("Not started"));
        Assert.That(GeoSurveyUi.Badge(Geo(0)), Is.EqualTo("Surveyable"));
        Assert.That(GeoSurveyUi.Summary(Geo(0, started: true, percent: 40)), Is.EqualTo("In progress 40%"));
        Assert.That(GeoSurveyUi.Badge(Geo(0, started: true, percent: 40)), Is.EqualTo("- 40%"));
        Assert.That(GeoSurveyUi.Badge(Geo(1, 1)), Is.EqualTo("Su (cap)"));
        Assert.That(GeoSurveyUi.Badge(Geo(1, 2, started: true, percent: 25)), Is.EqualTo("Su 25%"));
        Assert.That(GeoSurveyUi.Summary(Geo(1, 2, started: true, percent: 25)), Is.EqualTo("Surface, crust 25%"));
        Assert.That(GeoSurveyUi.Badge(Geo(2, 2)), Is.EqualTo("C"));
        Assert.That(GeoSurveyUi.Summary(Geo(2, 2)), Is.EqualTo("Crust"));
    }

    [Test]
    public void FinishedMantleAndSeabedShowInTheBadgeAndSummary()
    {
        var geo = Geo(2, 2, layers: new[]
        {
            Layer(DepositLayer.Mantle, done: true),
            Layer(DepositLayer.Seabed, done: true),
        });
        Assert.That(GeoSurveyUi.Badge(geo), Is.EqualTo("C+M+S"));
        Assert.That(GeoSurveyUi.Summary(geo), Is.EqualTo("Crust + Mantle + Seabed"));
    }

    [Test]
    public void OverallFillIsHalfPerShipStage()
    {
        Assert.That(GeoSurveyUi.OverallFill(Geo(0)), Is.EqualTo(0f));
        Assert.That(GeoSurveyUi.OverallFill(Geo(0, started: true, percent: 50)), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(GeoSurveyUi.OverallFill(Geo(1, 1, started: true, percent: 50)), Is.EqualTo(0.5f), "capped: no progress past recon");
        Assert.That(GeoSurveyUi.OverallFill(Geo(1, 2, started: true, percent: 50)), Is.EqualTo(0.75f).Within(0.001f));
        Assert.That(GeoSurveyUi.OverallFill(Geo(2)), Is.EqualTo(1f));
    }

    // ---- layer rows ---------------------------------------------------------------------

    [Test]
    public void LayerRowsLockUnsurveyedLayersAndNameMissingOnes()
    {
        var geo = Geo(2, 2, layers: new[]
        {
            Layer(DepositLayer.Mantle),
            Layer(DepositLayer.Seabed, started: true, percent: 30),
        });
        var rows = GeoSurveyUi.LayerRows(geo);
        Assert.That(rows.Select(r => r.Layer), Is.EqualTo(new[] { DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed }));
        Assert.That(rows[0].State, Is.EqualTo("Surveyed"));
        Assert.That(rows[1].State, Is.EqualTo(GeoSurveyUi.LockedNote));
        Assert.That(rows[1].Tone, Is.EqualTo(SurveyTone.Bad));
        Assert.That(rows[2].State, Is.EqualTo("30% surveyed"));

        var noOcean = GeoSurveyUi.LayerRows(Geo(2, 2, layers: Layer(DepositLayer.Mantle, done: true)));
        Assert.That(noOcean[2].Exists, Is.False);
        Assert.That(noOcean[2].State, Is.EqualTo("No ocean"));
        var rock = GeoSurveyUi.LayerRows(Geo(2, 2));
        Assert.That(rock[1].State, Is.EqualTo("No mantle"));
    }

    [Test]
    public void CrustRowExplainsTheCap()
    {
        Assert.That(GeoSurveyUi.LayerRows(Geo(1, 1))[0].State, Does.Contain("needs Crust Survey tech"));
        Assert.That(GeoSurveyUi.LayerRows(Geo(1, 2))[0].State, Does.Contain("crust not started"));
        Assert.That(GeoSurveyUi.LayerRows(Geo(0))[0].State, Is.EqualTo("Not surveyed"));
    }

    // ---- deposit and mining grouping ----------------------------------------------------

    [Test]
    public void DepositsGroupByLayerAndLockLayersWithNoRows()
    {
        var geo = Geo(2, 2, layers: new[]
        {
            Layer(DepositLayer.Mantle),
            Layer(DepositLayer.Seabed, done: true),
        });
        var deposits = new[]
        {
            Deposit("Zinc", DepositLayer.Crust),
            Deposit("Iron", DepositLayer.Crust),
            Deposit("Gold", DepositLayer.Seabed),
        };
        var groups = GeoSurveyUi.GroupDeposits(deposits, geo);
        Assert.That(groups.Select(g => g.Title), Is.EqualTo(new[] { "Crust", "Mantle", "Seabed" }));
        Assert.That(groups[0].Rows.Select(r => r.Name), Is.EqualTo(new[] { "Iron", "Zinc" }));
        Assert.That(groups[1].Locked, Is.True);
        Assert.That(groups[1].Note, Is.EqualTo(GeoSurveyUi.LockedNote));
        Assert.That(groups[2].Locked, Is.False);
        Assert.That(groups[2].Rows.Single().Name, Is.EqualTo("Gold"));
    }

    [Test]
    public void ALayerTheBodyLacksIsMarkedAbsentNotLocked()
    {
        var groups = GeoSurveyUi.GroupDeposits(new[] { Deposit("Iron", DepositLayer.Crust) }, Geo(2, 2));
        Assert.That(groups[1].Exists, Is.False);
        Assert.That(groups[1].Locked, Is.False);
        Assert.That(groups[1].Note, Is.EqualTo("No mantle"));
        Assert.That(groups[2].Note, Is.EqualTo("No ocean"));
    }

    [Test]
    public void ACompletedLayerWithNoRowsIsEmptyNotLocked()
    {
        var geo = Geo(2, 2, layers: Layer(DepositLayer.Mantle, done: true));
        var mantle = GeoSurveyUi.GroupDeposits(new MineralDepositRow[0], geo)[1];
        Assert.That(mantle.Locked, Is.False);
        Assert.That(mantle.Note, Is.EqualTo("No minerals found"));
    }

    [Test]
    public void CrustWithNoRowsReadsNotSurveyedBeforeReconAndEmptyAfter()
    {
        var before = GeoSurveyUi.GroupDeposits(null, Geo(0))[0];
        Assert.That(before.Locked, Is.True);
        Assert.That(before.Note, Is.EqualTo("Not surveyed"));
        var after = GeoSurveyUi.GroupDeposits(null, Geo(1, 1))[0];
        Assert.That(after.Locked, Is.False);
        Assert.That(after.Note, Is.EqualTo("No minerals detected"));
    }

    [Test]
    public void MiningRowsGroupTheSameWay()
    {
        var geo = Geo(2, 2, layers: new[] { Layer(DepositLayer.Mantle), Layer(DepositLayer.Seabed, done: true) });
        var groups = GeoSurveyUi.GroupMining(new[]
        {
            Mining("Copper", DepositLayer.Crust),
            Mining("Copper", DepositLayer.Seabed),
        }, geo);
        Assert.That(groups[0].Rows, Has.Count.EqualTo(1));
        Assert.That(groups[1].Locked, Is.True);
        Assert.That(groups[2].Rows.Single().Layer, Is.EqualTo(DepositLayer.Seabed));
    }

    [Test]
    public void AmountTextMarksUnknownAndPartialReadings()
    {
        Assert.That(GeoSurveyUi.AmountText(Deposit("Iron", DepositLayer.Crust, DepositAccess.None)), Is.EqualTo("Unknown"));
        Assert.That(GeoSurveyUi.AmountText(Deposit("Iron", DepositLayer.Crust, DepositAccess.Partial, 12345)), Is.EqualTo("~12,345"));
        Assert.That(GeoSurveyUi.AmountText(Deposit("Iron", DepositLayer.Crust, DepositAccess.Full, 12345)), Is.EqualTo("12,345"));
        Assert.That(GeoSurveyUi.AvailableToMineText(Mining("Iron", DepositLayer.Crust, null)), Is.EqualTo("Not surveyed"));
        Assert.That(GeoSurveyUi.AvailableToMineText(Mining("Iron", DepositLayer.Crust, 7)), Is.EqualTo("7"));
    }

    // ---- install refusals ---------------------------------------------------------------

    [Test]
    public void RefusedResultCarriesTheEnginesReason()
    {
        const string reason = "A seabed mine needs a body with an ocean.";
        Assert.That(CommandRefusalNotice.MessageFor(CommandResult.Reject(reason)), Is.EqualTo(reason));
        Assert.That(CommandRefusalNotice.MessageFor(CommandResult.Reject("")), Is.EqualTo("The command was refused."));
        Assert.That(CommandRefusalNotice.MessageFor(CommandResult.Ok("c1")), Is.Null);
        Assert.That(CommandRefusalNotice.MessageFor(null), Is.Null);
    }

    [Test]
    public void NoticeShowsAnAlreadyFinishedRefusalForItsOwnerOnly()
    {
        var notice = new CommandRefusalNotice(() => 0);
        notice.Watch(7, Task.FromResult(CommandResult.Reject("A seabed mine needs a body with an ocean.")));
        Assert.That(notice.Current(7), Is.EqualTo("A seabed mine needs a body with an ocean."));
        Assert.That(notice.Current(8), Is.Null);
    }

    [Test]
    public void NoticeAppearsWhenALateRefusalArrivesAndAcceptedClearsIt()
    {
        var notice = new CommandRefusalNotice(() => 0);
        var pending = new TaskCompletionSource<CommandResult>();
        notice.Watch(1, pending.Task);
        Assert.That(notice.Current(1), Is.Null);
        pending.SetResult(CommandResult.Reject("nope"));
        Assert.That(SpinUntil(() => notice.Current(1) != null), Is.True);
        Assert.That(notice.Current(1), Is.EqualTo("nope"));

        notice.Watch(1, Task.FromResult(CommandResult.Ok("c")));
        Assert.That(notice.Current(1), Is.Null);
    }

    [Test]
    public void ANewerSubmitIgnoresAnOlderLateReply()
    {
        var notice = new CommandRefusalNotice(() => 0);
        var first = new TaskCompletionSource<CommandResult>();
        notice.Watch(1, first.Task);
        notice.Watch(1, Task.FromResult(CommandResult.Ok("c")));
        first.SetResult(CommandResult.Reject("stale"));
        Task.Delay(50).Wait();
        Assert.That(notice.Current(1), Is.Null);
    }

    [Test]
    public void NoticeFadesAfterItsLifetime()
    {
        long now = 0;
        var notice = new CommandRefusalNotice(() => now);
        notice.Watch(1, Task.FromResult(CommandResult.Reject("nope")));
        now = CommandRefusalNotice.LifetimeMs;
        Assert.That(notice.Current(1), Is.EqualTo("nope"));
        now = CommandRefusalNotice.LifetimeMs + 1;
        Assert.That(notice.Current(1), Is.Null);
    }

    [Test]
    public void FaultedCommandShowsNothing()
    {
        var notice = new CommandRefusalNotice(() => 0);
        notice.Watch(1, Task.FromException<CommandResult>(new System.InvalidOperationException("boom")));
        Assert.That(notice.Current(1), Is.Null);
    }

    static bool SpinUntil(System.Func<bool> condition)
        => System.Threading.SpinWait.SpinUntil(condition, 2000);
}
