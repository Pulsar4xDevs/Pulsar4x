using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The custom hull on the table of the unit designer (<see cref="GroundUnitDesigner"/>): how its parts are arranged, which of them the player moved
/// and to where, and its armour. The picture picks and drags the parts through it too.
/// </summary>
internal sealed class GroundHullEditor
{
    static readonly string[] _styles = { "Turret", "Casemate" }, _engines = { "Auto", "Rear", "Front" }, _steps = { "1 cm", "5 cm", "10 cm", "50 cm" };
    static readonly double[] _stepsM = { 0.01, 0.05, 0.1, 0.5 };
    static readonly (string Name, string Tip, double Front, double Sides, double Rear, double Roof, double Belly)[] _armours =
    {
        ("Aircraft skin", "Keeps the weather out, and is light enough to fly.", 1.2, 1.2, 1.2, 1.2, 1.2),
        ("Light", "Against rifles and splinters.", 14.5, 9, 8, 6, 6),
        ("Medium", "Against autocannon, and more from the front.", 60, 30, 25, 15, 15),
        ("Heavy", "Against tank guns from the front.", 150, 80, 60, 30, 25),
    };

    /// <summary>Whether the design has a custom hull. Without, <see cref="Spec"/> stays for when it gets one again.</summary>
    public bool On { get; private set; }
    /// <summary>What the player chose; the places are those of the parts that were moved.</summary>
    public GroundCustomHullSpec Spec { get; private set; } = new();
    /// <summary>The hull as the engine made it. Null: there is nothing in it.</summary>
    public GroundCustomHullView? Made { get; private set; }
    int _step = 2;

    /// <summary>The part that is picked, by its slot.</summary>
    string _picked = "";
    public GroundPlacedPartView? Picked => On ? Made?.Parts.FirstOrDefault(p => p.SlotId == _picked) : null;
    /// <summary>One was picked in the picture, and is to be shown in the list.</summary>
    public bool JustPicked { get; set; }

    /// <summary>How far a part goes at a time, metres.</summary>
    public double StepM => _stepsM[_step];

    /// <summary>The hull of a design that was put on the table; null for one with a chassis.</summary>
    public void Start(GroundCustomHullSpec? hull)
    {
        (On, Spec, _picked, Made) = (hull != null, hull ?? new(), "", null);
    }

    public void TurnOff() => On = false;

    /// <param name="flies">With wings, rotors or thrusters: it could not carry a tank's armour.</param>
    public void TurnOn(bool flies)
    {
        On = true;
        if (flies && Spec == new GroundCustomHullSpec())
            Armour(0);
    }

    /// <summary>What the engine made of it. The places of parts that were taken out go.</summary>
    public void Show(GroundCustomHullView? made)
    {
        Made = made;
        if (On && Spec.Places.Any(p => !IsThere(p)))
            Spec = Spec with { Places = Spec.Places.Where(IsThere).ToList() };

        bool IsThere(GroundPartPlace place) => made != null && made.Parts.Any(p => p.Place.Component == place.Component && p.Place.Number == place.Number);
    }

    public void Pick(string slot) => (_picked, JustPicked) = (slot, true);

    /// <summary>Puts a part somewhere, where it stays.</summary>
    public void Put(GroundPartPlace place) => Spec = Spec with { Places = Others(place).Append(place).ToList() };

    IEnumerable<GroundPartPlace> Others(GroundPartPlace place) => Spec.Places.Where(p => p.Component != place.Component || p.Number != place.Number);

    public void ArrangeAll() => Spec = Spec with { Places = Array.Empty<GroundPartPlace>() };

    void Armour(int i)
    {
        var a = _armours[i];
        Spec = Spec with { FrontMm = a.Front, SidesMm = a.Sides, RearMm = a.Rear, RoofMm = a.Roof, BellyMm = a.Belly };
    }

    public void Draw(GroundForcesView forces)
    {
        DisplayHelpers.Header("Arrangement", "The parts find their places by themselves, and the armour is wrapped round them.\nMove any of them below, or drag its arrows in the picture.");
        int style = (int)Spec.Style, engine = (int)Spec.Engine;
        bool anew = Kit.Segmented("hull-style", ref style, _styles);
        Kit.Tip("Turret: the main gun and its crew are on top of the hull. Casemate: the gun is in the front of the hull, which is lower. Arranges all parts anew.");
        Kit.Small("Engine");
        anew |= Kit.Segmented("hull-engine", ref engine, _engines);
        Kit.Tip("Auto: in front when it carries people or cargo, who get out at the back, and otherwise at the rear. Arranges all parts anew.");
        if (anew)
            Spec = Spec with { Style = (GroundHullStyle)style, Engine = (GroundEnginePlace)engine, Places = Array.Empty<GroundPartPlace>() };
        if (Kit.Button("Re-auto-place##hull-arrange", enabled: Spec.Places.Count > 0))
            ArrangeAll();
        Kit.Tip(Spec.Places.Count == 0 ? "No part was moved by hand." : $"Arranges all parts anew, also the {Spec.Places.Count} that stay where they were put.");

        ImGui.Spacing();
        DisplayHelpers.Header("Parts in the hull", "Pick one here or with a click in the picture. Red ones are in the way of another: move one of the two.");
        if (Made == null)
            Kit.Wrapped("None yet. Pick its components first.", Kit.Muted, Kit.SmallPx);
        else
        {
            Place();
            PartList(Made);
        }

        ImGui.Spacing();
        DisplayHelpers.Header("Armour", "Wrapped round the parts wherever they are. The same thickness goes on the hull and the turret.");
        ArmourSliders(forces);
        ImGui.Dummy(new Vector2(0, 6));
    }

    /// <summary>Where the picked part is, to be changed.</summary>
    void Place()
    {
        if (Picked is not { } part)
        {
            Kit.Wrapped("Pick a part to move it.", Kit.Muted, Kit.SmallPx);
            return;
        }
        Kit.Label(NameOf(part), part.Overlaps ? Kit.Danger : Kit.Accent);
        Kit.Small("Step");
        ImGui.SameLine();
        Kit.Segmented("hull-step", ref _step, _steps);
        var (x, y, z) = (part.Place.XM, part.Place.YM, part.Place.ZM);
        bool Axis(string label, string tip, ref double at)
        {
            ImGui.SetNextItemWidth(MathF.Min(190, ImGui.GetContentRegionAvail().X * 0.55f));
            bool changed = ImGui.InputDouble(label, ref at, StepM, StepM * 5, "%.2f");
            Kit.Tip(tip);
            return changed;
        }
        bool moved = Axis("X, to the front##hull-x", "Metres to the front of the hull's middle, as it was first arranged. Hold ctrl for five steps at once.", ref x);
        moved |= Axis("Y, to the left##hull-y", "Metres to the left of the middle.", ref y);
        moved |= Axis("Z, up##hull-z", "Metres up from the floor.", ref z);
        if (moved)
            Put(part.Place with { XM = x, YM = y, ZM = z });
        if (Kit.Button("Place it automatically##hull-release", enabled: part.Moved, px: Kit.SmallPx))
            Spec = Spec with { Places = Others(part.Place).ToList() };
        Kit.Tip("Lets this part find its own place again. The other parts that you moved stay.");
        ImGui.Spacing();
    }

    public string NameOf(GroundPlacedPartView part) => Made!.Parts.Count(p => p.Place.Component == part.Place.Component) > 1 ? $"{part.Name} {part.Place.Number}" : part.Name;

    void PartList(GroundCustomHullView made)
    {
        if (!ImGui.BeginTable("##hull-parts", 4, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.WidthStretch);
        foreach (string axis in new[] { "X", "Y", "Z" })
            ImGui.TableSetupColumn(axis, ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableHeadersRow();
        foreach (var part in made.Parts)
        {
            ImGui.TableNextColumn();
            ImGui.PushStyleColor(ImGuiCol.Text, part.Overlaps ? Kit.Danger : part.Moved ? Kit.Accent : Kit.Text);
            if (ImGui.Selectable($"{NameOf(part)}###hull-part-{part.SlotId}", part.SlotId == _picked, ImGuiSelectableFlags.SpanAllColumns))
                _picked = part.SlotId;
            if (part.SlotId == _picked && JustPicked)
                ImGui.SetScrollHereY();
            Kit.Tip($"{part.SizeM[0]:0.0#} x {part.SizeM[1]:0.0#} x {part.SizeM[2]:0.0#} m. " + (part.Overlaps ? "Another part is in the same place." : part.Moved ? "It stays where it was put." : "It finds its own place."));
            foreach (double at in new[] { part.Place.XM, part.Place.YM, part.Place.ZM })
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(at.ToString("0.00"));
            }
            ImGui.PopStyleColor();
        }
        ImGui.EndTable();
        JustPicked = false;
    }

    void ArmourSliders(GroundForcesView forces)
    {
        int material = Math.Max(0, forces.HullMaterials.ToList().FindIndex(m => m.Id == Spec.Material));
        if (Kit.Segmented("hull-material", ref material, forces.HullMaterials.Select(m => char.ToUpperInvariant(m.Name[0]) + m.Name[1..]).ToArray()))
            Spec = Spec with { Material = forces.HullMaterials[material].Id };
        for (int i = 0; i < _armours.Length; i++)
        {
            if (i > 0)
                Kit.SameLineIfFits(100);
            var a = _armours[i];
            if (Kit.Chip(a.Name + "##hull-armour", (Spec.FrontMm, Spec.SidesMm, Spec.RearMm, Spec.RoofMm, Spec.BellyMm) == (a.Front, a.Sides, a.Rear, a.Roof, a.Belly)))
                Armour(i);
            Kit.Tip(a.Tip);
        }
        double Plate(string side, double mm)
        {
            Kit.Small(side);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            DotSlider.SliderDoubleLog("##hull-plate-" + side, ref mm, 1, 400, 0.5, "%.1f mm", ImGuiSliderFlags.AlwaysClamp);
            return mm;
        }
        double front = Plate("Front", Spec.FrontMm), sides = Plate("Sides", Spec.SidesMm), rear = Plate("Rear", Spec.RearMm), roof = Plate("Roof", Spec.RoofMm), belly = Plate("Belly", Spec.BellyMm);
        float slope = (float)Spec.FrontSlopeDeg, clearance = (float)(Spec.ClearanceM * 100);
        Kit.Small("Slope of the upper front plate");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        bool shaped = DotSlider.SliderFloat("##hull-slope", ref slope, 0, 65, "%.0f\u00b0", ImGuiSliderFlags.AlwaysClamp);
        Kit.Tip("How far it leans back from upright. A shot from the front meets more of a plate that leans back, but the hull becomes longer.");
        Kit.Small("Room round the parts");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        shaped |= DotSlider.SliderFloat("##hull-clearance", ref clearance, 0, 50, "%.0f cm", ImGuiSliderFlags.AlwaysClamp);
        Kit.Tip("Between the parts and the armour. More room makes a larger and heavier hull.");
        var plates = Spec with { FrontMm = front, SidesMm = sides, RearMm = rear, RoofMm = roof, BellyMm = belly };
        Spec = shaped ? plates with { FrontSlopeDeg = slope, ClearanceM = clearance / 100 } : plates;
        if (Made is { } made)
            Kit.Wrapped($"The hull is {made.LengthM:0.0} m long, {made.WidthM:0.0} m wide and {made.HeightM:0.0} m high, and weighs {(made.MassKg < 1000 ? $"{made.MassKg:0} kg" : $"{made.MassKg / 1000:0.0} t")}.", Kit.Muted, Kit.SmallPx);
    }
}
