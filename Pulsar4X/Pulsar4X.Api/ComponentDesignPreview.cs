namespace Pulsar4X.Api;

/// <summary>
/// A component design worked out on the server from a template and the player's inputs, for a client that cannot evaluate the
/// template's formulas itself (the browser). The desktop designer evaluates them locally from <see cref="DesignDataSnapshot"/>;
/// both end with the same <see cref="CreateComponentDesignCommand"/>, which the server replays and validates again.
/// </summary>
/// <param name="Problem">Empty when the design can be saved; otherwise why not, in words.</param>
public sealed record ComponentDesignPreview(string TemplateId, string Problem)
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<ComponentDesignPropertyView> Properties { get; init; } = Array.Empty<ComponentDesignPropertyView>();
    public long MassPerUnit { get; init; }
    public double VolumePerUnit { get; init; }
    public int CreditCost { get; init; }
    public long IndustryPoints { get; init; }
    public long ResearchCost { get; init; }
    public int CrewRequired { get; init; }
    public double EnergyCost { get; init; }
    public IReadOnlyList<ResourceCostLine> ResourceCosts { get; init; } = Array.Empty<ResourceCostLine>();
    /// <summary>The inputs that give this design, as the server has them after clamping: send these back to save it.</summary>
    public IReadOnlyList<DesignerInput> Inputs { get; init; } = Array.Empty<DesignerInput>();

    public static ComponentDesignPreview None(string templateId, string problem) => new(templateId, problem);
}

/// <summary>One property of a component designer as its template has it now.</summary>
/// <param name="Hint">The engine's GuiHint by name: GuiSelectionMaxMin, GuiSelectionMaxMinInt, GuiSelectionMinMaxRange, GuiCheckbox,
/// GuiEnumSelectionList, GuiTextSelectionFormula, GuiTechSelectionList (choices in <see cref="Options"/>), GuiTextDisplay (a result),
/// or another the client shows as text.</param>
/// <param name="Value">The number it is set to, or null when its value is text (<see cref="Text"/>).</param>
/// <param name="Options">The choices of a list: value to send and label to show.</param>
public sealed record ComponentDesignPropertyView(string Name, string Hint, string Unit, string Description, bool Enabled,
    double? Value, string Text, double Min, double Max, double Step, bool LogScale, IReadOnlyList<DesignOptionView> Options)
{
    /// <summary>For a range slider: the name of the property that holds its upper end.</summary>
    public string PairedName { get; init; } = "";
}

public sealed record DesignOptionView(string Value, string Label);

/// <summary>A server that can work out a component design for a client (see <see cref="ComponentDesignPreview"/>). A separate
/// interface so the many test doubles of <see cref="IGameServer"/> need not grow; the network host offers the wire op only when
/// its server has it.</summary>
public interface IComponentDesignPreviewer
{
    ComponentDesignPreview PreviewComponentDesign(PlayerSession session, string templateId, IReadOnlyList<DesignerInput> inputs);
}
