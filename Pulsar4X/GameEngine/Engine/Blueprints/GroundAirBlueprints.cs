namespace Pulsar4X.Blueprints
{
    /// <summary>What holds an aircraft up. See docs/design/ground-combat-air.md.</summary>
    public enum GroundLiftKind
    {
        None,
        /// <summary>Need air and speed.</summary>
        Wings,
        /// <summary>Need air too, and denser air than wings do.</summary>
        Rotors,
        /// <summary>Push against nothing but their own exhaust, so they fly anywhere.</summary>
        Thrusters,
    }

    /// <summary>
    /// Air groups (<see cref="Pulsar4X.GroundCombat.AirfieldDB"/>): when they fly, how they attack, and what guns and missiles on the ground
    /// do about it. How far and with what an aircraft flies is <see cref="Pulsar4X.GroundCombat.GroundFlight"/>.
    /// </summary>
    public class GroundAirRulesBlueprint
    {
        /// <summary>The cargo good that aircraft fly on.</summary>
        public string FuelGood { get; set; } = "";
        /// <summary>Share of a full tank that is kept back.</summary>
        public double ReserveShare { get; set; }
        /// <summary>One that cannot lift this share of its munitions does not fly; in low gravity it lifts at most so many loads.</summary>
        public double LeastLoad { get; set; }
        public double MostLoads { get; set; }
        /// <summary>Guns and racks that an aircraft can have.</summary>
        public int MostWeapons { get; set; }

        /// <summary>Loads of fuel and munitions that a base keeps for each group.</summary>
        public int StoredSorties { get; set; }
        /// <summary>From one clash until a group is rearmed, refuelled and put right.</summary>
        public double HoursToRearm { get; set; }
        /// <summary>Between landing and taking off again on the day of a clash.</summary>
        public double TurnaroundMinutes { get; set; }
        public int MostSortiesPerClash { get; set; }

        /// <summary>The first sortie of a clash is over the battlefield in this beat.</summary>
        public int ArrivesAtBeat { get; set; }
        /// <summary>Beats that a sortie waits near by for somebody to call it in.</summary>
        public int StationBeats { get; set; }

        /// <summary>The run in to the target, over the ground, and how high it begins.</summary>
        public double RunM { get; set; }
        public double HeightM { get; set; }
        /// <summary>How steeply it dives at the target.</summary>
        public double DiveDeg { get; set; }
        /// <summary>How far from the target it fires its guns and turns away.</summary>
        public double AttackRangeM { get; set; }
        /// <summary>From the call to the attack: a target that moves is not where it was by then.</summary>
        public double CallLagS { get; set; }
        /// <summary>A bomb with a blast of at least this much TNT leaves a crater.</summary>
        public double CraterFromKg { get; set; }

        /// <summary>From how far plain eyes on the ground see an aircraft that shows as much as a person.</summary>
        public double SpotRangeM { get; set; }
        /// <summary>At this speed of an aircraft a gun hits half as often as if it stood still.</summary>
        public double TrackingMs { get; set; }
        /// <summary>Chance that a sortie breaks off when all of it are shot down, in proportion for fewer. On top of what the fire itself does (<see cref="GroundComponentBlueprint.AirDeterrence"/>).</summary>
        public double BreakOffPerLoss { get; set; }
    }
}
