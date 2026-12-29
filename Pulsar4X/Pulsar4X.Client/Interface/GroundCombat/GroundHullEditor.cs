using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The hull of the vehicle on the table of the unit designer (<see cref="GroundUnitDesigner"/>): how its parts are arranged, which of them the
/// player moved and to where, and its armour. The picture picks and drags the parts through it too.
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

    /// <summary>Whether the design has a hull: a soldier has none.</summary>
    public bool On { get; private set; }
    /// <summary>What the player chose; the places are those of the parts that were moved.</summary>
    public GroundCustomHullSpec Spec { get; private set; } = new();
    /// <summary>The hull as the engine made it. Null: there is nothing in it.</summary>
    public GroundCustomHullView? Made { get; private set; }
    /// <summary>How high each part was when it was last shown, by its component and number.</summary>
    Dictionary<(string Component, int Number), double> _high = new();
    int _step = 2;

    /// <summary>The part that is picked, by its slot.</summary>
    string _picked = "";
    public GroundPlacedPartView? Picked => On ? Made?.Parts.FirstOrDefault(p => p.SlotId == _picked) : null;
    /// <summary>The component that is picked when that is on the outside of the hull, which has no place to move it to: a propeller or an exhaust. Empty for none.</summary>
    public string Outside { get; private set; } = "";
    /// <summary>One was picked in the picture, and is to be shown in the sidebar.</summary>
    public bool JustPicked { get; set; }

    /// <summary>How far a part goes at a time, metres.</summary>
    public double StepM => _stepsM[_step];

    /// <summary>A soldier is on the table.</summary>
    public void StartWithout() => (On, Spec, _picked, Outside, Made, _high) = (false, new(), "", "", null, new());

    /// <param name="hull">Null: a new one.</param>
    /// <param name="flies">With wings, rotors or thrusters: it could not carry a tank's armour.</param>
    public void Start(GroundCustomHullSpec? hull, bool flies, GroundForcesView forces)
    {
        (On, Spec, _picked, Outside, Made, _high) = (true, hull ?? new(), "", "", null, new());
        if (hull != null)
            return;
        // Plain steel is open to everybody, and in games from before there was aluminium.
        string best = flies ? "aluminium" : Spec.Material;
        Spec = Spec with { Material = forces.HullMaterials.Any(m => m.Id == best && m.Locked == "") ? best : "steel" };
        if (flies)
            Armour(0);
    }

    /// <summary>What the engine made of it. The places of parts that were taken out go. True: parts that are to stay got their places, and it is to be made again with them.</summary>
    public bool Show(GroundCustomHullView? made)
    {
        var before = _high;
        Made = made;
        _high = made?.Parts.ToDictionary(p => (p.Place.Component, p.Place.Number), p => p.SizeM[2]) ?? new();
        if (On && Spec.Places.Any(p => !IsThere(p)))
            Spec = Spec with { Places = Spec.Places.Where(IsThere).ToList() };
        if (!On || !Spec.KeepPlaces || made == null)
            return false;
        // One that got higher or lower still stands where it stood, or hangs where it hung under the floor. New ones stay where they were arranged.
        var places = Spec.Places.Select(p => p with { ZM = Math.Round(p.ZM + (p.ZM < 0 ? -1 : 1) * Higher(p) / 2, 3) })
            .Concat(made.Parts.Select(p => p.Place).Where(p => !Spec.Places.Any(o => o.Component == p.Component && o.Number == p.Number))).ToList();
        if (places.SequenceEqual(Spec.Places))
            return false;
        Spec = Spec with { Places = places };
        return true;

        double Higher(GroundPartPlace place) => before.TryGetValue((place.Component, place.Number), out double old) ? _high[(place.Component, place.Number)] - old : 0;
        bool IsThere(GroundPartPlace place) => made != null && made.Parts.Any(p => p.Place.Component == place.Component && p.Place.Number == place.Number);
    }

    public void Pick(string slot) => (_picked, Outside, JustPicked) = (slot, "", true);

    public void PickOutside(string component) => (_picked, Outside, JustPicked) = ("", component, true);

    /// <summary>Picks the first part of a kind, or none when it is not in the hull. One of them that is picked already stays.</summary>
    public void PickFirst(string component)
    {
        Outside = component;
        if (Picked?.Place.Component != component)
            _picked = Made?.Parts.FirstOrDefault(p => p.Place.Component == component)?.SlotId ?? "";
    }

    /// <summary>Puts a part somewhere, where it stays.</summary>
    public void Put(GroundPartPlace place) => Spec = Spec with { Places = Others(place).Append(place).ToList() };

    /// <summary>That very part is taken out of the design: those of its kind after it move up a number, and stay where they are.</summary>
    public void TakeOut(GroundPartPlace place)
    {
        Spec = Spec with { Places = Others(place).Select(p => p with { Number = NumberNow(p.Component, p.Number) }).ToList() };
        _high = _high.Where(h => h.Key != (place.Component, place.Number)).ToDictionary(h => (h.Key.Component, NumberNow(h.Key.Component, h.Key.Number)), h => h.Value);

        int NumberNow(string component, int number) => component == place.Component && number > place.Number ? number - 1 : number;
    }

    IEnumerable<GroundPartPlace> Others(GroundPartPlace place) => Spec.Places.Where(p => p.Component != place.Component || p.Number != place.Number);

    public void ArrangeAll() => Spec = Spec with { Places = Array.Empty<GroundPartPlace>() };

    void Armour(int i)
    {
        var a = _armours[i];
        Spec = Spec with { FrontMm = a.Front, SidesMm = a.Sides, RearMm = a.Rear, RoofMm = a.Roof, BellyMm = a.Belly };
    }

    public void Arrangement()
    {
        int style = (int)Spec.Style, engine = (int)Spec.Engine;
        Kit.Small("Layout");
        bool anew = Kit.Segmented("hull-style", ref style, _styles);
        Kit.Tip("Turret: the main gun and its crew are on top of the hull. Casemate: the gun is in the front of the hull, which is lower. Arranges all parts anew.");
        Kit.Small("Engine");
        anew |= Kit.Segmented("hull-engine", ref engine, _engines);
        Kit.Tip("Auto: in front when it carries people or cargo, who get out at the back, and otherwise at the rear. Arranges all parts anew.");
        if (anew)
            Spec = Spec with { Style = (GroundHullStyle)style, Engine = (GroundEnginePlace)engine, Places = Array.Empty<GroundPartPlace>() };
        ImGui.Spacing();
        if (Kit.Button("Re-auto-place##hull-arrange", enabled: Spec.Places.Count > 0, px: Kit.SmallPx))
            ArrangeAll();
        GroundUnitDesigner.ItemDrawn?.Invoke("re-auto-place");
        Kit.Tip(Spec.Places.Count == 0 ? "No part was moved by hand." : $"Arranges all parts anew, also the {Spec.Places.Count} that stay where they were put.");
        bool keep = Spec.KeepPlaces;
        if (ImGui.Checkbox("Keep parts in place##hull-keep", ref keep))
            Spec = Spec with { KeepPlaces = keep };
        GroundUnitDesigner.ItemDrawn?.Invoke("keep-places");
        Kit.Tip("Parts stay where they are when others are added, taken out, resized or moved. A new part goes to a free place. You can still move parts yourself, and the hull is still wrapped round them.\n"
            + "Parts that grow into one another turn red, and are not moved for you. Saved with the design. After you untick it, parts stay until Re-auto-place.");
        ImGui.Spacing();
    }

    /// <summary>Where the picked part is, to be changed.</summary>
    public void Place(GroundPlacedPartView part)
    {
        if (part.Overlaps)
            Kit.Wrapped("Another part is in the same place. Move one of the two" + (part.Moved ? ", or let this one find a free place with \"Place it automatically\"." : "."), Kit.Danger, Kit.SmallPx);
        var (x, y, z) = (part.Place.XM, part.Place.YM, part.Place.ZM);
        bool Axis(string label, string tip, ref double at)
        {
            Kit.Small(label);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            bool changed = ImGui.InputDouble("##hull-" + label[0], ref at, StepM, StepM * 5, "%.2f");
            GroundUnitDesigner.ItemDrawn?.Invoke("place-" + label[0]);
            Kit.Tip(tip);
            return changed;
        }
        bool moved = Axis("X, metres to the front", "From the hull's middle, as it was first arranged. Hold ctrl for five steps at once.", ref x);
        moved |= Axis("Y, metres to the left", "From the middle.", ref y);
        moved |= Axis("Z, metres up", "From the floor.", ref z);
        if (moved)
            Put(part.Place with { XM = x, YM = y, ZM = z });
        Kit.Small("Step");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.Combo("##hull-step", ref _step, _steps, _steps.Length);
        Kit.Tip("How far a part goes with each press of a button above, and along its arrows in the picture.");
        if (Kit.Button("Place it automatically##hull-release", enabled: part.Moved, px: Kit.SmallPx))
            Spec = Spec with { Places = Others(part.Place).ToList() };
        GroundUnitDesigner.ItemDrawn?.Invoke("place-auto");
        Kit.Tip(part.Moved ? "Lets this part find its own place again. The other parts that you moved stay." : "It finds its own place already.");
        ImGui.Spacing();
    }

    public string NameOf(GroundPlacedPartView part) => part.Job != "" ? part.Job : Made!.Parts.Count(p => p.Place.Component == part.Place.Component) > 1 ? $"{part.Name} {part.Place.Number}" : part.Name;

    public void ArmourSliders(GroundForcesView forces)
    {
        static string Named(string material) => char.ToUpperInvariant(material[0]) + material[1..];
        var materials = forces.HullMaterials.Where(m => !m.OutOfSight || m.Id == Spec.Material).ToList();
        foreach (var (id, name, locked, _) in materials)
        {
            if (id != materials[0].Id)
                Kit.SameLineIfFits(120);
            if (Kit.Chip(Named(name) + (locked == "" ? "" : GroundDesignUi.NeedsResearchTag) + "##hull-material-" + id, id == Spec.Material, colour: locked == "" ? null : Kit.Warning))
                Spec = Spec with { Material = id };
            GroundUnitDesigner.ItemDrawn?.Invoke("material-" + id);
            Kit.Tip(locked);
        }
        foreach (var lacks in materials.Where(m => m.Locked != "").GroupBy(m => m.Locked))
            Kit.Wrapped($"{string.Join(", ", lacks.Select(m => Named(m.Name)))}: {lacks.Key}", lacks.Any(m => m.Id == Spec.Material) ? Kit.Warning : Kit.Muted, Kit.SmallPx);
        ImGui.Spacing();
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
