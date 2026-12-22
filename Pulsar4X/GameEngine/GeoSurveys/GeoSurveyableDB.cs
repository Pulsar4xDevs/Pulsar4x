using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;

namespace Pulsar4X.GeoSurveys;

public class GeoSurveyableDB : BaseDataBlob
{
    public uint PointsRequired { get; set; }

    /// <summary>
    /// True for a record attached to a body that had none (Earth). Such a body stays exempt from
    /// the L1 founding requirement for every faction, including ones that found after the record exists.
    /// </summary>
    public bool ReconExempt { get; set; }

    /// <summary>
    /// Stores the status of the geosurveys that have been conducted by each faction
    /// Key: faction id
    /// Value: the points remaining to complete the survey (current stage, once levels are in use)
    /// </summary>
    public SafeDictionary<int, uint> GeoSurveyStatus { get; set; } = new ();

    /// <summary>Highest completed survey level per faction. Missing keys are derived (see <see cref="GeoSurveyLevels.GetLevel"/>).</summary>
    public SafeDictionary<int, byte> SurveyLevel { get; set; } = new ();

    /// <summary>Points left on the level currently in progress, for ship stages.</summary>
    public SafeDictionary<int, uint> LevelPointsLeft { get; set; } = new ();

    /// <summary>
    /// Points left on a mantle survey, per faction. Missing = not started; 0 = complete.
    /// Mantle and seabed are siblings, not linear L3/L4; crust stays on
    /// <see cref="SurveyLevel"/> / <see cref="HasLevel"/>.
    /// </summary>
    public SafeDictionary<int, uint> MantlePointsLeft { get; set; } = new ();

    /// <summary>Points left on a seabed survey, per faction. Missing = not started; 0 = complete.</summary>
    public SafeDictionary<int, uint> SeabedPointsLeft { get; set; } = new ();

    /// <summary>
    /// Each faction's passive-sensor reading of the body (<see cref="Pulsar4X.Sensors.PlanetScan"/>). A record with
    /// <see cref="Pulsar4X.Sensors.PlanetScanRecord.Scanned"/> is the first planet scan: it lets the faction found a colony.
    /// </summary>
    public SafeDictionary<int, Pulsar4X.Sensors.PlanetScanRecord> SensorScans { get; set; } = new ();
}
