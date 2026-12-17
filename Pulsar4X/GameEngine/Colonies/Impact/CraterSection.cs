using System;
using DamageSim3D.Core.Bodies;

namespace Pulsar4X.Colonies.Impact;

/// <summary>What a cell of a <see cref="CraterSection"/> shows: DamageSim3D's <see cref="SectionCell"/>, plus the ground's regolith.</summary>
public enum CraterSectionCell : byte
{
    Air,
    Fireball,
    Blast,
    Water,
    Ejecta,
    Fallback,
    Melt,
    Fractured,
    Bedrock,
    /// <summary>Loose regolith (or sea-floor sediment) over the bedrock outside the crater, from the body's generated surface.</summary>
    Regolith,
}

/// <summary>
/// A vertical cut through an impact point, for the Hit Replay's cross-section (docs/plans/colony-impact.md): DamageSim3D's body scene 3
/// (<see cref="ImpactCrossSection"/>, drawn from its ground impact, <see cref="GroundImpact"/>) as a grid of <see cref="CraterSectionCell"/>,
/// row 0 at the top, x from <see cref="XMinM"/> (column 0) to <see cref="XMaxM"/> along <see cref="BearingDeg"/>, z (up) from
/// <see cref="ZMaxM"/> down to <see cref="ZMinM"/>, z = 0 the original ground (the sea floor under water). It is a picture: the damage
/// is the colony model's.
/// <para>The bedrock in the top <see cref="RegolithM"/> of the original ground is drawn as <see cref="CraterSectionCell.Regolith"/>
/// (the ground's regolith, <c>ColonySceneBuilder.RegolithAt</c>; DamageSim3D's target has no regolith layer).</para>
/// </summary>
public sealed record CraterSection(int Columns, int Rows, double XMinM, double XMaxM, double ZMinM, double ZMaxM, CraterSectionCell[] Cells, double[] SurfaceM)
{
    /// <summary>Target rock density, kg/m³: the colony model's (DamageSim3D's default target).</summary>
    public const double RockDensityKgM3 = 2500;
    /// <summary>The grid: wide and shallow, like the cut (cells need not be square).</summary>
    public const int DefaultColumns = 256, DefaultRows = 128;

    /// <summary>Compass bearing of +x, degrees clockwise from north (downrange).</summary>
    public double BearingDeg { get; init; }
    public double FireballCentreXM { get; init; }
    public double FireballCentreZM { get; init; }
    public double FireballRadiusM { get; init; }
    /// <summary>Ground reach of the drawn blast dome (DamageSim3D's 24 kPa) towards +x and −x, m.</summary>
    public double BlastReachPlusXM { get; init; }
    public double BlastReachMinusXM { get; init; }
    public double WaterDepthM { get; init; }
    public double RegolithM { get; init; }

    // ---- the crater (DamageSim3D's GroundImpactResult), for the caption
    public double EnergyMt { get; init; }
    /// <summary>Speed at the rock, m/s: the impact speed less the drag of any water.</summary>
    public double RockImpactSpeedMs { get; init; }
    public double TransientDiameterM { get; init; }
    public double FinalDiameterM { get; init; }
    public double FinalDepthM { get; init; }
    public bool IsComplex { get; init; }
    public double RimHeightM { get; init; }
    public double FallbackThicknessM { get; init; }
    public double MeltVolumeM3 { get; init; }
    public double EjectaMassKg { get; init; }
    /// <summary>"" when the crater is inside DamageSim3D's fitted range, else why not (<c>ImpactValidity.Reason</c>).</summary>
    public string Invalid { get; init; } = "";

    // ---- the sea (DamageSim3D 82d59f8): the transient crater in the water and the waves off its rim; 0 with no water
    /// <summary>Transient crater opened in the water, diameter and depth, m.</summary>
    public double WaterTransientDiameterM { get; init; }
    public double WaterTransientDepthM { get; init; }
    /// <summary>The water cavity reaches the sea floor.</summary>
    public bool WaterCavityReachesSeaFloor { get; init; }
    /// <summary>Largest amplitude of the rim wave, m, and its distance from the centre, m.</summary>
    public double RimWaveAmplitudeM { get; init; }
    public double RimWavePeakRadiusM { get; init; }
    /// <summary>Largest amplitude of the collapse wave, m (0 unless the sea is deeper than two impactor diameters).</summary>
    public double CollapseWaveAmplitudeM { get; init; }

    public double CellWidthM => (XMaxM - XMinM) / Columns;
    public double CellHeightM => (ZMaxM - ZMinM) / Rows;
    public CraterSectionCell At(int column, int row) => Cells[row * Columns + column];

    /// <summary>The section of <paramref name="ground"/> on ground with <paramref name="regolithM"/> of regolith, +x towards <paramref name="bearingDeg"/>.</summary>
    public static CraterSection Of(GroundImpactResult ground, double regolithM, double bearingDeg)
    {
        var s = ImpactCrossSection.Build(ground, new CrossSectionOptions { Columns = DefaultColumns, Rows = DefaultRows, BearingDeg = bearingDeg });
        var cells = new CraterSectionCell[s.Cells.Length];
        for (int row = 0; row < s.Rows; row++)
        {
            double z = s.RowZ(row);
            for (int c = 0; c < s.Columns; c++)
            {
                var k = (CraterSectionCell)s.At(c, row);
                if (k == CraterSectionCell.Bedrock && z <= 0 && z > -regolithM)
                    k = CraterSectionCell.Regolith;
                cells[row * s.Columns + c] = k;
            }
        }
        return new CraterSection(s.Columns, s.Rows, s.XMinM, s.XMaxM, s.ZMinM, s.ZMaxM, cells, s.SurfaceM)
        {
            BearingDeg = s.BearingDeg,
            FireballCentreXM = s.FireballCentreXM,
            FireballCentreZM = s.FireballCentreZM,
            FireballRadiusM = s.FireballRadiusM,
            BlastReachPlusXM = s.BlastReachPlusXM,
            BlastReachMinusXM = s.BlastReachMinusXM,
            WaterDepthM = ground.Target.WaterDepthM,
            RegolithM = Math.Max(0, regolithM),
            EnergyMt = ground.EnergyMt,
            RockImpactSpeedMs = ground.RockImpactSpeedMs,
            TransientDiameterM = ground.TransientDiameterM,
            FinalDiameterM = ground.FinalDiameterM,
            FinalDepthM = ground.FinalDepthM,
            IsComplex = ground.IsComplex,
            RimHeightM = ground.RimHeightM,
            FallbackThicknessM = ground.FallbackThicknessM,
            MeltVolumeM3 = ground.MeltVolumeM3,
            EjectaMassKg = ground.EjectaMassKg,
            Invalid = ground.Validity.Reason,
            WaterTransientDiameterM = ground.WaterTransientDiameterM,
            WaterTransientDepthM = ground.WaterTransientDepthM,
            WaterCavityReachesSeaFloor = ground.WaterCavityReachesSeaFloor,
            RimWaveAmplitudeM = ground.RimWaveAmplitudeM,
            RimWavePeakRadiusM = ground.RimWavePeakRadiusM,
            CollapseWaveAmplitudeM = ground.CollapseWaveAmplitudeM,
        };
    }
}
