using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Technology;

public class ResearcherDB : BaseDataBlob
{
    /// <summary>
    /// The amount of points per day the researcher outputs
    /// </summary>
    public ModifiableValue<int> PointsPerDay { get; internal set; } = new (0);

    /// <summary>
    /// key = category Id
    /// value = percentage bonus to the category (0-1 range IE: 0.1 is a 10 percent bonus)
    /// </summary>
    public Dictionary<string, double> BonusCategories { get; internal set; } = new ();

    /// <summary>
    /// The *base* cost per day to operate the researcher
    /// </summary>
    public ModifiableValue<decimal> CostPerDay { get; internal set; } = new(0);

    /// <summary>
    /// Represents the funding level for the researcher. A value from 0-5.
    /// 0 = no funding, multipies the research point output by 0, multiplies the cost per day by 0
    /// 1 = standard funding, multiplies the research point output by 1, multiplies the cost per day by 1
    /// 2 = enhanced funding, multpilies the research point output by 2, multiplies the cost per day by 3
    /// 3 = gung-ho funding, multiplies the research point output by 3, multiplies the cost per day by 7
    /// 4 = full speed ahead, multiplies the research point output by 4, multiplies the cost per day by 13
    /// 5 = spared no expense, multiplies the research point output by 5, multiplies the cost by day by 22
    /// </summary>
    public byte FundingLevel { get; set; } = 1;

    public string FundingPointModifierId { get; internal set; } = "";

    public string FundingCostModifierId { get; internal set; } = "";

    /// <summary>
    /// The entity Id of the scientist assigned to the researcher
    /// </summary>
    public int ScientistId { get; internal set; } = -1;

    /// <summary>
    /// The entity Id of the location the lab is at
    /// </summary>
    public int LocationId { get; internal set; } = -1;

    /// <summary>
    /// The Id of the tech this researcher is researching
    /// </summary>
    public ReorderableSafeQueue<string> TechQueue { get; private set; } = new ();

    /// <summary>
    /// Fractional research points left after this lab's last working day, added to the next day it works.
    /// Missing in an old save is 0.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.IgnoreAndPopulate)]
    public double ResearchPointCarry { get; internal set; }

    /// <summary>
    /// The percentage bonuses (lab specialty, scientist) that match the tech at the head of the queue, keyed by the
    /// name shown in the research window; value 0.1 is +10%. They multiply the day's points as doubles in
    /// <see cref="ResearchProcessor.DoResearch(Pulsar4X.Engine.Entity)"/>, so a small bonus is not rounded away
    /// at low funding. Set by <see cref="ResearchProcessor.RefreshPointModifiers"/>. Missing in an old save is none.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.IgnoreAndPopulate)]
    public Dictionary<string, double> PointBonuses { get; internal set; } = new ();

    /// <summary>The product of 1 + each of <see cref="PointBonuses"/>: 1.21 for a matching lab and scientist.</summary>
    public double PointBonusMultiplier()
    {
        double multiplier = 1;
        foreach (var bonus in PointBonuses.Values)
            multiplier *= 1 + bonus;
        return multiplier;
    }

    /// <summary>
    /// Needed for the UI
    /// </summary>
    public IConstructableDesign Design { get; internal set; }

    public ResearcherDB(IConstructableDesign design)
    {
        Design = design;
    }
}