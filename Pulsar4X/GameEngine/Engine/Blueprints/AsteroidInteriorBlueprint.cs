using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    /// <summary>
    /// The splitting doom asteroid's data (basemod <c>asteroidInterior.json</c>): how its interior is rolled at game start
    /// (<see cref="Pulsar4X.DoomAsteroid.AsteroidInteriorGenerator"/>), the fracture tunables handed to the fracture
    /// (<see cref="Pulsar4X.DoomAsteroid.Fracture.SplitOptions"/>), the caps on tracked pieces, the debris cloud and meteor shower,
    /// and how a body's chance of hitting its target firms up with tracking. A store without one uses these defaults.
    /// </summary>
    public class AsteroidInteriorBlueprint : Blueprint
    {
        /// <summary>A material of the interior and what the survey reads it as.</summary>
        public class MaterialBlueprint
        {
            /// <summary>Stony, Rubble, Ice, Iron or Void (<see cref="Pulsar4X.DoomAsteroid.Fracture.InteriorMaterial"/>).</summary>
            public string Material { get; set; } = "";
            /// <summary>The mineral a survey finds for it; empty: nothing to find (voids).</summary>
            public string MineralId { get; set; } = "";
            /// <summary>The particle material it is made of; empty: none (voids).</summary>
            public string PartMatId { get; set; } = "";
            /// <summary>Accessibility of its deposit: at or above the recon threshold (0.7) a surface survey reads it roughly.</summary>
            public double Accessibility { get; set; } = 0.5;
            /// <summary>Density of a piece made of it, kg/m³; 0: the parent's bulk density.</summary>
            public double DensityKgM3 { get; set; }
        }

        /// <summary>A share range, 0..1 of the mass.</summary>
        public class RangeBlueprint
        {
            public double Min { get; set; }
            public double Max { get; set; }
        }

        /// <summary>A kind of rock (its dominant class) and how likely it is, with the shares of each material it is rolled with.</summary>
        public class ClassBlueprint
        {
            /// <summary>Stony, Ice or Iron.</summary>
            public string Class { get; set; } = "";
            public double Weight { get; set; } = 1;
            /// <summary>Material name to its share range. The shares rolled are scaled to sum to 1.</summary>
            public Dictionary<string, RangeBlueprint> Shares { get; set; } = new();
        }

        /// <summary>How many features of one kind a body gets and how big.</summary>
        public class FeatureBlueprint
        {
            public int MinCount { get; set; }
            public int MaxCount { get; set; }
            /// <summary>Size as a share of the body's radius (a pocket's radius, a vein's thickness, a seam's half-length).</summary>
            public double MinSize { get; set; } = 0.02;
            public double MaxSize { get; set; } = 0.1;
            /// <summary>Strength relative to the host rock, 0..1.</summary>
            public double MinStrength { get; set; } = 1;
            public double MaxStrength { get; set; } = 1;
        }

        public List<MaterialBlueprint> Materials { get; set; } = new();
        public List<ClassBlueprint> Classes { get; set; } = new();
        /// <summary>Chance the body is a rubble pile rather than a monolith.</summary>
        public double RubblePileChance { get; set; } = 0.7;
        public FeatureBlueprint Veins { get; set; } = new();
        public FeatureBlueprint IcePockets { get; set; } = new();
        public FeatureBlueprint Voids { get; set; } = new();
        public FeatureBlueprint Seams { get; set; } = new();

        // Fracture (SplitOptions).
        public double QStarDStonyJKg { get; set; } = 250;
        public double QStarDIcyJKg { get; set; } = 115;
        public double QStarDIronJKg { get; set; } = 250;
        public double RubbleFactor { get; set; } = 1.5;
        public double SeamFactor { get; set; } = 0.7;
        public double MonolithFactor { get; set; } = 1.0;
        public double PowerLawExponent { get; set; } = -2.5;
        public double LargestPieceFloor { get; set; } = 0.05;
        /// <summary>Piece diameters below which a piece goes to the debris cloud, m.</summary>
        public double CutoffStonyM { get; set; } = 10;
        public double CutoffIcyM { get; set; } = 20;
        public double CutoffIronM { get; set; } = 5;
        /// <summary>Tracked pieces one split makes at most.</summary>
        public int MaxFragmentsPerSplit { get; set; } = 20;
        /// <summary>Tracked pieces at once, re-splits included; over it the smallest go to the cloud.</summary>
        public int MaxTrackedPieces { get; set; } = 40;
        public double DispersalCapMS { get; set; } = 50;
        public bool ReaccumulateBelowEscape { get; set; } = true;

        // Debris cloud and meteor shower.
        /// <summary>The cloud's capture radius in target radii (gravitational focusing included).</summary>
        public double CloudCaptureRadiusFactor { get; set; } = 1.1;
        /// <summary>The shower's damage is capped at one airburst of a rock this wide (m) and dense (kg/m³), at the cloud's speed.</summary>
        public double ShowerCapDiameterM { get; set; } = 10;
        public double ShowerCapDensityKgM3 { get; set; } = 3000;
        /// <summary>Debris lighter than this (kg) makes no cloud (crater ejecta of a small hit).</summary>
        public double MinCloudMassKg { get; set; } = 1e6;

        // Chance of hitting the target.
        /// <summary>Spread (1 σ, m) of a body's predicted miss distance when tracking starts.</summary>
        public double InitialMissUncertaintyM { get; set; } = 2e8;
        /// <summary>The best the spread gets, m.</summary>
        public double MissUncertaintyFloorM { get; set; } = 2e5;
        /// <summary>The spread shrinks by e every this many days of tracking.</summary>
        public double FirmUpDays { get; set; } = 30;
        /// <summary>A piece that misses is removed this many years after its closest approach.</summary>
        public double MissedPieceRemovalYears { get; set; } = 5;
    }
}
