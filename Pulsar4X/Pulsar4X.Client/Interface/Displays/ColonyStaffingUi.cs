using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Text and layout decisions for the colony Staffing tab: department-head rows, recruitment candidate rows,
/// section header labels and academy lines. No ImGui.
/// </summary>
public static class ColonyStaffingUi
{
    public const string VacantLabel = "Vacant";
    public const string IndustryHeadLabel = "Industry head";
    public const string MarketHeadLabel = "Market head";

    public const string IndustryHeadRole = "Runs the colony's industry: production and construction.";
    public const string MarketHeadRole = "Runs the colony's market: what it buys and sells.";

    /// <summary>The holder's name, or <see cref="VacantLabel"/> when the seat is empty or the name is unknown.</summary>
    public static string HolderText(int holderId, string? holderName)
        => holderId >= 0 && !string.IsNullOrEmpty(holderName) ? holderName : VacantLabel;

    public static bool IsVacant(int holderId, string? holderName)
        => HolderText(holderId, holderName) == VacantLabel;

    /// <summary>"Seat" for an empty seat, "Replace" when someone holds it. Both open the same chooser.</summary>
    public static string SeatButtonLabel(bool seated) => seated ? "Replace" : "Seat";

    public const string UnseatButtonLabel = "Unseat";

    /// <summary>The roster entry with this id, or null when the seat is empty or the person is not in the roster.</summary>
    public static CommanderSnapshot? FindPerson(int id, IEnumerable<CommanderSnapshot>? commanders)
    {
        if (id < 0 || commanders == null)
            return null;
        foreach (var person in commanders)
        {
            if (person.Id == id)
                return person;
        }
        return null;
    }

    /// <summary>"+10%" or "-2" with the bonus name and filter: "+10% Industry (Mines)".</summary>
    public static string BonusText(CommanderBonusSnapshot bonus)
    {
        string value = bonus.IsPercentage
            ? (bonus.Value * 100).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture) + "%"
            : bonus.Value.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);
        string text = value + " " + bonus.Name;
        if (!string.IsNullOrEmpty(bonus.FilterName))
            text += " (" + bonus.FilterName + ")";
        return text;
    }

    /// <summary>
    /// The hover text for a seat's holder cell: what the seat does, then the holder's skills and bonuses
    /// (from the roster). A vacant seat says how to fill it.
    /// </summary>
    public static string HolderTip(string role, int holderId, CommanderSnapshot? holder)
    {
        var text = new StringBuilder(role);
        if (holderId < 0)
        {
            text.Append("\nThe seat is vacant. Press Seat to pick an unassigned civilian.");
            return text.ToString();
        }
        if (holder == null)
            return text.ToString();
        if (holder.Skills.Count == 0 && holder.Bonuses.Count == 0)
        {
            text.Append("\nNo skills or bonuses.");
            return text.ToString();
        }
        foreach (var skill in holder.Skills)
        {
            text.Append('\n').Append(skill.Name);
            if (!string.IsNullOrEmpty(skill.Line))
                text.Append(": ").Append(skill.Line);
        }
        foreach (var bonus in holder.Bonuses)
            text.Append('\n').Append(BonusText(bonus));
        return text.ToString();
    }

    /// <summary>"3,000 a month" (the month's wage); falls back to "100 a day" from an older server.</summary>
    public static string WageText(CandidateView candidate)
        => candidate.WagePerMonth > 0
            ? candidate.WagePerMonth.ToString("N0", CultureInfo.CurrentCulture) + " a month"
            : candidate.Wage.ToString("N0", CultureInfo.CurrentCulture) + " a day";

    /// <summary>"Physics, up to 3 labs" (one lab is "1 lab"); "None" without a lab category.</summary>
    public static string LabSkillText(CandidateView candidate)
    {
        if (string.IsNullOrEmpty(candidate.LabCategory))
            return "None";
        string labs = candidate.MaxLabs == 1 ? "1 lab" : candidate.MaxLabs.ToString(CultureInfo.InvariantCulture) + " labs";
        return candidate.LabCategory + ", up to " + labs;
    }

    /// <summary>"Ada Lin (34)": name and age.</summary>
    public static string CandidateNameText(CandidateView candidate)
        => candidate.Name + " (" + candidate.Age.ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>"From Luna Concord. Fee 250,000 cr, paid once to them." for a foreign candidate; "" for our own.</summary>
    public static string ForeignText(CandidateView candidate)
        => !candidate.Foreign ? ""
            : "From " + candidate.HomeFaction + ". Fee " + candidate.Fee.ToString("N0", CultureInfo.CurrentCulture) + " cr, paid once to them.";

    static string Count(int count, string one, string many)
        => count.ToString("N0", CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);

    /// <summary>Header for the Recruitment section with a short summary; the ### id keeps its open state stable.</summary>
    public static string RecruitmentHeader(RecruitmentView? view)
    {
        string summary = view == null ? "unavailable"
            : view.Candidates.Count == 0 ? "no candidates"
            : Count(view.Candidates.Count, "candidate", "candidates");
        return "Recruitment (" + summary + ")###staffing-recruitment";
    }

    public static string AcademyHeader(NavalAcademyView? view)
    {
        string summary = view == null || view.Academies.Count == 0 ? "none"
            : Count(view.Academies.Count, "academy", "academies");
        return "Naval Academy (" + summary + ")###staffing-academy";
    }

    public static string CrewMarketHeader(CrewMarketView? view)
    {
        string summary = view == null ? "none here"
            : view.Offers.Count == 0 ? "no offers"
            : Count(view.Offers.Count, "offer", "offers");
        return "Crew market (" + summary + ")###staffing-crew-market";
    }

    public static string CrewPoolText(long crewPool)
        => crewPool.ToString("N0", CultureInfo.InvariantCulture) + " trained crew";

    /// <summary>"Academy 1": its seats, course length and mean cap on one line.</summary>
    public static string AcademySummary(NavalAcademyClassView row)
        => row.SeatsInUse.ToString(CultureInfo.InvariantCulture) + " of " + row.ClassSize.ToString(CultureInfo.InvariantCulture)
            + " seats in use · " + row.TrainingPeriodMonths.ToString(CultureInfo.InvariantCulture) + " months · mean cap "
            + row.MeanCap.ToString(CultureInfo.InvariantCulture);

    /// <summary>"5 recruits, finishing 1 Mar 2027" (the date is passed in already formatted).</summary>
    public static string ClassCohortText(int count, string date)
        => Count(count, "recruit", "recruits") + ", finishing " + date;

    public static string CommandCohortText(string who, string date)
        => "Command course for " + who + ", finishing " + date;
}
