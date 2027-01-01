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
    /// <summary>What the gun mount is called in the lists of parts, where the others have their component.</summary>
    public const string MountId = "gun-mount";

    static readonly string[] _engines = { "Auto", "Rear", "Front" }, _steps = { "1 cm", "5 cm", "10 cm", "50 cm" };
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
    /// <summary>How wide and how high each part was when it was last shown, by its component and number.</summary>
    Dictionary<(string Component, int Number), (double Wide, double High)> _sizes = new();
    int _step = 2;

    /// <summary>The part that is picked, by its slot.</summary>
    string _picked = "";
    public GroundPlacedPartView? Picked => On && !MountPicked ? Made?.Parts.FirstOrDefault(p => p.SlotId == _picked) : null;
    /// <summary>The component that is picked when that is on the outside of the hull, which has no place to move it to: a propeller or an exhaust. Empty for none.</summary>
    public string Outside { get; private set; } = "";
    /// <summary>The gun mount as it was made; null when it has none.</summary>
    public GroundMountView? Mount => On ? Made?.Mount : null;
    bool _mountPicked;
    /// <summary>The whole gun mount is picked, and moves with all that is on it.</summary>
    public bool MountPicked => _mountPicked && Mount != null;
    /// <summary>The part that is taken hold of to move what is picked: that part, or the main gun of a mount.</summary>
    public GroundPlacedPartView? Handle => MountPicked ? Made!.Parts.First(p => p.SlotId == Mount!.GunSlotId) : Picked;
    public bool IsPicked(GroundPlacedPartView part) => MountPicked ? Mount!.SlotIds.Contains(part.SlotId) : part == Picked || part.Set > 0 && Picked is { } picked && IsOf(part.Place, picked.Place);
    /// <summary>The parts one by one, but for a set of tracks, which is there once.</summary>
    public IEnumerable<GroundPlacedPartView> Listed => Made?.Parts.Where(p => p.Set == 0 || p.Place.Number % 2 == 1) ?? Enumerable.Empty<GroundPlacedPartView>();
    /// <summary>One was picked in the picture, and is to be shown in the sidebar.</summary>
    public bool JustPicked { get; set; }

    /// <summary>How far a part goes at a time, metres.</summary>
    public double StepM => _stepsM[_step];

    /// <summary>A soldier is on the table.</summary>
    public void StartWithout() => (On, Spec, _picked, Outside, Made, _sizes) = (false, new(), "", "", null, new());

    /// <param name="hull">Null: a new one.</param>
    /// <param name="flies">With wings, rotors or thrusters: it could not carry a tank's armour.</param>
    public void Start(GroundCustomHullSpec? hull, bool flies, GroundForcesView forces)
    {
        (On, Spec, _picked, Outside, Made, _sizes) = (true, hull ?? new(), "", "", null, new());
        if (hull != null)
            return;
        // Plain steel is open to everybody, and in games from before there was aluminium.
        string best = flies ? "aluminium" : Spec.Material;
        Spec = Spec with { Material = forces.HullMaterials.Any(m => m.Id == best && m.Locked == "") ? best : "steel" };
        if (flies)
            Armour(0);
    }

    /// <summary>What the engine made of it. The places of parts that were taken out go. True: some got other places, and it is to be made again with them.</summary>
    public bool Show(GroundCustomHullView? made)
    {
        var before = _sizes;
        Made = made;
        _sizes = made?.Parts.ToDictionary(p => (p.Place.Component, p.Place.Number), p => (p.SizeM[1], p.SizeM[2])) ?? new();
        if (On && Spec.Places.Any(p => !IsThere(p)))
            Spec = Spec with { Places = Spec.Places.Where(IsThere).ToList() };
        if (!On || made == null)
            return false;
        // A track that the player moved gets wider and narrower on its outside. Where parts are to stay, one that got higher or lower still stands where it stood, or hangs where it hung under the
        // floor, and new ones stay where they were arranged.
        var places = Spec.Places.Select(p => SetOf(p) > 0 ? p with { YM = Math.Round(p.YM + (p.YM < 0 ? -1 : 1) * Grown(p).Wide / 2, 3) }
            : Spec.KeepPlaces ? p with { ZM = Math.Round(p.ZM + (p.ZM < 0 ? -1 : 1) * Grown(p).High / 2, 3) } : p).ToList();
        if (Spec.KeepPlaces)
            places.AddRange(made.Parts.Select(p => p.Place).Where(p => !Spec.Places.Any(o => o.Component == p.Component && o.Number == p.Number)));
        if (places.SequenceEqual(Spec.Places))
            return false;
        Spec = Spec with { Places = places };
        return true;

        (double Wide, double High) Grown(GroundPartPlace place) => before.TryGetValue((place.Component, place.Number), out var old) && _sizes[(place.Component, place.Number)] is var now ? (now.Wide - old.Wide, now.High - old.High) : (0, 0);
        bool IsThere(GroundPartPlace place) => made != null && made.Parts.Any(p => p.Place.Component == place.Component && p.Place.Number == place.Number);
    }

    public void Pick(string slot) => (_picked, _mountPicked, Outside, JustPicked) = (slot, false, "", true);

    public void PickOutside(string component) => (_picked, _mountPicked, Outside, JustPicked) = ("", false, component, true);

    public void PickMount() => (_picked, _mountPicked, Outside) = ("", true, "");

    /// <summary>Picks the first part of a kind, or none when it is not in the hull. One of them that is picked already stays.</summary>
    public void PickFirst(string component)
    {
        (_mountPicked, Outside) = (false, component);
        if (Picked?.Place.Component != component)
            _picked = Made?.Parts.FirstOrDefault(p => p.Place.Component == component)?.SlotId ?? "";
    }

    /// <summary>Which set of its component a track is in, from 1; 0 for any other part.</summary>
    int SetOf(GroundPartPlace place) => Made?.Parts.FirstOrDefault(p => p.Place.Component == place.Component && p.Place.Number == place.Number)?.Set ?? 0;

    /// <summary>It is that very part, or the other track of its set.</summary>
    bool IsOf(GroundPartPlace place, GroundPartPlace part) => place.Component == part.Component && (place.Number == part.Number || SetOf(part) is > 0 and var set && (place.Number + 1) / 2 == set);

    /// <summary>Puts a part somewhere, where it stays, and the other track of a set opposite to it.</summary>
    public void Put(GroundPartPlace place)
    {
        HoldCrew();
        var places = Others(place).Append(place);
        if (SetOf(place) > 0)
            places = places.Append(place with { Number = place.Number % 2 == 1 ? place.Number + 1 : place.Number - 1, YM = -place.YM });
        Spec = Spec with { Places = places.ToList() };
    }

    /// <summary>Moves what is picked: a part, or the gun mount with all that is on it.</summary>
    /// <param name="to">Where its <see cref="Handle"/> goes.</param>
    public void MoveTo(GroundPartPlace to)
    {
        if (!MountPicked)
        {
            Put(to);
            return;
        }
        var from = Handle!.Place;
        foreach (var part in Made!.Parts.Where(IsPicked).Select(p => p.Place).ToList())
            Put(part with { XM = Math.Round(part.XM + to.XM - from.XM, 3), YM = Math.Round(part.YM + to.YM - from.YM, 3), ZM = Math.Round(part.ZM + to.ZM - from.ZM, 3) });
    }

    /// <summary>What is picked finds its own place again.</summary>
    void Release() => Spec = Spec with { Places = Spec.Places.Where(p => !Made!.Parts.Any(o => IsPicked(o) && o.Place.Component == p.Component && o.Place.Number == p.Number)).ToList() };

    /// <summary>The mount as the player has it.</summary>
    GroundGunMount Own => Spec.Mounts is [var own, ..] ? own : new() { ArcDeg = Mount!.ArcDeg };

    IReadOnlyList<GroundMountCrew> CrewOnMount => Made!.Parts.Where(p => Mount!.SlotIds.Contains(p.SlotId) && p.IsCrew).Select(p => new GroundMountCrew(p.Place.Component, p.Place.Number)).ToList();

    /// <summary>Once a part is moved, whoever is on the mount stays on it, wherever they go.</summary>
    void HoldCrew()
    {
        if (Mount != null && Own.Crew == null)
            Spec = Spec with { Mounts = new[] { Own with { Crew = CrewOnMount } } };
    }

    /// <summary>That very part is taken out of the design, or the whole set of a track: those of its kind after it move up a number, and stay where they are.</summary>
    public void TakeOut(GroundPartPlace place)
    {
        var (first, many) = SetOf(place) is > 0 and var set ? (2 * set - 1, 2) : (place.Number, 1);
        Spec = Spec with { Places = Others(place).Select(p => p with { Number = NumberNow(p.Component, p.Number) }).ToList() };
        _sizes = _sizes.Where(s => s.Key.Component != place.Component || s.Key.Number < first || s.Key.Number >= first + many).ToDictionary(s => (s.Key.Component, NumberNow(s.Key.Component, s.Key.Number)), s => s.Value);
        if (Spec.Mounts is [{ Crew: { } crew } mount, ..])
            Spec = Spec with { Mounts = new[] { mount with { Crew = crew.Where(c => c.Component != place.Component || c.Number != place.Number).Select(c => c with { Number = NumberNow(c.Component, c.Number) }).ToList() } } };

        int NumberNow(string component, int number) => component == place.Component && number > first ? number - many : number;
    }

    IEnumerable<GroundPartPlace> Others(GroundPartPlace place) => Spec.Places.Where(p => !IsOf(p, place));

    public void ArrangeAll() => Spec = Spec with { Places = Array.Empty<GroundPartPlace>() };

    void Armour(int i)
    {
        var a = _armours[i];
        Spec = Spec with { FrontMm = a.Front, SidesMm = a.Sides, RearMm = a.Rear, RoofMm = a.Roof, BellyMm = a.Belly };
    }

    public void Arrangement()
    {
        int engine = (int)Spec.Engine;
        Kit.Small("Engine");
        if (Kit.Segmented("hull-engine", ref engine, _engines))
            Spec = Spec with { Engine = (GroundEnginePlace)engine, Places = Array.Empty<GroundPartPlace>() };
        Kit.Tip("Auto: in front when it carries people or cargo, who get out at the back, and otherwise at the rear. Arranges all parts anew.");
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

    /// <summary>What the gun mount is, in a few words.</summary>
    public string MountText => Mount is not { } mount ? "" : (mount.Casemate ? "Casemate" : "Turret") + (mount.ArcDeg >= 360 ? ", all round" : $", {mount.ArcDeg:0}° arc");

    /// <summary>The settings of the gun mount: how far it turns, and who is on it.</summary>
    public void MountSettings()
    {
        var mount = Mount!;
        Kit.Wrapped("The guns are on it, and those of the crew that you choose. Moved as a whole, they all go with it.", Kit.Muted, Kit.SmallPx);
        Kit.Small("Firing arc");
        float arc = (float)mount.ArcDeg;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        bool turned = DotSlider.SliderFloat("##hull-arc", ref arc, (float)mount.LeastArcDeg, 360, "%.0f°", ImGuiSliderFlags.AlwaysClamp);
        GroundUnitDesigner.ItemDrawn?.Invoke("mount-arc");
        Kit.Tip($"How far the gun turns, to both sides together. Up to {mount.CasemateArcDeg:0}° it is a casemate, built into the hull, which is lower. Wider, it is a turret with armour of its own. "
            + "For an enemy outside the arc the whole vehicle turns. A wider arc needs a heavier ring and drive, and the more so for a heavy gun.");
        foreach (var (name, degrees) in new[] { ("Turret", 360.0), ("Limited turret", 120), ("Casemate", mount.CasemateArcDeg) })
        {
            if (name != "Turret")
                Kit.SameLineIfFits(110);
            if (Kit.Chip(name + "##hull-mount", mount.ArcDeg == degrees))
                (arc, turned) = ((float)degrees, true);
            GroundUnitDesigner.ItemDrawn?.Invoke("mount-" + name);
        }
        if (turned)
            Spec = Spec with { Mounts = new[] { Own with { ArcDeg = Math.Round(arc) } } };
        Kit.Wrapped($"{MountText}. Its bearing{(mount.Casemate ? "" : ", ring")} and drive weigh {mount.MassKg:0} kg.", Kit.Muted, Kit.SmallPx);
        Kit.Small("Crew on it");
        foreach (var one in Made!.Parts.Where(p => p.IsCrew))
        {
            bool on = mount.SlotIds.Contains(one.SlotId);
            if (ImGui.Checkbox($"{NameOf(one)}##mount-{one.SlotId}", ref on))
            {
                var who = new GroundMountCrew(one.Place.Component, one.Place.Number);
                Spec = Spec with { Mounts = new[] { Own with { Crew = on ? CrewOnMount.Append(who).ToList() : CrewOnMount.Where(c => c != who).ToList() } } };
            }
            GroundUnitDesigner.ItemDrawn?.Invoke("mount-" + one.SlotId);
        }
        Kit.Wrapped("The driver is one who is not on it. The others are gunner, loader and commander, in this order.", Kit.Muted, Kit.SmallPx);
        ImGui.Spacing();
    }

    /// <summary>Where the picked part is, or the gun of the picked mount, to be changed.</summary>
    public void Place(GroundPlacedPartView part)
    {
        if (part.Overlaps)
            Kit.Wrapped("Another part is in the same place. Move one of the two" + (part.Moved ? ", or let this one find a free place with \"Place it automatically\"." : "."), Kit.Danger, Kit.SmallPx);
        bool track = part.Set > 0;
        int side = track && part.Place.YM < 0 ? -1 : 1;
        var (x, y, z) = (part.Place.XM, side * part.Place.YM, part.Place.ZM);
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
        moved |= track ? Axis("Y, metres out from the middle", "The same on both sides. Tracks that are in line with one another stand beside the hull. When two are side by side, or one is moved in under the hull, all are under it and it stands on them.", ref y)
            : Axis("Y, metres to the left", "From the middle.", ref y);
        // All tracks stand on the same ground.
        moved |= !track && Axis("Z, metres up", "From the floor.", ref z);
        if (moved)
            MoveTo(part.Place with { XM = x, YM = side * Math.Max(track ? 0 : double.NegativeInfinity, y), ZM = z });
        Kit.Small("Step");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.Combo("##hull-step", ref _step, _steps, _steps.Length);
        Kit.Tip("How far a part goes with each press of a button above, and along its arrows in the picture.");
        if (Kit.Button("Place it automatically##hull-release", enabled: part.Moved, px: Kit.SmallPx))
            Release();
        GroundUnitDesigner.ItemDrawn?.Invoke("place-auto");
        Kit.Tip(part.Moved ? "Lets this part find its own place again. The other parts that you moved stay." : "It finds its own place already.");
        ImGui.Spacing();
    }

    public string NameOf(GroundPlacedPartView part) => part.Job != "" ? part.Job : part.Set > 0 ? part.Name + (Made!.Parts.Count(p => p.Place.Component == part.Place.Component) > 2 ? $", set {part.Set}" : "")
        : Made!.Parts.Count(p => p.Place.Component == part.Place.Component) > 1 ? $"{part.Name} {part.Place.Number}" : part.Name;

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
