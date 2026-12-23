using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// The per-colony wage level: a multiple of the game's staff wage (0..3, 1 = baseline), set by
/// <see cref="SetColonyWageLevelCommand"/>. It scales the colony's staff wage bill, adds a satisfaction term and
/// scales the colony's migration pull. 1x changes nothing.
/// </summary>
[TestFixture]
public class ColonyWageLevelTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;
    Entity _company = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _company = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == _player.Id
                && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        ColonyNeeds.Ensure(_company);
        Needs.Satisfaction = 50;
    }

    ColonyWorkforceDB Wf => _company.TryGetDataBlob<ColonyWorkforceDB>(out var colonyWorkforceDB) ? colonyWorkforceDB : throw new KeyNotFoundException(nameof(ColonyWorkforceDB));
    ColonyNeedsDB Needs => _company.TryGetDataBlob<ColonyNeedsDB>(out var colonyNeedsDB) ? colonyNeedsDB : throw new KeyNotFoundException(nameof(ColonyNeedsDB));
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    double Target => ColonyNeeds.Target(_company, Needs);
    WorkforceView View => new GameProjector(_game).ProjectEntity(_company, _player.Id).GetView<WorkforceView>()!;

    CommandResult SetLevel(double level)
        => new CommandTranslator(_game).Translate(_player, _company, new SetColonyWageLevelCommand(_company.Id, level));

    [Test]
    public void DefaultLevel_KeepsTheBaselineWageSatisfactionAndPull()
    {
        Assert.That(FactionSpending.PaysWages(_game, _player.Id), Is.True);
        Assert.That(Wf.WageLevel, Is.EqualTo(1.0));
        Assert.That(Wf.Employed, Is.GreaterThan(0));

        var view = View;
        int days = FactionSpending.DaysInMonth(_game.TimePulse.GameGlobalDateTime);
        Assert.That(view.WageLevel, Is.EqualTo(1.0));
        Assert.That(view.StaffWagePerDay, Is.EqualTo(2m));
        Assert.That(view.StaffWagesPerMonth, Is.EqualTo((Wf.Employed + Wf.CommuterTotal) * 2m * days));

        long staff = FactionSpending.StaffOnPayroll(Info) + FactionSpending.CommutersByBloc(Info).Values.Sum();
        Assert.That(FactionSpending.StaffWagesPerDay(Info, 2m), Is.EqualTo(staff * 2m));

        var parts = ColonyNeeds.Breakdown(_company, Needs);
        Assert.That(parts.Any(p => p.Label == "Wages paid" && p.Delta == 5), Is.True);
        Assert.That(parts.Any(p => p.Label.StartsWith("Wage level")), Is.False, "no wage level line at 1x");
        Assert.That(ColonyNeeds.MigrationPull(_company), Is.EqualTo(ColonyNeeds.GoodsMet(_company, ColonyNeeds.LuxuryId) == true ? 1.2 : 1.0));
        Assert.That(MigrationPlanner.Band(_company), Is.EqualTo((int)Math.Floor(50 * ColonyNeeds.MigrationPull(_company) / 10)));
    }

    [Test]
    public void RaisingTheLevel_CostsMore_AndRaisesSatisfactionAndPull()
    {
        decimal costBefore = View.StaffWagesPerMonth;
        decimal factionBefore = FactionSpending.StaffWagesPerDay(Info, 2m);
        double targetBefore = Target;
        double pullBefore = ColonyNeeds.MigrationPull(_company);
        int bandBefore = MigrationPlanner.Band(_company);

        Assert.That(SetLevel(2.0).Accepted, Is.True);

        Assert.That(Wf.WageLevel, Is.EqualTo(2.0));
        var view = View;
        Assert.That(view.StaffWagePerDay, Is.EqualTo(4m));
        Assert.That(view.StaffWagesPerMonth, Is.EqualTo(costBefore * 2));
        long here = Wf.Employed + Wf.CommuterTotal;
        Assert.That(FactionSpending.StaffWagesPerDay(Info, 2m), Is.EqualTo(factionBefore + here * 2m));
        Assert.That(Target, Is.EqualTo(Math.Min(100, targetBefore + 10)));
        Assert.That(ColonyNeeds.Breakdown(_company, Needs).Single(p => p.Label.StartsWith("Wage level")).Delta, Is.EqualTo(10));
        Assert.That(ColonyNeeds.MigrationPull(_company), Is.EqualTo(pullBefore * 1.5).Within(1e-9));
        Assert.That(MigrationPlanner.Band(_company), Is.GreaterThan(bandBefore));
    }

    [Test]
    public void LoweringTheLevel_SavesCredits_AndLowersSatisfactionAndPull()
    {
        decimal costBefore = View.StaffWagesPerMonth;
        double targetBefore = Target;
        double pullBefore = ColonyNeeds.MigrationPull(_company);
        int bandBefore = MigrationPlanner.Band(_company);

        Assert.That(SetLevel(0.5).Accepted, Is.True);

        Assert.That(View.StaffWagesPerMonth, Is.EqualTo(costBefore / 2));
        Assert.That(Target, Is.EqualTo(Math.Max(0, targetBefore - 10)));
        Assert.That(ColonyNeeds.MigrationPull(_company), Is.EqualTo(pullBefore * 0.75).Within(1e-9));
        Assert.That(MigrationPlanner.Band(_company), Is.LessThan(bandBefore));

        Assert.That(SetLevel(0).Accepted, Is.True);
        Assert.That(View.StaffWagesPerMonth, Is.EqualTo(0m));
        Assert.That(ColonyNeeds.Breakdown(_company, Needs).Single(p => p.Label.StartsWith("Wage level")).Delta, Is.EqualTo(-20));
    }

    [Test]
    public void Payday_BillsEachColonyAtItsLevel()
    {
        var t0 = _company.StarSysDateTime.Date;
        var first = new DateTime(t0.Year, t0.Month, 1, 0, 0, 0, t0.Kind).AddMonths(1);
        decimal baseline = FactionSpending.StaffWagesPerDay(Info, 2m);
        long here = Wf.Employed + Wf.CommuterTotal;
        SetLevel(1.5);
        for (var d = t0; d <= first; d = d.AddDays(1))
            FactionSpending.PayDay(_game, d);
        var line = Info.Money.GetTransactionsByCategory(TransactionCategory.StaffWages).Single();
        Assert.That(-line.Amount, Is.EqualTo((baseline + here * 1m) * (first - t0).Days));
    }

    [Test]
    public void Command_ClampsAndRoundsTheLevel()
    {
        Assert.That(SetLevel(7).Accepted, Is.True);
        Assert.That(Wf.WageLevel, Is.EqualTo(Workforce.MaxWageLevel));
        Assert.That(SetLevel(-2).Accepted, Is.True);
        Assert.That(Wf.WageLevel, Is.EqualTo(Workforce.MinWageLevel));
        Assert.That(SetLevel(1.234).Accepted, Is.True);
        Assert.That(Wf.WageLevel, Is.EqualTo(1.2));
        Assert.That(SetLevel(double.NaN).Accepted, Is.True);
        Assert.That(Wf.WageLevel, Is.EqualTo(1.0));

        var other = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != _player.Id);
        var refused = new CommandTranslator(_game).Translate(_player, other, new SetColonyWageLevelCommand(other.Id, 2));
        Assert.That(refused.Accepted, Is.False);
    }

    [Test]
    public void WorkforceTab_ShowsTheLevelAndStepsWithinRange()
    {
        SetLevel(1.2);
        Assert.That(ColonyWorkforceDisplay.WageLevelText(View, System.Globalization.CultureInfo.InvariantCulture),
            Does.StartWith("Wage level 120% (").And.Contain("2.40"));
        Assert.That(ColonyWorkforceDisplay.StepWageLevel(1.2, 1), Is.EqualTo(1.3));
        Assert.That(ColonyWorkforceDisplay.StepWageLevel(0.0, -1), Is.EqualTo(0.0));
        Assert.That(ColonyWorkforceDisplay.StepWageLevel(3.0, 1), Is.EqualTo(3.0));
    }
}
