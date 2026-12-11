namespace Pulsar4X.GeoSurveys;

public static class GeoSurveyableDBExtensions
{
    /// <summary>True when this faction has completed at least a Crust (level 2) survey, including old saves whose status is 0.</summary>
    public static bool IsSurveyComplete(this GeoSurveyableDB geoSurveyableDB, int factionId)
        => GeoSurveyLevels.HasLevel(geoSurveyableDB, factionId, GeoSurveyLevels.CrustLevel);

    public static bool HasLevel(this GeoSurveyableDB geoSurveyableDB, int factionId, byte level)
        => GeoSurveyLevels.HasLevel(geoSurveyableDB, factionId, level);

    public static bool NeedsSurvey(this GeoSurveyableDB geoSurveyableDB, int factionId, int shipTier)
        => GeoSurveyLevels.NeedsSurvey(geoSurveyableDB, factionId, shipTier);

    public static bool HasSurveyStarted(this GeoSurveyableDB geoSurveyableDB, int factionId)
        => GeoSurveyLevels.HasSurveyStarted(geoSurveyableDB, factionId);

    public static bool HasLayer(this GeoSurveyableDB geoSurveyableDB, int factionId, Pulsar4X.Api.DepositLayer layer)
        => GeoSurveyLevels.HasLayer(geoSurveyableDB, factionId, layer);
}
