using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One filter over a designer's templates and its saved designs, and the template the designs are narrowed to. Picking a template
/// narrows them; picking a design leaves the list as it is.
/// </summary>
public sealed class DesignerLists
{
    public DesignFilterWidget Filter { get; } = new();

    /// <summary>The template whose designs alone are listed; null for all of them.</summary>
    public string? NarrowedTo { get; private set; }

    public void PickTemplate(string templateId) => NarrowedTo = templateId;

    public void ShowAll() => NarrowedTo = null;

    /// <summary>A design opened from elsewhere is not hidden by a narrowing to another template.</summary>
    public void Reveal(string templateId)
    {
        if (NarrowedTo != null && NarrowedTo != templateId)
            NarrowedTo = null;
    }

    /// <summary>Every entry of both lists, for the filter's choices.</summary>
    public static List<DesignFilterEntry> Entries<TTemplate, TDesign>(IReadOnlyList<TTemplate> templates, Func<TTemplate, DesignFilterEntry> describeTemplate,
        IReadOnlyList<TDesign> designs, Func<TDesign, DesignFilterEntry> describeDesign)
        => templates.Select(describeTemplate).Concat(designs.Select(describeDesign)).ToList();

    /// <summary>The templates that pass. A category only designs have ("Your own") does not hide them.</summary>
    public List<T> Templates<T>(IReadOnlyList<T> templates, Func<T, DesignFilterEntry> describe)
    {
        bool designOnly = !Filter.IsAllCategory && !templates.Any(t => describe(t).HasCategory(Filter.SelectedCategory));
        return Filter.Matching(templates, describe, designOnly);
    }

    /// <summary>The designs that pass, of the narrowed template when there is one.</summary>
    public List<T> Designs<T>(IReadOnlyList<T> designs, Func<T, DesignFilterEntry> describe, Func<T, string> templateOf)
    {
        var passing = Filter.Matching(designs, describe);
        return NarrowedTo == null ? passing : passing.Where(d => templateOf(d) == NarrowedTo).ToList();
    }

    public void DrawFilter(string id, List<DesignFilterEntry> entries) => Filter.Draw(id, entries, e => e, out _);

    /// <summary>The button that shows all designs again, or narrows them to the template on the sliders.</summary>
    public void DrawNarrowing(string? templateId, string? templateName)
    {
        var wide = new Vector2(-1, 0);
        if (NarrowedTo != null)
        {
            if (ImGui.Button("Show all designs##show-all-designs", wide))
                ShowAll();
        }
        else if (!string.IsNullOrEmpty(templateId))
        {
            string label = "Only " + templateName;
            if (ImGui.Button(label + "##only-template-designs", wide))
                PickTemplate(templateId);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip($"List only the designs made from {templateName}.");
        }
    }
}
