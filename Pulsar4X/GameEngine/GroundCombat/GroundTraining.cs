using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.People;

namespace Pulsar4X.GroundCombat;

public struct GroundTrainingBaseRow
{
    public int ComponentId;
    public int TrainingPlaces;
    public int CourseMonths;
}

/// <summary>
/// A colony's Ground Training Bases, its active trainees, and its ready pool of trained soldiers.
/// Civilians enter a 1-month course up to the pool target (defaulting to total base capacity) so the base
/// never silently drains a colony's civilian workforce.
/// </summary>
public class GroundTrainingDB : BaseDataBlob
{
    [JsonProperty] public List<GroundTrainingBaseRow> Bases { get; internal set; } = new();
    [JsonProperty] public int TrainedSoldiers { get; internal set; }
    [JsonProperty] public int InTraining { get; internal set; }
    [JsonProperty] public double TrainingProgress { get; internal set; }
    /// <summary>Optional cap on TrainedSoldiers + InTraining; null defaults to total HousingCapacity across Bases.</summary>
    [JsonProperty] public int? TargetPool { get; internal set; }

    [JsonIgnore] public int HousingCapacity => Bases.Sum(b => Math.Max(0, b.TrainingPlaces));
    [JsonIgnore] public int EffectiveTargetPool => Math.Max(0, TargetPool ?? HousingCapacity);

    public GroundTrainingDB() { }

    public GroundTrainingDB(GroundTrainingDB db)
    {
        Bases = new List<GroundTrainingBaseRow>(db.Bases);
        TrainedSoldiers = db.TrainedSoldiers;
        InTraining = db.InTraining;
        TrainingProgress = db.TrainingProgress;
        TargetPool = db.TargetPool;
    }

    public override object Clone() => new GroundTrainingDB(this);
}

public class GroundTrainingBaseAtb : IComponentDesignAttribute
{
    public const int DefaultTrainingPlaces = 200;
    public const int DefaultCourseMonths = 1;

    public int TrainingPlaces { get; internal set; } = DefaultTrainingPlaces;
    public int CourseMonths { get; internal set; } = DefaultCourseMonths;

    [JsonConstructor]
    private GroundTrainingBaseAtb() { }

    public GroundTrainingBaseAtb(double trainingPlaces, double courseMonths)
    {
        TrainingPlaces = Math.Max(1, (int)Math.Round(trainingPlaces));
        CourseMonths = Math.Max(1, (int)Math.Round(courseMonths));
    }

    public GroundTrainingBaseAtb(int trainingPlaces, int courseMonths = DefaultCourseMonths)
    {
        TrainingPlaces = Math.Max(1, trainingPlaces);
        CourseMonths = Math.Max(1, courseMonths);
    }

    public GroundTrainingBaseAtb(GroundTrainingBaseAtb db)
    {
        TrainingPlaces = db.TrainingPlaces;
        CourseMonths = db.CourseMonths;
    }

    public string AtbName() => "Ground Training Base";

    public string AtbDescription()
        => $"Training & Housing Places: {TrainingPlaces:N0}\nCourse Length: {CourseMonths} month{(CourseMonths == 1 ? "" : "s")}";

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.TryGetDataBlob<GroundTrainingDB>(out var db))
        {
            db = new GroundTrainingDB();
            parentEntity.SetDataBlob(db);
        }
        db.Bases.Add(new GroundTrainingBaseRow
        {
            ComponentId = componentInstance.ID,
            TrainingPlaces = TrainingPlaces,
            CourseMonths = CourseMonths,
        });
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.TryGetDataBlob<GroundTrainingDB>(out var db))
            return;

        for (int i = 0; i < db.Bases.Count; i++)
        {
            if (db.Bases[i].ComponentId != componentInstance.ID)
                continue;
            db.Bases.RemoveAt(i);
            break;
        }

        int newCap = db.HousingCapacity;
        if (db.InTraining > newCap)
        {
            int overflow = db.InTraining - newCap;
            db.InTraining = newCap;
            GroundTraining.ReturnPeopleToColony(parentEntity, overflow);
        }

        if (db.Bases.Count == 0 && db.TrainedSoldiers <= 0 && db.InTraining <= 0)
            parentEntity.RemoveDataBlob<GroundTrainingDB>();
    }
}

public static class GroundTraining
{
    public const double DaysPerCourseMonth = 30.0;

    public static int HousingCapacity(Entity? colony)
        => colony != null && colony.IsValid && colony.TryGetDataBlob<GroundTrainingDB>(out var db) ? db.HousingCapacity : 0;

    public static bool HasBase(Entity? colony) => HousingCapacity(colony) > 0;

    public static int TrainedSoldiers(Entity? colony)
        => colony != null && colony.IsValid && colony.TryGetDataBlob<GroundTrainingDB>(out var db) ? db.TrainedSoldiers : 0;

    /// <summary>The trained soldiers that an army can be raised from now: not those who are fighting inside the colony (<see cref="ColonyAssaults"/>).</summary>
    public static int ReadySoldiers(Entity? colony) => Math.Max(0, TrainedSoldiers(colony) - ColonyAssaults.BarracksInFight(colony));

    public static int InTraining(Entity? colony)
        => colony != null && colony.IsValid && colony.TryGetDataBlob<GroundTrainingDB>(out var db) ? db.InTraining : 0;

    /// <summary>Scenario colonies that start with a Ground Training Base begin with their trained pool filled to capacity.</summary>
    public static void FillStartingPool(Entity colony)
    {
        if (!colony.IsValid || !colony.TryGetDataBlob<GroundTrainingDB>(out var db))
            return;
        int cap = db.HousingCapacity;
        if (cap > 0 && db.TrainedSoldiers == 0)
            db.TrainedSoldiers = cap;
    }

    public static void SetTargetPool(Entity colony, int? target)
    {
        if (colony.IsValid && colony.TryGetDataBlob<GroundTrainingDB>(out var db))
            db.TargetPool = target.HasValue ? Math.Max(0, target.Value) : null;
    }

    internal static void ReturnPeopleToColony(Entity colony, int count)
    {
        if (count <= 0 || !colony.IsValid || !colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            return;
        int speciesId = info.Population.Count > 0
            ? info.Population.OrderByDescending(kv => kv.Value).First().Key
            : (colony.Manager?.Game.Factions.TryGetValue(colony.FactionOwnerID, out var f) == true
                && f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var fi) && fi.Species.Count > 0
                ? fi.Species[0].Id : -1);
        if (speciesId >= 0)
            NavalAcademyCourse.ReturnPeople(colony, count, speciesId);
    }

    internal static void TakeTrained(Entity colony, int count)
    {
        if (count <= 0 || !colony.TryGetDataBlob<GroundTrainingDB>(out var db))
            return;
        db.TrainedSoldiers = Math.Max(0, db.TrainedSoldiers - count);
    }

    internal static void AddTrained(Entity colony, int count)
    {
        if (count <= 0 || !colony.IsValid)
            return;
        if (!colony.TryGetDataBlob<GroundTrainingDB>(out var db))
        {
            db = new GroundTrainingDB();
            colony.SetDataBlob(db);
        }
        db.TrainedSoldiers += count;
    }

    /// <summary>The colony has a new owner, whom nobody in its barracks serves: whoever is left there or in training is a civilian again.</summary>
    internal static void SendHome(Entity colony)
    {
        if (!colony.TryGetDataBlob<GroundTrainingDB>(out var db))
            return;
        ReturnPeopleToColony(colony, db.TrainedSoldiers + db.InTraining);
        (db.TrainedSoldiers, db.InTraining, db.TrainingProgress, db.TargetPool) = (0, 0, 0, null);
    }

    /// <summary>
    /// The share of its full rate a base trains at: its power tier's supply x its staff tier's share x the colony's output factor
    /// (mood and occupation), as the colony's industry, mines and labs work.
    /// </summary>
    internal static double Efficiency(Entity colony, GroundTrainingBaseRow row)
    {
        double output = ColonyNeeds.OutputFactor(colony);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) || !instances.TryGetComponentsByAttribute<GroundTrainingBaseAtb>(out var bases)
            || bases.Find(b => b.ID == row.ComponentId) is not { } installed)
            return output;
        var design = installed.Design;
        double power = design.TryGetAttribute<PowerConsumerAtb>(out var consumer) && consumer.Draw_kW > 0
            ? ColonyPowerProcessor.Satisfaction(colony, consumer.Tier) : 1;
        double staff = design.CrewReq > 0 ? Workforce.Share(colony, Workforce.TierOf(design)) : 1;
        return power * staff * output;
    }

    /// <summary>Daily training tick:graduates active trainees into the trained pool and enrolls unemployed civilians up to target.</summary>
    public static void RunDays(Entity colony, int days)
    {
        if (days <= 0 || !colony.IsValid || !colony.TryGetDataBlob<GroundTrainingDB>(out var db))
            return;
        int capacity = db.HousingCapacity;
        if (capacity <= 0)
            return;

        // 1. Graduate active trainees at the combined throughput of all bases on the colony.
        if (db.InTraining > 0)
        {
            double ratePerDay = 0;
            foreach (var b in db.Bases)
                ratePerDay += Math.Max(0, b.TrainingPlaces) / (Math.Max(1, b.CourseMonths) * DaysPerCourseMonth) * Efficiency(colony, b);
            db.TrainingProgress += ratePerDay * days;
            int grads = Math.Min(db.InTraining, (int)Math.Floor(db.TrainingProgress));
            if (grads > 0)
            {
                db.TrainingProgress -= grads;
                db.InTraining -= grads;
                db.TrainedSoldiers += grads;
            }
            if (db.InTraining == 0)
                db.TrainingProgress = 0;
        }

        // 2. Enroll unemployed civilians up to the colony's target pool and training seat capacity.
        int target = db.EffectiveTargetPool;
        int roomForTarget = target - (db.TrainedSoldiers + db.InTraining);
        int freeSeats = capacity - db.InTraining;
        int want = Math.Min(roomForTarget, freeSeats);
        if (want > 0 && colony.TryGetDataBlob<ColonyInfoDB>(out var info))
        {
            long civilians = Workforce.Civilians(colony);
            int enroll = (int)Math.Min(want, Math.Max(0, civilians));
            if (enroll > 0)
            {
                NavalAcademyCourse.TakePeople(info, enroll);
                db.InTraining += enroll;
            }
        }
    }
}
