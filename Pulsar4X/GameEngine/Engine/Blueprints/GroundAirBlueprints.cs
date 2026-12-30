using System.Collections.Generic;
using Pulsar4X.Api;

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
        /// <summary>Fans in ducts that tilt, on both sides of the body: they blow down to hover and back to fly ahead. They need air.</summary>
        FanPods,
        /// <summary>Wings on the back of the body that beat. They need air, but no speed.</summary>
        FlappingWings,
    }

    /// <summary>What an engine pushes a winged aircraft with, or a vehicle that floats or hovers.</summary>
    public enum GroundPropulsionKind
    {
        None,
        Propeller,
        JetExhaust,
        /// <summary>Fans in ducts at the stern of a hovercraft.</summary>
        ThrustFan,
        /// <summary>Waterjets, floats and a trim vane: with them a vehicle on wheels or tracks swims.</summary>
        SwimDrive,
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

        /// <summary>By <see cref="GroundAirBand"/>, the lowest first. Those that attack the ground come in at the lowest.</summary>
        public List<GroundAirBandBlueprint> Bands { get; set; } = new();
        /// <summary>Where fighters and scouts circle, unless their aircraft cannot get so high (<see cref="GroundComponentBlueprint.Ceiling"/>).</summary>
        public GroundAirBand FighterBand { get; set; } = GroundAirBand.High;
        public GroundAirBand ReconBand { get; set; } = GroundAirBand.Medium;
        /// <summary>Beats that they stay over the battlefield, the radius of their circle round the objective, and how far round it they get in a beat.</summary>
        public int LoiterBeats { get; set; }
        public double LoiterM { get; set; }
        public double LoiterTurnDeg { get; set; }
        /// <summary>Fighters circle so far on their own side of the objective.</summary>
        public double PatrolBackM { get; set; }
        /// <summary>Of the rounds that a gun gets off at a run in, and of the fear of it, so much at one that circles: it keeps its distance where it can.</summary>
        public double LoiterFireShare { get; set; }
        /// <summary>A faster aircraft hits a slower one more often, and is hit less often, by as much as it is faster, but no more than this many times.</summary>
        public double MostSpeedAdvantage { get; set; } = 1;

        /// <summary>The run in to the target, over the ground.</summary>
        public double RunM { get; set; }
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

    /// <summary>A layer of the air over a battlefield.</summary>
    public class GroundAirBandBlueprint
    {
        /// <summary>Over the ground.</summary>
        public double HeightM { get; set; }
        /// <summary>The chance in each beat that a fighter over the battlefield meets an enemy aircraft that flies there: least near the ground, which hides it.</summary>
        public double InterceptChance { get; set; }
    }
}
