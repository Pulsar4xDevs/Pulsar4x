using System;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// Colony survey station attribute. <paramref name="layer"/> is "crust", "mantle" or "seabed".
/// Tweaker templates should set AttributeType to <c>Pulsar4X.GeoSurveys.GroundSurveyAtb</c>
/// and <c>AtbConstrArgs(layer, speed)</c>. Speed may be an int or a double.
/// </summary>
public class GroundSurveyAtb : IComponentDesignAttribute
{
    [JsonProperty]
    public string Layer { get; set; } = GeoSurveyLevels.LayerCrust;

    [JsonProperty]
    public double Speed { get; set; }

    [JsonConstructor]
    private GroundSurveyAtb() { }

    public GroundSurveyAtb(string layer, double speed)
    {
        Layer = GeoSurveyLevels.NormalizeLayer(layer);
        Speed = double.IsFinite(speed) ? Math.Max(0, speed) : 0;
    }

    /// <summary>Integer speed from a GuiSelection formula still matches AtbConstrArgs.</summary>
    public GroundSurveyAtb(string layer, int speed)
        : this(layer, (double)speed)
    { }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!GeoSurveyLevels.TryParseLayer(Layer, out _))
            return;
        if (!parentEntity.TryGetDataBlob<GroundSurveyAbilityDB>(out var ability))
        {
            ability = new GroundSurveyAbilityDB();
            parentEntity.SetDataBlob(ability);
        }
        ability.AddSpeed(Layer, Speed);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.TryGetDataBlob<GroundSurveyAbilityDB>(out var ability))
            return;
        ability.AddSpeed(Layer, -Speed);
        if (!ability.HasAnySpeed)
            parentEntity.RemoveDataBlob<GroundSurveyAbilityDB>();
    }

    public string AtbName()
    {
        if (!GeoSurveyLevels.TryParseLayer(Layer, out var parsed))
            return "Survey Station";
        return parsed.ToString() + " Survey Station";
    }

    public string AtbDescription() => $"Surveys the {Layer} layer at {Speed} points/day";
}
