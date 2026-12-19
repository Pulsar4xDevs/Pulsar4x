using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A missile payload, made by one of the <c>missile-warhead-*</c> templates through <c>AtbConstrArgs</c>. The numbers
    /// are read once at launch into a <see cref="MissileWarheadSpec"/>; the payload itself does nothing when installed.
    /// The trigger arrives as an int because template formulas give numbers. It is the warhead's own fuze, used only when
    /// the missile's electronics suite sets none (a design from before the fuze moved there); see
    /// <see cref="ElectronicsSuite.Trigger"/>.
    /// </summary>
    public abstract class OrdnancePayloadAtb : IComponentDesignAttribute
    {
        [JsonProperty] public TriggerTypes Trigger { get; private set; }

        /// <summary>Total mass of the payload, kg.</summary>
        [JsonProperty] public double Mass { get; private set; }

        protected OrdnancePayloadAtb(TriggerTypes trigger, double totalMass)
        {
            Trigger = trigger;
            Mass = totalMass;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public string AtbName()
        {
            return "Ordnance Payload";
        }

        public string AtbDescription()
        {
            return "";
        }
    }

    /// <summary>
    /// High explosive in a case that breaks into round steel fragments (BBs): each a sphere of
    /// <see cref="FragmentMass"/> (see <see cref="MissileImpactBuilder.FragmentRadius_m"/>).
    /// </summary>
    public class OrdnanceExplosivePayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the explosive, kg. Saved under its old name.</summary>
        [JsonProperty("ExposiveTnTEQMass")]
        public double TntEquivalentMass { get; private set; }

        /// <summary>Mass of one fragment, a steel ball, kg.</summary>
        [JsonProperty("FragMass")]
        public double FragmentMass { get; private set; }

        [JsonProperty("FragCount")]
        public double FragmentCount { get; private set; }

        /// <summary>Full apex angle of the fragment cone, degrees.</summary>
        [JsonProperty("FragCone")]
        public double FragmentConeAngle { get; private set; }

        /// <summary>Proximity fuze range of this warhead, m, on a design from before the fuze moved to the electronics suite. Zero (new designs, or older still): <see cref="MissileGuidanceDB.DefaultProximityRadius_m"/>.</summary>
        [JsonProperty] public double ProximityStandoff_m { get; private set; }

        [JsonConstructor]
        OrdnanceExplosivePayload() : base(TriggerTypes.Contact, 0)
        {
        }

        public OrdnanceExplosivePayload(int trigger, double totalMass, double tntEqMass, double fragMass, double fragCount, double fragCone)
            : base((TriggerTypes)trigger, totalMass)
        {
            TntEquivalentMass = tntEqMass;
            FragmentMass = fragMass;
            FragmentCount = fragCount;
            FragmentConeAngle = fragCone;
        }

        public OrdnanceExplosivePayload(int trigger, double totalMass, double tntEqMass, double fragMass, double fragCount, double fragCone, double proximityStandoff_m)
            : this(trigger, totalMass, tntEqMass, fragMass, fragCount, fragCone)
        {
            ProximityStandoff_m = proximityStandoff_m;
        }
    }

    /// <summary>A shaped charge: explosive behind a metal liner, a cone (HEAT jet) or a dish (EFP slug). Liner sizes are in millimetres, as in the template.</summary>
    public class OrdnanceShapedPayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the explosive, kg.</summary>
        public double TntEquivalentMass { get; private set; }

        public double LinerRadius_mm { get; private set; }

        /// <summary>Height of the liner cone, mm.</summary>
        public double LinerDepth_mm { get; private set; }

        public double LinerThickness_mm { get; private set; }

        /// <summary>Proximity fuze range of this warhead, m, on a design from before the fuze moved to the electronics suite. Zero (new designs, or older still): <see cref="MissileGuidanceDB.DefaultProximityRadius_m"/>.</summary>
        [JsonProperty] public double ProximityStandoff_m { get; private set; }

        /// <summary>Cone for a design or mod from before the option existed.</summary>
        [JsonProperty] public LinerShapes LinerShape { get; private set; } = LinerShapes.Cone;

        [JsonConstructor]
        OrdnanceShapedPayload() : base(TriggerTypes.Contact, 0)
        {
        }

        public OrdnanceShapedPayload(int trigger, double totalMass, double tntEqMass, double linerRadius, double linerDepth, double linerThickness)
            : base((TriggerTypes)trigger, totalMass)
        {
            TntEquivalentMass = tntEqMass;
            LinerRadius_mm = linerRadius;
            LinerDepth_mm = linerDepth;
            LinerThickness_mm = linerThickness;
        }

        public OrdnanceShapedPayload(int trigger, double totalMass, double tntEqMass, double linerRadius, double linerDepth, double linerThickness,
            double proximityStandoff_m, int linerShape)
            : this(trigger, totalMass, tntEqMass, linerRadius, linerDepth, linerThickness)
        {
            ProximityStandoff_m = proximityStandoff_m;
            LinerShape = (LinerShapes)linerShape;
        }
    }

    /// <summary>
    /// Armour-piercing high explosive: a hard penetrator carrying a small filler. On contact the penetrator strikes at
    /// the closing speed; <see cref="FuzeDelay_ms"/> later the filler goes off wherever the penetrator then is (inside the
    /// hull if it got through) and the case breaks into <see cref="FragmentCount"/> fragments thrown out all round.
    /// Fuzed by the Depth trigger: contact, then the delay. Sizes as in the template (radius in mm, delay in ms).
    /// </summary>
    public class OrdnanceApHePayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the filler, kg.</summary>
        [JsonProperty] public double TntEquivalentMass { get; private set; }

        /// <summary>Mass of the penetrator (its case, fragments included), kg.</summary>
        [JsonProperty] public double PenetratorMass { get; private set; }

        [JsonProperty] public double PenetratorRadius_mm { get; private set; }

        /// <summary>Time from the penetrator meeting the hull to the burst, ms.</summary>
        [JsonProperty] public double FuzeDelay_ms { get; private set; }

        /// <summary>Fragments the case breaks into at the burst. Their total mass is at most <see cref="PenetratorMass"/>.</summary>
        [JsonProperty] public int FragmentCount { get; private set; }

        /// <summary>Mass of one fragment, kg.</summary>
        [JsonProperty] public double FragmentMass { get; private set; }

        [JsonConstructor]
        OrdnanceApHePayload() : base(TriggerTypes.Depth, 0)
        {
        }

        public OrdnanceApHePayload(int trigger, double totalMass, double penetratorMass, double penetratorRadius_mm, double tntEqMass,
            double fuzeDelay_ms, int fragmentCount, double fragmentMass)
            : base((TriggerTypes)trigger, totalMass)
        {
            PenetratorMass = penetratorMass;
            PenetratorRadius_mm = penetratorRadius_mm;
            TntEquivalentMass = tntEqMass;
            FuzeDelay_ms = fuzeDelay_ms;
            FragmentCount = fragmentCount;
            FragmentMass = fragmentMass;
        }
    }

    /// <summary>
    /// High explosive squash head: plastic explosive that spreads over a pad of <see cref="PadRadius_mm"/> on the hull
    /// and goes off there. Part of the energy enters the plate as a shock that throws spall off its inner face, so it hurts
    /// what is behind armour it does not pierce. Contact trigger only.
    /// </summary>
    public class OrdnanceHeshPayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the plastic explosive, kg.</summary>
        [JsonProperty] public double TntEquivalentMass { get; private set; }

        [JsonProperty] public double PadRadius_mm { get; private set; }

        [JsonConstructor]
        OrdnanceHeshPayload() : base(TriggerTypes.Contact, 0)
        {
        }

        public OrdnanceHeshPayload(int trigger, double totalMass, double tntEqMass, double padRadius_mm)
            : base((TriggerTypes)trigger, totalMass)
        {
            TntEquivalentMass = tntEqMass;
            PadRadius_mm = padRadius_mm;
        }
    }

    /// <summary>A laser warhead built from a ship laser design. Not delivered: a launched missile carries it as no warhead.
    /// The bomb-pumped laser is <see cref="OrdnanceBombPumpedLaserPayload"/>.</summary>
    public class OrdnanceLaserPayload : OrdnancePayloadAtb
    {
        /// <summary>Id of the laser's component design.</summary>
        public string DesignId { get; private set; }

        public OrdnanceLaserPayload(int trigger, double totalMass, string designId)
            : base((TriggerTypes)trigger, totalMass)
        {
            DesignId = designId;
        }
    }

    /// <summary>
    /// A submunition bay (MIRV bus): <see cref="Count"/> missiles of the ordnance design <see cref="DesignId"/>,
    /// released as live missiles when the carrier's fuze fires (see <see cref="MissileProcessor.DeploySubmunitions"/>).
    /// <see cref="OrdnancePayloadAtb.Mass"/> is the bay structure only; <see cref="OrdnanceDesign"/> adds the wet mass of
    /// the carried missiles. The bay's component volume is the room the carried missiles must fit in.
    /// </summary>
    public class OrdnanceSubmunitionsPayload : OrdnancePayloadAtb
    {
        public const double DefaultReleaseRange_m = 5_000;
        public const double DefaultEjectionSpeed_ms = 20;
        public const double DefaultEjectionCone_deg = 15;
        public const double DefaultRetargetRadius_m = 50_000;

        /// <summary>Id of the submunition's ordnance design.</summary>
        public string DesignId { get; private set; }

        public int Count { get; private set; }

        /// <summary>Most wet mass of carried missiles the bay takes, kg. Zero or less: no limit (an old design).</summary>
        [JsonProperty] public double BayCapacity_kg { get; private set; }

        /// <summary>Distance to the target at which the bus releases its missiles, m. The bus arms a proximity fuze at this range whatever its trigger.</summary>
        [JsonProperty] public double ReleaseRange_m { get; private set; } = DefaultReleaseRange_m;

        /// <summary>Speed each missile is pushed off the bus at, m/s.</summary>
        [JsonProperty] public double EjectionSpeed_ms { get; private set; } = DefaultEjectionSpeed_ms;

        /// <summary>Half-angle of the cone round the bus's facing the missiles are pushed into, degrees. 0 pushes them straight ahead.</summary>
        [JsonProperty] public double EjectionCone_deg { get; private set; } = DefaultEjectionCone_deg;

        /// <summary>Hostile ships this close to the bus's target share the released missiles, m. Zero: all go for the bus's target.</summary>
        [JsonProperty] public double RetargetRadius_m { get; private set; } = DefaultRetargetRadius_m;

        [JsonConstructor]
        OrdnanceSubmunitionsPayload() : base(TriggerTypes.Prox, 0)
        {
            DesignId = "";
        }

        public OrdnanceSubmunitionsPayload(int trigger, double totalMass, string designId, int count)
            : base((TriggerTypes)trigger, totalMass)
        {
            DesignId = designId;
            Count = count;
        }

        public OrdnanceSubmunitionsPayload(int trigger, double bayMass, string designId, int count, double bayCapacity_kg,
            double releaseRange_m, double ejectionSpeed_ms, double ejectionCone_deg, double retargetRadius_m)
            : this(trigger, bayMass, designId, count)
        {
            BayCapacity_kg = bayCapacity_kg;
            ReleaseRange_m = releaseRange_m;
            EjectionSpeed_ms = ejectionSpeed_ms;
            EjectionCone_deg = ejectionCone_deg;
            RetargetRadius_m = retargetRadius_m;
        }
    }

    /// <summary>
    /// A bomb-pumped X-ray laser: a nuclear device whose burst drives <see cref="RodCount"/> lasing rods, each a beam
    /// at the target. A standoff weapon: fired by its fuze up to <see cref="MaxStandoff_m"/> from the hull; the spot
    /// grows with distance (<see cref="RodRadius_mm"/> plus distance times <see cref="Divergence_urad"/>).
    /// </summary>
    public class OrdnanceBombPumpedLaserPayload : OrdnancePayloadAtb
    {
        public const double JoulesPerKiloton = 4.184e12;

        /// <summary>Yield of the device, kilotons of TNT.</summary>
        public double Yield_kt { get; private set; }

        public int RodCount { get; private set; }

        /// <summary>Fraction of the yield that leaves as laser light, all rods together.</summary>
        public double LasingEfficiency { get; private set; }

        public double Wavelength_nm { get; private set; }

        /// <summary>Half-angle beam divergence, microradians.</summary>
        public double Divergence_urad { get; private set; }

        /// <summary>Radius of the beam as it leaves a rod, mm.</summary>
        public double RodRadius_mm { get; private set; }

        /// <summary>Proximity fuze range, m: the device fires this far from the target's centre.</summary>
        public double DetonationStandoff_m { get; private set; }

        /// <summary>Beyond this distance from a hull a rod does nothing, m.</summary>
        public double MaxStandoff_m { get; private set; }

        /// <summary>Energy each rod emits, J.</summary>
        public double EnergyPerRod_J => RodCount > 0 ? Yield_kt * JoulesPerKiloton * LasingEfficiency / RodCount : 0;

        public OrdnanceBombPumpedLaserPayload(int trigger, double totalMass, double yield_kt, int rodCount, double lasingEfficiency,
            double wavelength_nm, double divergence_urad, double rodRadius_mm, double detonationStandoff_m, double maxStandoff_m)
            : base((TriggerTypes)trigger, totalMass)
        {
            Yield_kt = yield_kt;
            RodCount = rodCount;
            LasingEfficiency = lasingEfficiency;
            Wavelength_nm = wavelength_nm;
            Divergence_urad = divergence_urad;
            RodRadius_mm = rodRadius_mm;
            DetonationStandoff_m = detonationStandoff_m;
            MaxStandoff_m = maxStandoff_m;
        }
    }

    /// <summary>
    /// A missile's guidance and its fuze. <see cref="Trigger"/> and <see cref="ProximityStandoff_m"/> drive the fuze of
    /// the missile's warheads (see <see cref="MissileWarheadSpec.FromPayload(OrdnancePayloadAtb, ElectronicsSuite)"/>);
    /// a suite from before the fuze moved here has no trigger, and the warheads keep their own.
    /// </summary>
    /// <summary>
    /// A missile's electronics: the fuze and the guidance suite. Guidance is a set of checkboxes that combine
    /// (docs/plans/sensor-rework.md, "Missile guidance and fire control"):
    /// <list type="bullet">
    /// <item>none: dumbfire, flies to the launch intercept point;</item>
    /// <item><see cref="ParentLink"/>: updates from the launching ship's track while within <see cref="LinkRange_m"/>;</item>
    /// <item><see cref="PassiveSeeker"/>: its own receiver (the design's <c>SensorReceiverAtb</c>) detects the target;</item>
    /// <item><see cref="ActiveSeeker"/>: as passive, plus a seeker torch the target hears.</item>
    /// </list>
    /// In flight the best working source is used (<see cref="MissileGuidanceProcessor"/>). <see cref="GuidenceType"/> is
    /// the old single choice, kept for old designs and saves and as the best of the flags.
    /// </summary>
    public class ElectronicsSuite : IComponentDesignAttribute
    {
        /// <summary>The old single guidance type. A suite from before the checkboxes maps it to them (<see cref="FromLegacy"/>).</summary>
        public GuidanceTypes GuidenceType = GuidanceTypes.Dumbfire;

        /// <summary>What the missile locks onto. Ship for a suite from before the option existed.</summary>
        public MissileTargetClass TargetClass = MissileTargetClass.Ship;

        /// <summary>The missile's fuze. Null for a suite from before the fuze moved here: the warheads keep their own trigger.</summary>
        [JsonProperty] public TriggerTypes? Trigger { get; private set; }

        /// <summary>Proximity fuze range of an HE or shaped charge warhead, m, used with the Prox trigger.</summary>
        [JsonProperty] public double ProximityStandoff_m { get; private set; }

        /// <summary>A data link to the launching ship: updates from its fire control's track while in range.</summary>
        [JsonProperty] public bool ParentLink { get; private set; }
        /// <summary>A passive seeker: the missile's own receiver.</summary>
        [JsonProperty] public bool PassiveSeeker { get; private set; }
        /// <summary>An active seeker: the receiver plus a torch.</summary>
        [JsonProperty] public bool ActiveSeeker { get; private set; }
        /// <summary>Range of the data link, m. Its mass grows with the square of it (template).</summary>
        [JsonProperty] public double LinkRange_m { get; private set; }
        /// <summary>
        /// Ground attack guidance: the missile can be sent at a colony on the body its launcher orbits, and flies there on
        /// <see cref="GroundAttackGuidance"/> (a planned burn, course corrections, a retro burn above the air).
        /// </summary>
        [JsonProperty] public bool GroundAttack { get; private set; }
        /// <summary>
        /// How it brakes above the air with <see cref="GroundAttack"/>: down to the speed its casing survives the air at (the default,
        /// and a suite from before the option), or not at all.
        /// </summary>
        [JsonProperty] public GroundAttackBrake Brake { get; private set; }
        /// <summary>
        /// How far a ground attack missile lands from its aim, m (the spread along each ground axis, from the template: its inertial
        /// unit and the guidance tech, better with a seeker). 0 for a suite from before it (only the guidance's own miss counts).
        /// </summary>
        [JsonProperty] public double GroundAttackAccuracy_m { get; private set; }

        /// <summary>True when it has a receiver of its own.</summary>
        [JsonIgnore] public bool HasSeeker => PassiveSeeker || ActiveSeeker;
        /// <summary>True when nothing updates its estimate after launch.</summary>
        [JsonIgnore] public bool IsDumbfire => !ParentLink && !HasSeeker;

        [JsonConstructor]
        ElectronicsSuite()
        {
        }

        public ElectronicsSuite(int guidenceType)
        {
            GuidenceType = (GuidanceTypes)guidenceType;
            FromLegacy();
        }

        public ElectronicsSuite(int guidenceType, int targetClass)
            : this(guidenceType)
        {
            TargetClass = (MissileTargetClass)targetClass;
        }

        public ElectronicsSuite(int guidenceType, int targetClass, int trigger, double proximityStandoff_m)
            : this(guidenceType, targetClass)
        {
            Trigger = (TriggerTypes)trigger;
            ProximityStandoff_m = proximityStandoff_m;
        }

        /// <summary>The template's suite: target class, fuze, and the guidance checkboxes (0 or 1) with the link range in m.</summary>
        public ElectronicsSuite(int targetClass, int trigger, double proximityStandoff_m, double parentLink, double passiveSeeker, double activeSeeker, double linkRange_m)
        {
            TargetClass = (MissileTargetClass)targetClass;
            Trigger = (TriggerTypes)trigger;
            ProximityStandoff_m = proximityStandoff_m;
            ParentLink = parentLink > 0.5;
            PassiveSeeker = passiveSeeker > 0.5;
            ActiveSeeker = activeSeeker > 0.5;
            LinkRange_m = ParentLink ? Math.Max(0, linkRange_m) : 0;
            GuidenceType = ActiveSeeker ? GuidanceTypes.Active
                : PassiveSeeker ? GuidanceTypes.Passive
                : ParentLink ? GuidanceTypes.Parent
                : GuidanceTypes.Dumbfire;
        }

        /// <summary>The template's suite with the <paramref name="groundAttack"/> checkbox (0 or 1).</summary>
        public ElectronicsSuite(int targetClass, int trigger, double proximityStandoff_m, double parentLink, double passiveSeeker, double activeSeeker, double linkRange_m,
            double groundAttack)
            : this(targetClass, trigger, proximityStandoff_m, parentLink, passiveSeeker, activeSeeker, linkRange_m)
        {
            GroundAttack = groundAttack > 0.5;
        }

        /// <summary>The template's suite with the ground attack <paramref name="brake"/> (<see cref="GroundAttackBrake"/>).</summary>
        public ElectronicsSuite(int targetClass, int trigger, double proximityStandoff_m, double parentLink, double passiveSeeker, double activeSeeker, double linkRange_m,
            double groundAttack, int brake)
            : this(targetClass, trigger, proximityStandoff_m, parentLink, passiveSeeker, activeSeeker, linkRange_m, groundAttack)
        {
            Brake = (GroundAttackBrake)brake;
        }

        /// <summary>The template's suite with the ground attack <paramref name="groundAttackAccuracy_m"/>.</summary>
        public ElectronicsSuite(int targetClass, int trigger, double proximityStandoff_m, double parentLink, double passiveSeeker, double activeSeeker, double linkRange_m,
            double groundAttack, int brake, double groundAttackAccuracy_m)
            : this(targetClass, trigger, proximityStandoff_m, parentLink, passiveSeeker, activeSeeker, linkRange_m, groundAttack, brake)
        {
            GroundAttackAccuracy_m = Math.Max(0, groundAttackAccuracy_m);
        }

        /// <summary>Default link range of a suite from before the checkboxes that was Parent guided, m.</summary>
        public const double LegacyLinkRange_m = 10_000_000;

        /// <summary>The old single type as checkboxes: Parent is the link, Passive and Active the seekers.</summary>
        void FromLegacy()
        {
            ParentLink = GuidenceType == GuidanceTypes.Parent;
            PassiveSeeker = GuidenceType == GuidanceTypes.Passive;
            ActiveSeeker = GuidenceType == GuidanceTypes.Active;
            LinkRange_m = ParentLink ? LegacyLinkRange_m : 0;
        }

        /// <summary>A suite saved before the checkboxes has the type only.</summary>
        [OnDeserialized]
        void Deserialized(StreamingContext context)
        {
            if (!ParentLink && !PassiveSeeker && !ActiveSeeker && GuidenceType != GuidanceTypes.Dumbfire)
                FromLegacy();
        }

        /// <summary>The first electronics suite among <paramref name="components"/>; null when there is none (dumbfire).</summary>
        public static ElectronicsSuite? Of(IEnumerable<(ComponentDesign design, int count)> components)
        {
            foreach (var (design, _) in components)
            {
                if (design.TryGetAttribute<ElectronicsSuite>(out var suite))
                    return suite;
            }
            return null;
        }

        /// <summary>The first electronics suite among <paramref name="components"/> that sets a fuze; null when none does.</summary>
        public static ElectronicsSuite? FuzeOf(IEnumerable<(ComponentDesign design, int count)> components)
        {
            foreach (var (design, _) in components)
            {
                if (design.TryGetAttribute<ElectronicsSuite>(out var suite) && suite.Trigger != null)
                    return suite;
            }
            return null;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public string AtbName()
        {
            return "EW Suite";
        }

        public string AtbDescription()
        {
            return " ";
        }
    }
}
