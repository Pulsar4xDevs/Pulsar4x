using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;

namespace Pulsar4X.GeoSurveys;

public class GeoSurveyableDB : BaseDataBlob
{
    public uint PointsRequired { get; set; }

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
}
