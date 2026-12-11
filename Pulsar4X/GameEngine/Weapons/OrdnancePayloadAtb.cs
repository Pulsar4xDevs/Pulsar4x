using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A missile payload, made by the <c>missile-payload</c> template through <c>AtbConstrArgs</c>. The numbers are read
    /// once at launch into a <see cref="MissileWarheadSpec"/>; the payload itself does nothing when installed.
    /// The trigger arrives as an int because template formulas give numbers.
    /// </summary>
    public abstract class OrdnancePayloadAtb : IComponentDesignAttribute
    {
        public TriggerTypes Trigger { get; private set; }

        /// <summary>Total mass of the payload, kg.</summary>
        public double Mass { get; private set; }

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

    /// <summary>High explosive with a fragmenting case.</summary>
    public class OrdnanceExplosivePayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the explosive, kg. Saved under its old name.</summary>
        [JsonProperty("ExposiveTnTEQMass")]
        public double TntEquivalentMass { get; private set; }

        /// <summary>Mass of one fragment, kg.</summary>
        [JsonProperty("FragMass")]
        public double FragmentMass { get; private set; }

        [JsonProperty("FragCount")]
        public double FragmentCount { get; private set; }

        /// <summary>Full apex angle of the fragment cone, degrees.</summary>
        [JsonProperty("FragCone")]
        public double FragmentConeAngle { get; private set; }

        public OrdnanceExplosivePayload(int trigger, double totalMass, double tntEqMass, double fragMass, double fragCount, double fragCone)
            : base((TriggerTypes)trigger, totalMass)
        {
            TntEquivalentMass = tntEqMass;
            FragmentMass = fragMass;
            FragmentCount = fragCount;
            FragmentConeAngle = fragCone;
        }
    }

    /// <summary>A shaped charge: explosive behind a conical metal liner. Liner sizes are in millimetres, as in the template.</summary>
    public class OrdnanceShapedPayload : OrdnancePayloadAtb
    {
        /// <summary>TNT equivalent of the explosive, kg.</summary>
        public double TntEquivalentMass { get; private set; }

        public double LinerRadius_mm { get; private set; }

        /// <summary>Height of the liner cone, mm.</summary>
        public double LinerDepth_mm { get; private set; }

        public double LinerThickness_mm { get; private set; }

        public OrdnanceShapedPayload(int trigger, double totalMass, double tntEqMass, double linerRadius, double linerDepth, double linerThickness)
            : base((TriggerTypes)trigger, totalMass)
        {
            TntEquivalentMass = tntEqMass;
            LinerRadius_mm = linerRadius;
            LinerDepth_mm = linerDepth;
            LinerThickness_mm = linerThickness;
        }
    }

    /// <summary>A laser warhead. Not delivered yet: a launched missile carries it as no warhead.</summary>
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

    /// <summary>Submunitions: <see cref="Count"/> smaller ordnance designs. Not delivered yet: a launched missile carries it as no warhead.</summary>
    public class OrdnanceSubmunitionsPayload : OrdnancePayloadAtb
    {
        /// <summary>Id of the submunition's ordnance design.</summary>
        public string DesignId { get; private set; }

        public int Count { get; private set; }

        public OrdnanceSubmunitionsPayload(int trigger, double totalMass, string designId, int count)
            : base((TriggerTypes)trigger, totalMass)
        {
            DesignId = designId;
            Count = count;
        }
    }

    public class ElectronicsSuite : IComponentDesignAttribute
    {
        public GuidanceTypes GuidenceType = GuidanceTypes.Dumbfire;

        public ElectronicsSuite(int guidenceType)
        {
            GuidenceType = (GuidanceTypes)guidenceType;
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
