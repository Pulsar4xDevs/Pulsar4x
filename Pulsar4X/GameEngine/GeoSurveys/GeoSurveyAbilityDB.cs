using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.GeoSurveys;

public class GeoSurveyAbilityDB : BaseDataBlob
{
    /// <summary>Total survey speed of every installed survey scanner (Surface and Crust).</summary>
    public uint Speed { get; set; }

    /// <summary>The part of <see cref="Speed"/> that comes from Crust Surveyors (scanner tier 2).</summary>
    public uint CrustSpeed { get; set; }

    /// <summary>
    /// The deepest survey level this ship can reach, from the scanners it carries:
    /// 2 (Crust) with any Crust Surveyor, otherwise 1 (Surface).
    /// </summary>
    [JsonIgnore]
    public int Tier => CrustSpeed > 0 ? GeoSurveyLevels.CrustLevel : GeoSurveyLevels.SurfaceLevel;
}
