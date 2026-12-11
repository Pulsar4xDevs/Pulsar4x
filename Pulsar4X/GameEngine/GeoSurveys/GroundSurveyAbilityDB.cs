using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// Colony-side survey speed, summed per layer across every installed station.
/// Keys are "crust", "mantle" and "seabed".
/// </summary>
public class GroundSurveyAbilityDB : BaseDataBlob
{
    [JsonProperty]
    public Dictionary<string, double> SpeedByLayer { get; set; } = new();

    public double SpeedFor(string layer)
    {
        string key = GeoSurveyLevels.NormalizeLayer(layer);
        return SpeedByLayer.TryGetValue(key, out var speed) ? speed : 0;
    }

    public double SpeedFor(DepositLayer layer) => SpeedFor(GeoSurveyLevels.LayerKey(layer));

    public bool HasAnySpeed
    {
        get
        {
            foreach (var speed in SpeedByLayer.Values)
            {
                if (speed > 0)
                    return true;
            }
            return false;
        }
    }

    internal void AddSpeed(string layer, double delta)
    {
        string key = GeoSurveyLevels.NormalizeLayer(layer);
        if (string.IsNullOrEmpty(key))
            return;
        double next = SpeedFor(key) + delta;
        if (next <= 1e-12)
            SpeedByLayer.Remove(key);
        else
            SpeedByLayer[key] = next;
    }
}
