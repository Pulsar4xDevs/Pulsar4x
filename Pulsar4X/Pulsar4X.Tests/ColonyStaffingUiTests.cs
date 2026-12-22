using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Text and layout decisions for the colony Staffing tab. No ImGui and no game.</summary>
[TestFixture]
public class ColonyStaffingUiTests
{
    static CommanderSnapshot Person(int id, string name)
        => new(id, name, CommanderKind.Civilian, true, 0, 0, default);

    static CandidateView Candidate(string name = "Ada Lin", int age = 34, string lab = "Physics", int maxLabs = 3, int wage = 100, int wagePerMonth = 3000)
        => new(7, name, age, 1, "Earth", wage, lab, maxLabs) { WagePerMonth = wagePerMonth };

    [Test]
    public void HolderText_IsVacant_UnlessTheSeatHasANamedHolder()
    {
        Assert.That(ColonyStaffingUi.HolderText(-1, null), Is.EqualTo("Vacant"));
        Assert.That(ColonyStaffingUi.HolderText(-1, "Lee"), Is.EqualTo(ColonyStaffingUi.VacantLabel));
        Assert.That(ColonyStaffingUi.HolderText(4, ""), Is.EqualTo(ColonyStaffingUi.VacantLabel));
        Assert.That(ColonyStaffingUi.HolderText(4, "Lee"), Is.EqualTo("Lee"));
        Assert.That(ColonyStaffingUi.IsVacant(-1, null), Is.True);
        Assert.That(ColonyStaffingUi.IsVacant(4, "Lee"), Is.False);
    }

    [Test]
    public void SeatButton_SaysSeatWhenEmpty_AndReplaceWhenHeld()
    {
        Assert.That(ColonyStaffingUi.SeatButtonLabel(false), Is.EqualTo("Seat"));
        Assert.That(ColonyStaffingUi.SeatButtonLabel(true), Is.EqualTo("Replace"));
        Assert.That(ColonyStaffingUi.UnseatButtonLabel, Is.EqualTo("Unseat"));
    }

    [Test]
    public void FindPerson_ReturnsTheRosterEntry_OrNullForAnEmptySeat()
    {
        var roster = new[] { Person(1, "Ann"), Person(2, "Bo") };
        Assert.That(ColonyStaffingUi.FindPerson(2, roster)?.Name, Is.EqualTo("Bo"));
        Assert.That(ColonyStaffingUi.FindPerson(-1, roster), Is.Null);
        Assert.That(ColonyStaffingUi.FindPerson(9, roster), Is.Null);
        Assert.That(ColonyStaffingUi.FindPerson(1, null), Is.Null);
    }

    [Test]
    public void BonusText_SignsTheValue_AndNamesTheFilter()
    {
        Assert.That(ColonyStaffingUi.BonusText(new CommanderBonusSnapshot("Industry", 0.1, true, "Mines")),
            Is.EqualTo("+10% Industry (Mines)"));
        Assert.That(ColonyStaffingUi.BonusText(new CommanderBonusSnapshot("Trade", -2, false, null)),
            Is.EqualTo("-2 Trade"));
    }

    [Test]
    public void HolderTip_StartsWithTheRole_ThenSkillsAndBonuses()
    {
        string vacant = ColonyStaffingUi.HolderTip(ColonyStaffingUi.IndustryHeadRole, -1, null);
        Assert.That(vacant, Does.StartWith(ColonyStaffingUi.IndustryHeadRole));
        Assert.That(vacant, Does.Contain("vacant").And.Contain("Seat"));

        var plain = Person(3, "Cy");
        Assert.That(ColonyStaffingUi.HolderTip(ColonyStaffingUi.MarketHeadRole, 3, plain),
            Is.EqualTo(ColonyStaffingUi.MarketHeadRole + "\nNo skills or bonuses."));

        var skilled = plain with
        {
            Skills = new[] { new CommanderSkillSnapshot("Logistics", "Moves goods well.") },
            Bonuses = new[] { new CommanderBonusSnapshot("Trade", 0.05, true, null) },
        };
        Assert.That(ColonyStaffingUi.HolderTip(ColonyStaffingUi.MarketHeadRole, 3, skilled),
            Is.EqualTo(ColonyStaffingUi.MarketHeadRole + "\nLogistics: Moves goods well.\n+5% Trade"));

        // A holder missing from the roster still gets the role line.
        Assert.That(ColonyStaffingUi.HolderTip(ColonyStaffingUi.MarketHeadRole, 3, null), Is.EqualTo(ColonyStaffingUi.MarketHeadRole));
    }

    [Test]
    public void CandidateRow_NameAgeLabSkillAndWage()
    {
        var candidate = Candidate();
        Assert.That(ColonyStaffingUi.CandidateNameText(candidate), Is.EqualTo("Ada Lin (34)"));
        Assert.That(ColonyStaffingUi.LabSkillText(candidate), Is.EqualTo("Physics, up to 3 labs"));
        Assert.That(ColonyStaffingUi.LabSkillText(Candidate(maxLabs: 1)), Is.EqualTo("Physics, up to 1 lab"));
        Assert.That(ColonyStaffingUi.LabSkillText(Candidate(lab: "")), Is.EqualTo("None"));
        Assert.That(ColonyStaffingUi.WageText(candidate), Does.EndWith(" a month"));
        Assert.That(ColonyStaffingUi.WageText(Candidate(wagePerMonth: 0)), Does.EndWith(" a day"));
    }

    [Test]
    public void SectionHeaders_CountTheirContents_AndKeepAStableId()
    {
        var none = new RecruitmentView(Array.Empty<CandidateView>(), null, Array.Empty<CandidateView>());
        var one = none with { Candidates = new[] { Candidate() } };
        Assert.That(ColonyStaffingUi.RecruitmentHeader(null), Is.EqualTo("Recruitment (unavailable)###staffing-recruitment"));
        Assert.That(ColonyStaffingUi.RecruitmentHeader(none), Is.EqualTo("Recruitment (no candidates)###staffing-recruitment"));
        Assert.That(ColonyStaffingUi.RecruitmentHeader(one), Is.EqualTo("Recruitment (1 candidate)###staffing-recruitment"));

        var row = new NavalAcademyClassView(1, 20, 6, 12, 3, Array.Empty<AcademyCohortView>());
        Assert.That(ColonyStaffingUi.AcademyHeader(null), Does.StartWith("Naval Academy (none)###"));
        Assert.That(ColonyStaffingUi.AcademyHeader(new NavalAcademyView(new[] { row, row }, 0, 1000)),
            Is.EqualTo("Naval Academy (2 academies)###staffing-academy"));

        var offer = new CrewOfferView(2, "Luna", 1, "Luna", 1, "Human", 10, 300m, "");
        Assert.That(ColonyStaffingUi.CrewMarketHeader(null), Does.StartWith("Crew market (none here)###"));
        Assert.That(ColonyStaffingUi.CrewMarketHeader(new CrewMarketView()), Does.StartWith("Crew market (no offers)###"));
        Assert.That(ColonyStaffingUi.CrewMarketHeader(new CrewMarketView { Offers = new[] { offer, offer, offer } }),
            Is.EqualTo("Crew market (3 offers)###staffing-crew-market"));
    }

    [Test]
    public void AcademyLines_SummariseSeatsAndCohorts()
    {
        var row = new NavalAcademyClassView(1, 20, 6, 12, 3, Array.Empty<AcademyCohortView>());
        Assert.That(ColonyStaffingUi.AcademySummary(row), Is.EqualTo("12 of 20 seats in use · 6 months · mean cap 3"));
        Assert.That(ColonyStaffingUi.ClassCohortText(1, "1 Mar 2027"), Is.EqualTo("1 recruit, finishing 1 Mar 2027"));
        Assert.That(ColonyStaffingUi.ClassCohortText(5, "1 Mar 2027"), Is.EqualTo("5 recruits, finishing 1 Mar 2027"));
        Assert.That(ColonyStaffingUi.CommandCohortText("Captain Vo", "1 Mar 2027"),
            Is.EqualTo("Command course for Captain Vo, finishing 1 Mar 2027"));
        Assert.That(ColonyStaffingUi.CrewPoolText(1234), Is.EqualTo("1,234 trained crew"));
    }
}
