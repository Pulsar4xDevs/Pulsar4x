using System;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GeoSurveys;

public class GeoSurveyAtb : IComponentDesignAttribute
{
    [JsonProperty]
    public uint Speed { get; set; } = 1;

    /// <summary>
    /// The survey level this scanner reaches: 1 is the Surface Surveyor (colony gate),
    /// 2 is the Crust Surveyor.
    /// </summary>
    [JsonProperty]
    public byte Tier { get; set; } = GeoSurveyLevels.SurfaceLevel;

    [JsonConstructor]
    private GeoSurveyAtb() { }

    public GeoSurveyAtb(int speed)
    {
        Speed = (uint)speed;
    }

    public GeoSurveyAtb(int speed, int tier)
    {
        Speed = (uint)speed;
        Tier = (byte)Math.Clamp(tier, GeoSurveyLevels.SurfaceLevel, GeoSurveyLevels.CrustLevel);
    }

    uint CrustPart => Tier >= GeoSurveyLevels.CrustLevel ? Speed : 0u;

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if(parentEntity.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB))
        {
            geoSurveyAbilityDB.Speed += Speed;
            geoSurveyAbilityDB.CrustSpeed += CrustPart;
        }
        else
        {
            parentEntity.SetDataBlob<GeoSurveyAbilityDB>(new GeoSurveyAbilityDB() { Speed = Speed, CrustSpeed = CrustPart });
        }
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if(parentEntity.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB))
        {
            if(Speed >= geoSurveyAbilityDB.Speed)
            {
                parentEntity.RemoveDataBlob<GeoSurveyAbilityDB>();
            }
            else
            {
                geoSurveyAbilityDB.Speed -= Speed;
                geoSurveyAbilityDB.CrustSpeed -= Math.Min(CrustPart, geoSurveyAbilityDB.CrustSpeed);
            }
        }
    }

    public string AtbName()
    {
        return Tier >= GeoSurveyLevels.CrustLevel ? "Crust Surveyor" : "Surface Surveyor";
    }

    public string AtbDescription()
    {
        return $"Speed {Speed}, {GeoSurveyLevels.LevelName(Tier)} survey";
    }
}