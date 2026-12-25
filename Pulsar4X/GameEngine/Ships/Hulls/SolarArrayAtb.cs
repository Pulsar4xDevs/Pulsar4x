using System;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// How a solar array unfolds: one to four panels standing out evenly round a central hub (<see cref="SolarArrayModel"/>). Its shape
/// only; what it collects is its <see cref="Pulsar4X.Energy.EnergySolarGenerationAtb"/>.
/// </summary>
public class SolarArrayAtb : IComponentDesignAttribute
{
    public const int MaxPanels = 4;

    public int Panels { get; set; }

    /// <summary>One panel's length from its root out to its tip, metres.</summary>
    public double PanelLengthM { get; set; }

    /// <summary>One panel's width, along the hub, metres.</summary>
    public double PanelWidthM { get; set; }

    public SolarArrayAtb(double panels, double panelLengthM, double panelWidthM)
    {
        Panels = double.IsFinite(panels) ? (int)Math.Clamp(Math.Round(panels), 1, MaxPanels) : 1;
        PanelLengthM = double.IsFinite(panelLengthM) ? Math.Max(0.1, panelLengthM) : 0.1;
        PanelWidthM = double.IsFinite(panelWidthM) ? Math.Max(0.1, panelWidthM) : 0.1;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Solar Array";

    public string AtbDescription() => (Panels == 1 ? "One panel" : $"{Panels} panels round a hub, each") + $" {PanelLengthM:0.#} m long and {PanelWidthM:0.#} m wide";
}
