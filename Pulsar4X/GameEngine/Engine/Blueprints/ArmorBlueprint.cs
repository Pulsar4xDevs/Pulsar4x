using Pulsar4X.Sensors;

namespace Pulsar4X.Blueprints
{
    public class ArmorBlueprint : Blueprint
    {
        public string ResourceID { get; set; } = "";
        /// <summary>The name the designer lists; empty: the resource's name.</summary>
        public string Name { get; set; } = "";
        /// <summary>
        /// The PartMat (particleMaterials.json) the armour is made of when it is not its resource's own PartMat: the HDPE armour is
        /// made from the plastic resource (Delrin) but is HDPE. Empty: the resource's PartMat. Its density is the armour's density
        /// for the 3D model and for the design's armour mass alike (<see cref="Pulsar4X.Ships.ShipDesign.ArmorDensity"/>).
        /// </summary>
        public string PartMatUniqueID { get; set; } = "";
        public float Density { get; set; } = 8000;
        public float Elasticity = 0.5f; //0 to 1 this is how elastic collisions will be
        public float TensileStrength = 110; //"ultimate" material tensile strenghth here is probibly fine.  
        public float ThermalCapacity = 500;
        public float ThermalConductivity = 16.3f;
        public float MeltingZeroPoint = 1673;
        public PhasePoint TriplePoint = new PhasePoint(0.00001f, 1673);
        public PhasePoint CriticalPoint = new PhasePoint(30000, 20000);
        public EMWaveForm PhotonReflectivity = new EMWaveForm(300, 550, 750);
        public float PhotonReflectivityPeak = 0.95f;
        public EMWaveForm PhotonTransparency = new EMWaveForm(800, 1500, 2000);
        public float PhotonTransparencyPeak = 0.01f;
        /// <summary>
        /// Visible albedo of the outer surface, 0-1: the share of starlight a hull of this armour reflects to passive
        /// sensors (<see cref="Pulsar4X.Sensors.SensorProfileTools.ShipAlbedo"/>). Not the laser reflectivity above, which
        /// is a polished face at one wavelength. Bare metal about 0.5-0.6, darker composites lower.
        /// </summary>
        public float Albedo = 0.5f;
        /// <summary>
        /// Albedo in the thermal infrared (10 µm) and in radio and radar (1 mm and up), for the ship's albedo curve
        /// (<see cref="Pulsar4X.Sensors.SensorProfileTools.AlbedoCurveFor"/>). Below 0: derived from the laser
        /// reflectivity (metal or not).
        /// </summary>
        public float InfraredAlbedo = -1f;
        public float RadarAlbedo = -1f;
        /// <summary>
        /// The hull's colour on the system map's 3D ship model, "#RRGGBB", before the owner's tint. Empty: a grey as light as
        /// <see cref="Albedo"/>.
        /// </summary>
        public string MapColour { get; set; } = "";
    }
}