using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Client logic for the System window transfer-window column. No ImGui and no game.</summary>
[TestFixture]
public class TransferWindowUiTests
{
    static readonly DateTime AsOf = new(2026, 11, 5, 12, 0, 0);

    static TransferWindowEstimate Row(
        int id = 2,
        string name = "Mars",
        TransferWindowStatus status = TransferWindowStatus.Window,
        TimeSpan? timeTo = null,
        DateTime? windowAt = null,
        double? deltaV = null,
        string reason = "Earth–Mars")
        => new(id, name, status, timeTo, windowAt, deltaV, null, null, reason);

    static TransferWindowTable Table(params TransferWindowEstimate[] targets)
        => new("sol", 1, AsOf, AsOf, targets, "");

    [Test]
    public void AnyTime_ShowsNow()
    {
        var row = Row(status: TransferWindowStatus.AnyTime, timeTo: TimeSpan.Zero, reason: "parent to moon");
        Assert.That(TransferWindowUi.FormatCell(row), Is.EqualTo("now"));
        Assert.That(TransferWindowUi.Tooltip(row), Is.EqualTo("parent to moon"));
    }

    [Test]
    public void NotApplicable_ShowsDash()
    {
        var row = Row(status: TransferWindowStatus.NotApplicable, reason: "the target is a star");
        Assert.That(TransferWindowUi.FormatCell(row), Is.EqualTo("-"));
        Assert.That(TransferWindowUi.Tooltip(row), Is.EqualTo("the target is a star"));
    }

    [Test]
    public void MissingRow_ShowsDashAndEmptyTooltip()
    {
        Assert.That(TransferWindowUi.FormatCell(null), Is.EqualTo("-"));
        Assert.That(TransferWindowUi.Tooltip(null), Is.EqualTo(""));
    }

    [Test]
    public void Window_ShowsTimeToWindow()
    {
        var row = Row(timeTo: TimeSpan.FromDays(12) + TimeSpan.FromHours(4), windowAt: AsOf.AddDays(12), deltaV: 5600);
        Assert.That(TransferWindowUi.FormatCell(row), Is.EqualTo("12d 4h"));
    }

    [Test]
    public void Window_WithoutTimeToWindow_ShowsWindowAtAndDeltaV()
    {
        var at = new DateTime(2026, 11, 17, 8, 30, 0);
        var row = Row(timeTo: null, windowAt: at, deltaV: 5600);
        Assert.That(TransferWindowUi.FormatCell(row),
            Is.EqualTo(DateDisplay.FormatDate(at) + "  " + Stringify.Velocity(5600)));
    }

    [Test]
    public void FormatDuration_UsesTheLargestUsefulUnit()
    {
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.FromDays(400)), Is.EqualTo("1y 35d"));
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.FromDays(365)), Is.EqualTo("1y"));
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.FromHours(3.5)), Is.EqualTo("3h 30m"));
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.FromMinutes(9)), Is.EqualTo("9m"));
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.FromSeconds(12)), Is.EqualTo("12s"));
        Assert.That(TransferWindowUi.FormatDuration(TimeSpan.Zero), Is.EqualTo("0s"));
    }

    [Test]
    public void RowFor_MatchesByTargetId()
    {
        var mars = Row(2, "Mars");
        var venus = Row(3, "Venus", reason: "Earth–Venus");
        var table = Table(mars, venus);
        Assert.That(TransferWindowUi.RowFor(table, 3), Is.SameAs(venus));
        Assert.That(TransferWindowUi.RowFor(table, 2), Is.SameAs(mars));
        Assert.That(TransferWindowUi.RowFor(table, 99), Is.Null);
        Assert.That(TransferWindowUi.RowFor(null, 2), Is.Null);
    }

    [Test]
    public void Unsurveyed_HidesTheEstimateAndTooltip()
    {
        var hidden = Row(timeTo: TimeSpan.FromDays(12), reason: "Earth–Mars") with { Surveyed = false };
        var visible = Row(timeTo: TimeSpan.FromDays(12), reason: "Earth–Mars") with { Surveyed = true };
        Assert.That(TransferWindowUi.IsUnsurveyed(hidden), Is.True);
        Assert.That(TransferWindowUi.IsUnsurveyed(visible), Is.False);
        Assert.That(TransferWindowUi.IsUnsurveyed(null), Is.False, "a missing row is a dash, not an unsurveyed grey-out");
        Assert.That(TransferWindowUi.FormatCell(hidden), Is.EqualTo("-"));
        Assert.That(TransferWindowUi.Tooltip(hidden), Is.EqualTo(""));
        Assert.That(TransferWindowUi.FormatCell(visible), Is.EqualTo("12d 0h"));
        Assert.That(TransferWindowUi.Tooltip(visible), Is.EqualTo("Earth–Mars"));
        Assert.That(TransferWindowUi.FormatCell(Row(timeTo: TimeSpan.FromDays(12), reason: "Earth–Mars")),
            Is.EqualTo("12d 0h"), "Surveyed defaults to true");
    }

    [Test]
    public void FormatCell_CountsDownTimeToWindow_WithElapsedGameTime()
    {
        var asOf = AsOf;
        var row = Row(timeTo: TimeSpan.FromDays(2) + TimeSpan.FromHours(4), windowAt: asOf.AddDays(2).AddHours(4));
        Assert.That(TransferWindowUi.FormatCell(row, asOf, asOf), Is.EqualTo("2d 4h"));
        Assert.That(TransferWindowUi.FormatCell(row, asOf, asOf.AddDays(1)), Is.EqualTo("1d 4h"));
        Assert.That(TransferWindowUi.TimeRemaining(row, asOf, asOf.AddDays(3)), Is.EqualTo(TimeSpan.Zero));
        Assert.That(TransferWindowUi.FormatCell(row, asOf, asOf.AddDays(3)), Is.EqualTo("now"));
        Assert.That(TransferWindowUi.FormatCell(row), Is.EqualTo("2d 4h"), "no countdown without as-of and now");
    }

    [Test]
    public void ShouldRefetch_OnlyOnOpenOriginSystemOrRefresh()
    {
        Assert.That(TransferWindowUi.ShouldRefetch("sol", null, true, "sol", null, windowJustOpened: true, refreshPressed: false), Is.True);
        Assert.That(TransferWindowUi.ShouldRefetch("sol", null, true, "sol", null, windowJustOpened: false, refreshPressed: true), Is.True);
        Assert.That(TransferWindowUi.ShouldRefetch("sol", null, true, "sol", 4, windowJustOpened: false, refreshPressed: false), Is.True, "origin changed");
        Assert.That(TransferWindowUi.ShouldRefetch("sol", 4, true, "proxima", 4, windowJustOpened: false, refreshPressed: false), Is.True, "system changed");
        Assert.That(TransferWindowUi.ShouldRefetch(null, null, false, "sol", null, windowJustOpened: false, refreshPressed: false), Is.True, "no cache yet");
        Assert.That(TransferWindowUi.ShouldRefetch("sol", null, true, "sol", null, windowJustOpened: false, refreshPressed: false), Is.False, "not every frame");
        Assert.That(TransferWindowUi.ShouldRefetch("sol", 4, true, "sol", 4, windowJustOpened: false, refreshPressed: false), Is.False);
    }

    [Test]
    public void CoerceOrigin_ResetsWhenTheBodyIsNotInThisSystem()
    {
        var bodies = new[] { 1, 2, 3 };
        Assert.That(TransferWindowUi.CoerceOrigin(null, bodies), Is.Null);
        Assert.That(TransferWindowUi.CoerceOrigin(2, bodies), Is.EqualTo(2));
        Assert.That(TransferWindowUi.CoerceOrigin(99, bodies), Is.Null);
        Assert.That(TransferWindowUi.CoerceOrigin(2, Array.Empty<int>()), Is.Null);
    }

    [Test]
    public void OriginCaption_UsesReturnedOriginId()
    {
        string? NameOf(int id) => id == 1 ? "Earth" : null;
        Assert.That(TransferWindowUi.OriginCaption(Table(), NameOf), Is.EqualTo("Earth"));
        Assert.That(TransferWindowUi.OriginCaption(Table() with { OriginId = 8 }, NameOf), Is.EqualTo("body 8"));
        Assert.That(TransferWindowUi.OriginCaption(TransferWindowTable.None("sol", -1, "no colony in this system"), NameOf),
            Is.EqualTo("no colony in this system"));
        Assert.That(TransferWindowUi.OriginCaption(null, NameOf), Is.EqualTo("-"));
    }

    [Test]
    public void DefaultOriginLabel_NamesTheNullChoice()
        => Assert.That(TransferWindowUi.DefaultOriginLabel, Is.EqualTo("First colony"));
}
