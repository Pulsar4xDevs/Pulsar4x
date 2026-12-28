using System;
using System.Globalization;
using Newtonsoft.Json;

namespace GameEngine.Engine.Orders;

/// <summary>
/// Why a unit chose this job: the six factors of its score, and what came second. Written once per decision. The number
/// line for the dev tools and the sentence for the player both come from here, so they cannot disagree.
/// </summary>
public class GoalChoice
{
    /// <summary>The job with its target, e.g. "Refuel at Ceres Depot".</summary>
    public string Job = "";

    /// <summary>Role, orders and personality.</summary>
    public double Base = 1;
    /// <summary>How badly it is needed. Ignores how easy it is.</summary>
    public double Urgency = 1;
    /// <summary>How easy it is right now. Ignores need.</summary>
    public double Convenience = 1;
    /// <summary>How it went lately.</summary>
    public double Memory = 1;
    /// <summary>How often it was wanted and passed over.</summary>
    public double Neglect = 1;
    /// <summary>Above 1 for the job in hand.</summary>
    public double Commitment = 1;

    /// <summary>The job that came second. Empty when there was no other.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string? RunnerUp;
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public double RunnerUpScore;

    [JsonIgnore]
    public double Score => Base * Urgency * Convenience * Memory * Neglect * Commitment;

    /// <summary>For one decision to fill in: the weights keep theirs from one pass to the next.</summary>
    internal GoalChoice Copy() => (GoalChoice)MemberwiseClone();

    /// <summary>A runner-up this near the winner is worth telling the player about.</summary>
    const double CloseShare = 0.8;

    /// <summary>A factor within this share of 1 did not decide anything.</summary>
    const double Quiet = 0.05;

    /// <summary>"Refuel at Ceres Depot 0.45 = base 0.20 × urgency 1.50 × ... | next: Haul 0.35".</summary>
    public string Numbers()
    {
        string F(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);
        string line = $"{Job} {F(Score)} = base {F(Base)} × urgency {F(Urgency)} × ease {F(Convenience)} × memory {F(Memory)}"
            + $" × neglect {F(Neglect)} × commit {F(Commitment)}";
        return string.IsNullOrEmpty(RunnerUp) ? line : line + $" | next: {RunnerUp} {F(RunnerUpScore)}";
    }

    /// <summary>
    /// "Chose Refuel at Ceres Depot over Haul: it is close by." Names the factor furthest from 1. Base is left out: it is
    /// what the unit is like, the same every time, so it explains a choice only when nothing else does.
    /// </summary>
    public string Sentence()
    {
        bool close = !string.IsNullOrEmpty(RunnerUp) && RunnerUpScore >= CloseShare * Score;
        return "Chose " + Job + (close ? " over " + RunnerUp : "") + ": " + Reason() + ".";
    }

    string Reason()
    {
        string reason = "it is this unit's usual work";
        double furthest = Quiet;
        void Weigh(double factor, string high, string low)
        {
            double distance = factor > 0 ? Math.Abs(Math.Log(factor)) : 0;
            if (distance <= furthest)
                return;
            furthest = distance;
            reason = factor > 1 ? high : low;
        }

        Weigh(Urgency, "it is needed soon", "nothing is more pressing");
        Weigh(Convenience, "it is close by", "it is far, but nothing nearer is worth more");
        Weigh(Memory, "it paid off lately", "nothing safer is worth more");
        Weigh(Neglect, "it has waited long enough", "");
        Weigh(Commitment, "it is already under way", "");
        return reason;
    }
}
