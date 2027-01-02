using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Client;

/// <summary>
/// The 3D view in the ground unit designer: the model that the damage engine shoots at (<see cref="GroundDesignPreview"/>), from outside,
/// cut open or see-through, and single shots of the test fire going into it. It needs the game itself, so it lives in this executable and
/// hooks into the designer (<see cref="GroundUnitDesigner.Picture"/>).
/// </summary>
public sealed partial class GroundDesignViewer : GroundUnitDesigner.IPicture
{
    public enum Look { Outside, Cutaway, SeeThrough }
    /// <summary>What the colour of the armour says: its thickness, the thickness that a shot from the camera meets, or where it is.</summary>
    public enum Paint { Thickness, FromHere, Places }

    static readonly string[] _looks = { "Outside", "Cutaway", "See-through" }, _paints = { "Thickness", "As seen from here", "Areas" }, _outsidePaints = { "Paint", "Thickness", "As seen from here", "Areas" }, _cuts = { "Lengthways", "Across" },
        _aspects = { "Front", "Side", "Rear", "Above" };
    static readonly Vector3[] _palette =
    {
        new(0.72f, 0.80f, 0.90f), new(0.98f, 0.72f, 0.25f), new(0.30f, 0.85f, 0.70f), new(0.85f, 0.50f, 0.95f), new(0.95f, 0.45f, 0.40f), new(0.45f, 0.65f, 1f), new(0.70f, 0.90f, 0.35f),
        new(1f, 0.65f, 0.75f),
    };
    static readonly uint _background = XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1);

    readonly XRayRenderer _xray = new();
    readonly XRayRaster _raster = new();
    readonly XRayOptions _options = new() { ShowBulkheads = false };
    readonly XRayCamera _camera = new() { FovDeg = 35 };
    object? _built;
    (bool Person, bool CustomHull, float SizeM, float Shape)? _framed;

    Game? _game;
    string _engine = "";
    /// <summary>The design that is shown.</summary>
    GroundDesignSpec? _spec;
    /// <summary><see cref="GroundForcesSource.KitSaves"/> when it was made: a weapon of it may be another now.</summary>
    int _kitSaves;
    GroundCustomHullSpec? _customHull;
    /// <summary>The middle of the custom hull that is shown, from where its places are counted: the picture stays where it is when that moves.</summary>
    Vector3 _middle;
    /// <summary>The arrow that is dragged: its axis, what it is on the screen for a metre, and where the pointer and the part were.</summary>
    (Vector3 Axis, Vector2 PerMetre, Vector2 Pointer, GroundPartPlace From)? _drag;
    Vector2 _pressedAt;
    GroundDesignPreview? _preview;
    string _problem = "";

    public Look Looks { get; set; }
    public Paint Paints { get; set; }
    /// <summary>Cut across, not lengthways, and how far from the middle: -1 to 1.</summary>
    public bool Across { get; set; }
    float _slide;
    bool _gear = true;
    /// <summary>How strong the lines are that show what the cutaway takes off: as in the see-through view.</summary>
    internal float CutAwayAlpha = 0.35f;
    GroundForcesView _forces = GroundForcesView.None("");
    /// <summary>How tall the crew and the soldiers on the benches are.</summary>
    float _personM = 1.8f;
    /// <summary>What the weapons and engines are drawn as, by their slot: the same figures as in the kit designer.</summary>
    Dictionary<string, IReadOnlyList<XRayRenderer.ModuleTri>> _figures = new();
    /// <summary>Those of the model before, whose lists are filled again: while a part is dragged there is a new model in every frame.</summary>
    Dictionary<string, IReadOnlyList<XRayRenderer.ModuleTri>> _oldFigures = new();
    /// <summary>The components that are on the outside of the hull, by the slots of their figures.</summary>
    readonly Dictionary<string, GroundComponentBlueprint> _outside = new();

    // The model that is drawn, with its gear or without, and the colours of its places and materials.
    ReplayModel3D? _bare;
    bool _bareGear;
    /// <summary>Of the gear on the outside of the hull, by its slots, what is on the side that is cut away: it goes with its armour.</summary>
    string _gone = "";
    DamageReplay? _drawn;
    List<string> _places = new(), _materials = new();

    /// <summary>0: the other design's shots at this one. 1: the other way round.</summary>
    int _way;
    int _aspect;
    string _round = "", _against = "";
    Task<(GroundTestShot? Shot, string Problem)>? _firing;
    GroundTestShot? _shot;
    string _shotProblem = "";
    float _played;
    bool _playing;

    public XRayCamera Camera => _camera;
    public GroundTestShot? Shot => _shot;
    public GroundDesignPreview? Shown => _shot?.Target ?? _preview;

    /// <summary>Draws it, over all the room there is.</summary>
    /// <param name="against">The other design of the test fire.</param>
    /// <param name="hull">Of a vehicle, whose parts can be picked and moved here.</param>
    void GroundUnitDesigner.IPicture.Draw(GroundDesignSpec spec, string against, GroundHullEditor hull, GroundForcesView forces)
    {
        if (GameLifecycle.Instance?.Game is not { } game)
            return;
        _forces = forces;
        string engine = game.Settings.DamageEngineId ?? "";
        // It looks the same on every world.
        if (_game != game || _engine != engine || _spec == null || _kitSaves != GroundForcesSource.KitSaves || !GroundUnitDesigner.Same(_spec with { World = spec.World }, spec))
        {
            // The parts of a vehicle are what is to be seen.
            if (_customHull == null && spec.CustomHull != null && Looks == Look.Outside)
                Looks = Look.Cutaway;
            (_game, _engine, _spec, _customHull, _kitSaves) = (game, engine, spec, spec.CustomHull, GroundForcesSource.KitSaves);
            _personM = (float)game.GroundCombat.CrewHeightM(GameLifecycle.Instance.PlayerFaction);
            var design = game.GroundCombat.Draft(spec);
            _preview = game.GroundCombat.Preview(design, out _problem);
            var middle = design.CustomHull is { MiddleM: var m } ? new Vector3((float)m[0], (float)m[1], (float)m[2]) : Vector3.Zero;
            _camera.Target += _middle - middle;
            _middle = middle;
            ClearShot();
        }
        if (_against != against)
        {
            _against = against;
            ClearShot();
        }
        if (_firing is { IsCompleted: true } done)
        {
            _firing = null;
            (_shot, _shotProblem) = done.IsFaulted ? (null, done.Exception!.GetBaseException().Message) : done.Result;
            (_played, _playing) = (0, true);
            if (_shot != null && Looks == Look.Outside)
                Looks = Look.SeeThrough;
        }
        if (_playing)
        {
            // A shot is over in a thousandth of a second: slowed down to a few.
            _played += ImGui.GetIO().DeltaTime / 3;
            if (_played >= 1)
                (_played, _playing) = (1, false);
        }

        if (Shown is not { } shown)
        {
            Kit.Empty("ground-preview-none", Kit.Glyph.Wrench, "Nothing to see yet", _customHull != null ? "Add its components, and the hull is wrapped round them." : _problem);
            return;
        }
        Toolbar(shown);
        var notes = new List<string>();
        if (shown.Missing.Length > 0)
            notes.Add("Not in the picture: " + shown.Missing);
        if (!shown.Exact)
            notes.Add("Only its shape: the damage engine in use fights on a flat plan and has no 3D armour to show.");
        var room = ImGui.GetContentRegionAvail();
        Canvas(shown, hull, new Vector2(room.X, MathF.Max(160, room.Y - notes.Count * 40)));
        foreach (string note in notes)
            Kit.Wrapped(note, Kit.Warning, Kit.SmallPx);
    }

    void ClearShot() => (_shot, _firing, _shotProblem, _playing) = (null, null, "", false);

    void Toolbar(GroundDesignPreview shown)
    {
        bool canBePainted = CanBePainted(shown);
        int look = (int)Looks, paint = !canBePainted ? (int)Paints : Painted ? 0 : 1 + (int)Paints, cut = Across ? 1 : 0;
        if (Kit.Segmented("preview-look", ref look, _looks))
            Looks = (Look)look;
        foreach (var (name, yaw, pitch) in new[] { ("Front", 0f, 4f), ("Side", 90f, 4f), ("Rear", 180f, 4f), ("Top", 90f, 84f) })
        {
            Kit.SameLineIfFits(60);
            if (Kit.Chip(name + "##preview-view", false))
                _camera.SetView(yaw, pitch);
        }
        if (shown.Exact)
        {
            if (Kit.Segmented("preview-paint", ref paint, canBePainted ? _outsidePaints : _paints))
            {
                Painted = canBePainted ? paint == 0 : Painted;
                if (!canBePainted || paint > 0)
                    Paints = (Paint)(canBePainted ? paint - 1 : paint);
            }
            Kit.Tip((canBePainted ? "Paint: how it looks in the field. The others show the armour that is shot at. " : "") + "Thickness: all layers together, square on. As seen from here: what a shot from where you look has to go through, which is more where the armour slopes away from you.");
        }
        if (shown.Gear.Count > 0 || !shown.Target.IsPerson)
        {
            if (shown.Exact)
                Kit.SameLineIfFits(120, 12);
            Kit.Toggle("preview-gear", "Part models", ref _gear);
            Kit.Tip("Weapons and engines as in the Ground Kit Designer, running gear, legs, rotors, fan pods and wings, the crew and the soldiers on the benches, and what a soldier has on him. Without them: the plain blocks that the damage engine shoots at. It is not told of barrels, wheels and what a soldier holds, and nothing hits them.");
        }
        if (!shown.Exact || Looks != Look.Cutaway)
            return;
        if (Kit.Segmented("preview-cut", ref cut, _cuts))
            (Across, _slide) = (cut == 1, 0);
        Kit.Tip("The cut faces you: turn the view to cut it another way. The lines show the part of the hull that is cut away.");
        Kit.SameLineIfFits(140);
        ImGui.SetNextItemWidth(140);
        DotSlider.SliderFloat("##preview-slide", ref _slide, -0.95f, 0.95f, "");
        Kit.Tip("Moves the cut.");
    }

    // ----- the picture -----

    static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

    /// <summary>The half of the pilot of power armour that the cutaway leaves: 1 for the left, -1 for the right, and 0 for none, when it is not cut from the side.</summary>
    float PilotHalf(GroundDesignPreview shown) => shown.Powered && Looks == Look.Cutaway ? -CutPlane(shown).Normal.Y : 0;

    /// <summary>The replay that is drawn: the shot's, or one in which nothing happens.</summary>
    DamageReplay Drawn(GroundDesignPreview shown)
    {
        var replay = _shot?.Shot.Result.Replay;
        var model = replay?.Model ?? shown.Model;
        var gone = Looks == Look.Cutaway && CutPlane(shown) is var cut ? shown.Gear.Where(g => OnTheOutside(shown, g) is { Propulsion: GroundPropulsionKind.None } && Plane.DotCoordinate(cut, V((g.Min + g.Max) * 0.5)) > 0).Select(g => g.SlotId).ToHashSet() : new();
        bool dressed = Dressed(shown);
        string seen = string.Join(' ', gone) + PilotHalf(shown);
        if (_drawn == null || !ReferenceEquals(_bare, model) || _bareGear != _gear || _dressed != dressed || _gone != seen)
        {
            (_bare, _bareGear, _dressed, _gone) = (model, _gear, dressed, seen);
            (_figures, _oldFigures) = (_oldFigures, _figures);
            _figures.Clear();
            _seen.Clear();
            _wrapped.Clear();
            _outside.Clear();
            // Colours by what a part is for: an engine calls crew, limbs and tracks all structure.
            var parts = model.Modules.Select(m => m.Category != "Structure" || !shown.Target.Roles.TryGetValue(m.SlotId, out var role) ? m : m with
            {
                Category = role switch
                {
                    GroundPartRole.Crew => "Bridge", GroundPartRole.Power => "Other", GroundPartRole.Fuel => "FuelTank", GroundPartRole.Vital => "Weapon", GroundPartRole.WeaponArm => "Sensor",
                    GroundPartRole.Mobility => shown.Target.IsPerson ? "FuelTank" : "Other", _ => "Cargo",
                },
            });
            var withGear = model with { Modules = (_gear ? parts.Concat(WithFigures(shown, model, gone)) : parts).ToList() };
            // A rotor has its real blades then, and not the bar that the damage engine has for them. So have pods with fans and wings that beat. Nothing is drawn of a bulkhead here.
            if (_gear && shown.Parts.Values.Any(p => p.Blades > 0 || p.Lift == GroundLiftKind.FlappingWings))
                withGear = withGear with { Plates = model.Plates.Select(p => p.Name.Contains("rotor blade ") || p.Name.Contains("fan pod ") || p.Name.Contains("fan duct ") || p.Name.Contains("wing blade ") ? p with { Bulkhead = true } : p).ToList() };
            // Wings, tails and what hangs under a wing are seen as what they are too, without the box that is shot at. That still has its tip.
            if (_gear && !shown.Target.IsPerson)
            {
                var blocks = BlocksOf(shown, model);
                _wrapped.UnionWith(Enumerable.Range(0, model.Plates.Count).Where(i => !model.Plates[i].Bulkhead && IsWrapper(blocks[i])));
                if (_wrapped.Count > 0)
                    withGear = withGear with { Plates = withGear.Plates.Select((p, i) => _wrapped.Contains(i) ? p with { Bulkhead = true } : p).ToList() };
            }
            _drawn = replay?.Model != null ? replay with { Model = withGear } : DesignModel3D.ReplayOf(withGear);
            _places = shown.Plates.Where((_, i) => !model.Plates[i].Bulkhead).Select(p => p.Place).Distinct().ToList();
            _materials = model.Plates.Where(p => !p.Bulkhead).Select(p => p.MaterialKey).Distinct().ToList();
        }
        return _drawn;
    }

    /// <summary>The figure of a weapon or engine, from the one maker that the kit designer has too, or null for a part with no template.</summary>
    /// <param name="fitted">As it is set on this unit; null: as it comes.</param>
    GroundModel3D? FigureOf(string component, GroundComponentBlueprint? fitted = null) => ShapeOf(component, fitted) is { } shape ? GroundModel3D.MakePart(shape) : null;

    GroundPartShape? ShapeOf(string component, GroundComponentBlueprint? fitted = null)
        => _forces.Components.FirstOrDefault(c => c.Id == component) is { } part && _forces.KitTemplates.Concat(_forces.Fittings).FirstOrDefault(t => t.Id == (part.Template != "" ? part.Template : part.Fitting)) is { } template
            ? GroundPartShape.Of(template, fitted?.TemplateValues ?? part.TemplateValues, fitted?.SizeM ?? part.SizeM, part.NeedsPower) : null;

    /// <summary>
    /// Finds the figure of each weapon and engine, and puts it where that is. The gear of the preview, in which a guessed barrel gives way to the
    /// figure of its gun: only the room that it takes is left of that, so that all of it comes into the picture.
    /// </summary>
    /// <param name="gone">What is not to be seen.</param>
    List<ReplayModule3D> WithFigures(GroundDesignPreview shown, ReplayModel3D model, HashSet<string> gone)
    {
        var gear = shown.Gear.Where(g => !gone.Contains(g.SlotId)).ToList();
        bool flies = Flies(shown);
        bool naval = IsNaval(shown);
        var side = _dressed && flies ? _airColour : _dressed && naval ? _navalColour : GroundPartPicture.PartColour;
        void Put(string slot, string gearSlot, GroundModel3D figure, Func<Vector3, Vector3> turn, Vector3 at, bool camouflaged = false)
        {
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            var faces = _oldFigures.Remove(slot, out var old) && old is List<XRayRenderer.ModuleTri> list ? list : new();
            faces.Clear();
            faces.EnsureCapacity(figure.Faces.Count);
            foreach (var f in figure.Faces)
            {
                Vector3 a = turn(f.A) + at, b = turn(f.B) + at, c = turn(f.C) + at;
                var face = new XRayRenderer.ModuleTri(a, b, c, turn(f.Normal), GroundModel3D.Colour(f.Paint, side));
                if (camouflaged && f.Paint == GroundPaint.Side)
                    Camouflage(face, flies, faces, shown.Target.IsPerson ? SoldierPatches : 1);
                else
                    faces.Add(face);
                (low, high) = (Vector3.Min(low, Vector3.Min(a, Vector3.Min(b, c))), Vector3.Max(high, Vector3.Max(a, Vector3.Max(b, c))));
            }
            gear.RemoveAll(g => g.SlotId == gearSlot);
            _figures[gearSlot] = Array.Empty<XRayRenderer.ModuleTri>();
            _figures[slot] = faces;
            // A figure with no face, such as the skin of an aircraft whose round body is there for all its plates, has no box: from MaxValue to MinValue it would send the camera far away.
            if (faces.Count > 0)
                gear.Add(new ReplayModule3D(gearSlot, slot, "Other", new Vec3d(low.X, low.Y, low.Z), new Vec3d(high.X, high.Y, high.Z), 1));
        }
        if (shown.Target.IsPerson)
        {
            // He lies along X, looking up along Z.
            static Vector3 Lying(Vector3 v) => new(v.Z, v.Y, v.X);
            if (_dressed)
            {
                var inHands = ShapeOf(shown.Weapon) is { Carried: true } shape ? shape : null;
                GroundModel3D soldier;
                GroundModel3D? inHand, onMount = null;
                if (shown.Powered)
                    (soldier, inHand, onMount) = GroundModel3D.MakePowerArmour(LookOf(shown), PoweredLookOf(shown), inHands, ShapeOf(shown.Mounted), _personM);
                else
                    (soldier, inHand) = GroundModel3D.MakeInfantry(LookOf(shown), inHands, _personM);
                // A weapon that has no figure stays the plain one.
                gear.RemoveAll(g => g.SlotId is not ("gear.weapon" or "gear.mounted"));
                Put("gear.exterior.soldier", "gear.exterior.soldier", soldier, Lying, Vector3.Zero, true);
                if (inHand != null)
                    Put("gear.weapon", "gear.weapon", inHand, Lying, Vector3.Zero);
                if (onMount != null)
                    Put("gear.mounted", "gear.mounted", onMount, Lying, Vector3.Zero);
                foreach (var part in model.Modules)
                    _seen[part.SlotId] = Array.Empty<XRayRenderer.ModuleTri>();
                return gear;
            }
            // The butt of the weapon is where the preview has the middle of it.
            if (gear.FirstOrDefault(g => g.SlotId == "gear.weapon") is { } held && FigureOf(shown.Weapon) is { } weapon)
                Put("gear.weapon", "gear.weapon", weapon, Lying, new Vector3((float)(held.Min.X + held.Max.X) / 2 - weapon.Muzzle.Z, (float)(held.Min.Y + held.Max.Y) / 2, (float)held.Min.Z + 0.28f));
            // The pilot stands on the soles in the shell, round the legs that are shot at. Of the figure there is the half that a cut from the side leaves.
            if (PilotHalf(shown) is not 0 and var half && model.Modules.FirstOrDefault(m => shown.Target.Roles.GetValueOrDefault(m.SlotId) == GroundPartRole.Mobility) is { } leg)
                Put("gear.pilot", "gear.pilot", GroundModel3D.MakePilot(_personM, half), Lying, new Vector3(0.05f + _personM / 2, 0, (float)(leg.Min.Z + leg.Max.Z) / 2));
            // The machines of power armour are as large as the blocks that are shot at.
            foreach (var machine in model.Modules.Where(m => shown.Target.Roles.GetValueOrDefault(m.SlotId) == GroundPartRole.Power))
            {
                var size = V(machine.Max - machine.Min);
                Put(machine.SlotId, "gear." + machine.SlotId, machine.SlotId == GroundPowerArmour.PackSlot ? GroundModel3D.MakePowerPack(size) : GroundModel3D.MakeActuator(size.X, size.Y), Lying, V((machine.Min + machine.Max) * 0.5));
            }
            if (gear.FirstOrDefault(g => g.SlotId == "gear.mounted") is { } mount && FigureOf(shown.Mounted) is { } gun)
                Put("gear.mounted", "gear.mounted", gun, Lying, V((mount.Min + mount.Max) * 0.5) - Lying(gun.Muzzle) / 2);
            return gear;
        }
        foreach (var slot in shown.Target.Scene.Modules!)
            if (model.Modules.FirstOrDefault(m => m.SlotId == slot.SlotId) is { } part && FigureOf(slot.DesignId, shown.Parts.GetValueOrDefault(slot.SlotId)) is { } figure)
                Put(slot.SlotId, "gear." + slot.SlotId, figure, v => v, V((part.Min + part.Max) * 0.5));
        foreach (var (slot, part) in shown.Parts)
            if (model.Modules.FirstOrDefault(m => m.SlotId == slot) is { } module && FittedFigureOf(shown, part, module, gear.FirstOrDefault(g => g.SlotId == "gear." + slot)) is var (fitted, at))
                Put(slot, "gear." + slot, fitted, v => v, at, _dressed && part.Lift == GroundLiftKind.Wings);
        if (gear.FirstOrDefault(g => g.SlotId == "gear.tail-rotor") is { } tail)
            Put(tail.SlotId, tail.SlotId, GroundModel3D.MakeTailRotor((float)(tail.Max.Z - tail.Min.Z) / 2, 1), v => v, V((tail.Min + tail.Max) * 0.5));
        foreach (var room in gear.ToList())
            if (OnTheOutside(shown, room) is { } part)
            {
                var size = V(room.Max - room.Min);
                _outside[room.SlotId] = part;
                Put(room.SlotId, room.SlotId, part.Propulsion switch
                {
                    GroundPropulsionKind.Propeller => GroundModel3D.MakePropeller(size, part.Blades, size.X - (float)part.SizeM[0] is > 0.01f and var nacelle ? nacelle : 0),
                    GroundPropulsionKind.ThrustFan => GroundModel3D.MakeThrustFan(size, part.Blades, room.Min.Y + room.Max.Y < 0 ? -1 : 1),
                    GroundPropulsionKind.SwimDrive => room.SlotId.EndsWith(".vane") ? GroundModel3D.MakeTrimVane(size) : GroundModel3D.MakeWaterjet(size),
                    GroundPropulsionKind.JetExhaust => GroundModel3D.MakeExhaust(size, part.Afterburner),
                    _ => GroundModel3D.MakeDischargers(size, part.SelfSmokeCharges, room.Min.Y + room.Max.Y < 0 ? -1 : 1),
                }, v => v, V((room.Min + room.Max) * 0.5));
            }
        foreach (var (name, figure) in ExteriorOf(shown, model))
            Put("gear.exterior." + name, "gear.exterior." + name, figure, v => v, Vector3.Zero, _dressed && !naval);
        if (_dressed)
            LeaveOutWhatIsInside(shown, model);
        return gear;
    }

    /// <summary>The part on the outside of the hull that gear is of, or null.</summary>
    static GroundComponentBlueprint? OnTheOutside(GroundDesignPreview shown, ReplayModule3D gear)
        => shown.Parts.Values.FirstOrDefault(p => p.Outside && gear.SlotId.StartsWith($"gear.{p.UniqueID}."));

    /// <summary>The figure of a part that is adjusted on the unit, as it is on this one, and where its middle goes. Null for any other part, which is drawn as its plain block.</summary>
    /// <param name="room">What the preview has for it outside the hull, or null.</param>
    (GroundModel3D Figure, Vector3 At)? FittedFigureOf(GroundDesignPreview shown, GroundComponentBlueprint part, ReplayModule3D module, ReplayModule3D? room)
    {
        Vector3 at = V((module.Min + module.Max) * 0.5), size = V(module.Max - module.Min), outside = room == null ? default : V((room.Min + room.Max) * 0.5), across = room == null ? default : V(room.Max - room.Min);
        int left = at.Y < 0 ? -1 : 1;
        (float, float)? roof = room == null ? null : ((float)room.Min.Z - at.Z, (float)room.Max.Z - at.Z);
        // Of a weapon that drops or launches it, ammunition has the look.
        GroundPartShape? Launcher() => shown.Parts.Values.Where(p => p.Kind == GroundComponentKind.Gun && p.AlsoFires.Prepend(p.Round).Contains(part.Round)).Select(p => ShapeOf(p.UniqueID)).FirstOrDefault(s => s?.Kind is GroundPartForm.Launcher or GroundPartForm.Rack or GroundPartForm.Pod);
        // How far a post of the crew is over what is under it, or over the floor of the hull, where the lowest of them are.
        float Over() => (float)(module.Min.Z - shown.Model.Modules.Where(m => m.Max.Z < module.Min.Z + 0.01 && m.Min.X < at.X && m.Max.X > at.X && m.Min.Y < at.Y && m.Max.Y > at.Y).Select(m => m.Max.Z)
            .Append(shown.Model.Modules.Where(m => shown.Parts.GetValueOrDefault(m.SlotId)?.Kind == GroundComponentKind.Crew).Min(m => m.Min.Z)).Max());
        // Neighbours turn opposite ways: those of the same kind, in the order in which they stand round their middle.
        bool Reverse()
        {
            var same = shown.Model.Modules.Where(m => shown.Parts.GetValueOrDefault(m.SlotId)?.Lift == part.Lift).Select(m => (m.SlotId, At: V((m.Min + m.Max) * 0.5))).ToList();
            var middle = same.Aggregate(Vector3.Zero, (s, m) => s + m.At) / same.Count;
            return same.OrderBy(m => MathF.Round(MathF.Atan2(m.At.Y - middle.Y, m.At.X - middle.X), 2)).ToList().FindIndex(m => m.SlotId == module.SlotId) % 2 == 1;
        }
        // The front pair of beating wings reaches ahead, the last one to the rear, and those between them straight out.
        float Sweep()
        {
            var pairs = shown.Model.Modules.Where(m => shown.Parts.GetValueOrDefault(m.SlotId)?.Lift == GroundLiftKind.FlappingWings).Select(m => (float)(m.Min.X + m.Max.X) / 2).ToList();
            return pairs.Max() - pairs.Min() < 0.1f ? 0 : 0.36f * ((at.X - pairs.Min()) / (pairs.Max() - pairs.Min()) - 0.5f);
        }
        return part switch
        {
            { Legs: > 0 } when room != null => (GroundModel3D.MakeLegs(across, part.Legs, part.Legs < 2 ? 0 : (across.X - 1.2f * (float)GroundGoing.FootLongM(part.LegM)) / (part.Legs - 1), at.Z - (float)room.Min.Z, (float)GroundGoing.FootLongM(part.LegM), left), outside),
            { Mobility: GroundMobility.Boat } when room != null => (part.Blades > 0 ? GroundModel3D.MakeMarinePropeller(across, part.Blades) : GroundModel3D.MakeWaterjet(across), outside),
            { Mobility: GroundMobility.Hover } when room != null => (GroundModel3D.MakeSkirt(across), outside),
            { Kind: GroundComponentKind.RunningGear, Wheels: > 1 } when room != null => (GroundModel3D.MakeTrack(across, part.Wheels, (float)part.WheelM, left, (float)part.TrackStretch, GroundDesignPreview.ReturnRollers(part)), outside),
            { Kind: GroundComponentKind.RunningGear, Wheels: 1, WheelWideM: > 0 } when room != null => (GroundModel3D.MakeAxle(across.Y, (float)part.WheelM, (float)part.WheelWideM), outside),
            { Kind: GroundComponentKind.RunningGear, Wheels: 1 } when room != null => (GroundModel3D.MakeWheel((float)part.WheelM, across.Y, left), outside),
            { Lift: GroundLiftKind.Wings } => (WingFigure(shown, part, at, size, MathF.Abs(at.Y) < 0.01f ? 0 : left), at),
            { Lift: GroundLiftKind.Rotors } when room != null => (GroundModel3D.MakeRotor(size, (float)part.BladeM, part.Blades > 0 ? part.Blades : 4, outside.Z - at.Z, Reverse()), at),
            { Lift: GroundLiftKind.FanPods } when room != null => (GroundModel3D.MakeFanPod(across, size, (float)part.BladeM, part.Blades > 0 ? part.Blades : 5, left, Reverse()), at),
            { Lift: GroundLiftKind.FlappingWings } when room != null => (GroundModel3D.MakeBeatingWing(size, (float)part.BladeM, across.X, Sweep(), 0.2f + 0.3f * Sweep(), left), at),
            { Lift: GroundLiftKind.Thrusters } => (GroundModel3D.MakeThruster(size), at),
            { Seats: > 0 } => (GroundModel3D.MakeBench(size, part.Seats, left, _personM), at),
            { DeckKg: > 0 } => (GroundModel3D.MakeVehicleDeck(size), at),
            { Kind: GroundComponentKind.Crew } => (GroundModel3D.MakeCrew(size, part.Posture, _personM, Over()), at),
            { Kind: GroundComponentKind.Ammunition, Rounds: > 0 } => Launcher() is { } weapon ? (GroundModel3D.MakeStores(size, weapon, Math.Min(part.Rounds, 40)), at)
                : part.Rounds > 40 ? (GroundModel3D.MakeBelts(size, Math.Clamp((int)MathF.Round(6 * MathF.Sqrt(part.Rounds / 100f)), 4, 24)), at) : (GroundModel3D.MakeShells(size, part.Rounds), at),
            { SupplyPoints: > 0 } => (GroundModel3D.MakeCrates(size, Math.Clamp((int)Math.Ceiling(part.SupplyPoints / 100), 1, 8)), at),
            { RationsKg: > 0 } => (GroundModel3D.MakeCrates(size, Math.Clamp((int)Math.Ceiling(part.RationsKg / 100), 1, 8)), at),
            { RepairSkill: > 0 } => (GroundModel3D.MakeRecoveryRig(size, roof), at),
            { ProcessKgPerDay: > 0 } => (GroundModel3D.MakeSpiceProcessor(size, roof), at),
            { HarvestKgPerDay: > 0 } when shown.HeadAhead != 0 => (GroundModel3D.MakeHarvesterHead(size, (float)GroundDesignPreview.HeadGapM, shown.HeadAhead), at),
            { SpotsShare: > 1 } when room != null && Flies(shown) => (GroundModel3D.MakeChinOptics(size, outside - at, across.Y / 2, part.SmokeSeeThrough > 0, GroundDesignPreview.IsRadar(part)), at),
            { SpotsShare: > 1 } or { Kind: GroundComponentKind.Equipment, PlaceErrorShare: < 1 } => (GroundModel3D.MakeOptics(size, roof, part.SmokeSeeThrough > 0, GroundDesignPreview.IsRadar(part)), at),
            _ => null,
        };
    }

    /// <summary>The thickness, mm of steel, from which the armour is drawn in the last colour. Always the same, so that two designs can be compared.</summary>
    static float Thickest(bool person) => person ? 25 : 200;

    Vector3 ColourOf(GroundDesignPreview shown, ReplayModel3D model, int i)
    {
        var info = shown.Plates[i];
        if (!shown.Exact)
            return new Vector3(0.55f, 0.65f, 0.78f);
        if (InPaint(shown))
            return Flies(shown) ? _airColour : IsNaval(shown) ? _navalColour : GroundPartPicture.PartColour;
        if (Paints == Paint.Places)
            return _palette[_places.IndexOf(info.Place) % _palette.Length];
        double steel = info.SteelMm;
        if (Paints == Paint.FromHere)
            steel /= Math.Max(0.1, Math.Abs(Facing(model, i)));
        return XRayRenderer.ThicknessColour((float)steel * 80 / Thickest(shown.Target.IsPerson));
    }

    /// <summary>
    /// The cosine between a plate's normal and the way to a far shooter where the camera looks from: 1 square on, below 0 from behind. The
    /// same all over a flat side, unlike the way to the camera itself.
    /// </summary>
    float Facing(ReplayModel3D model, int i) => Vector3.Dot(V(model.Plates[i].Normal), Vector3.Normalize(_camera.Eye - _camera.Target));

    /// <summary>The plane of the cutaway: through the hull, facing the camera.</summary>
    internal Plane CutPlane(GroundDesignPreview shown)
    {
        var hull = shown.Target.Scene.Hull!;
        var toEye = _camera.Eye - _camera.Target;
        var normal = Across ? new Vector3(MathF.Sign(toEye.X), 0, 0)
            : MathF.Abs(toEye.Y) > MathF.Abs(toEye.Z) ? new Vector3(0, MathF.Sign(toEye.Y), 0) : new Vector3(0, 0, MathF.Sign(toEye.Z));
        double x = (hull.Stations[0].XM + hull.Stations[^1].XM) / 2, half = Across ? hull.LengthM / 2 : normal.Y != 0 ? hull.Stations.Max(s => s.HalfWidthM) : hull.Stations.Max(s => s.HalfHeightM);
        return new Plane(normal, -(normal.X * (float)x + _slide * (float)half));
    }

    /// <summary>Test hook: what the weapons and engines are drawn as, by their slot.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<XRayRenderer.ModuleTri>> FiguresForTest => _figures;

    void Canvas(GroundDesignPreview shown, GroundHullEditor hull, Vector2 size)
    {
        var replay = Drawn(shown);
        var model = replay.Model!;
        bool person = shown.Target.IsPerson;
        // A change of a part leaves the view as it is; another body or hull is looked at afresh.
        // A custom hull and what a soldier carries grow and shrink all the time, so only when they no longer suit the picture. So is a picture of another shape, as while the window is laid out.
        var (min, max) = XRayRenderer.Bounds(model);
        float across = (max - min).Length(), shape = size.X / size.Y;
        if (_framed is not { } framed || (framed.Person, framed.CustomHull) != (person, _customHull != null) || shape / framed.Shape is < 0.97f or > 1.15f || (_customHull == null && !person ? framed.SizeM != across : _drag == null && across / framed.SizeM is < 0.7f or > 1.4f))
        {
            _framed = (person, _customHull != null, across, shape);
            Frame(model, person, size);
        }

        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##ground-preview", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
        var io = ImGui.GetIO();
        var arrows = _shot == null && hull.Handle is { } picked ? Arrows(model, picked) : null;
        if (hull.On && _shot == null)
            PickAndDrag(model, hull, arrows, hovered, active);
        if (active && _drag == null && io.MouseDelta != Vector2.Zero)
        {
            // As in the other 3D views and on the map.
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                _camera.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
            else
                _camera.Pan(io.MouseDelta.X, io.MouseDelta.Y);
        }
        if (hovered && io.MouseWheel != 0)
        {
            ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
            _camera.Zoom(io.MouseWheel);
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            Frame(model, person, size);

        double time = 0;
        if (_shot != null)
        {
            // From just before it hits: the way to the target is long and empty.
            double end = XRayRenderer.EndTime(replay), first = replay.Shots?.SelectMany(s => s.Events).Select(e => e.TimeS).DefaultIfEmpty(0).Min() ?? 0;
            double from = Math.Max(0, first - 0.15 * (end - first));
            time = from + (end - from) * _played;
        }
        var cut = Looks == Look.Cutaway ? CutPlane(shown) : (Plane?)null;
        var key = (model, _camera.Target, _camera.Yaw, _camera.Pitch, _camera.Distance, (origin, size), (Looks, (Paints, Painted), cut, (hull.Picked?.SlotId, hull.MountPicked)), time);
        if (!key.Equals(_built))
        {
            _built = key;
            _camera.Update(origin, size);
            _options.Cut = cut;
            _options.CutAwayAlpha = CutAwayAlpha;
            _options.ModuleMesh = slot => _seen.GetValueOrDefault(slot) ?? _figures.GetValueOrDefault(slot);
            // Lines along the edges of its flat plates would make boxes of it again.
            _options.ShowHullWire = Looks != Look.Outside || person && !_dressed;
            _options.HullAlpha = Looks == Look.SeeThrough ? 0.10f : 1;
            _options.ModuleAlpha = Looks == Look.SeeThrough ? 0.75f : 1;
            _options.PlateHidden = Looks == Look.SeeThrough ? null : i => _dressed || shown.Plates[i].Open;
            _options.PlateColour = i => ColourOf(shown, model, i);
            var colours = _shot == null && hull.On && hull.Made is { } made ? made.Parts.Where(p => p.Overlaps || hull.IsPicked(p)).ToDictionary(p => p.SlotId, p => p.Overlaps ? _overlapColour : _pickedColour) : null;
            _options.ModuleColour = colours is { Count: > 0 } ? slot => colours.TryGetValue(slot, out var colour) ? colour : null : null;
            _options.SectionColour = i => MaterialColour(model.Plates[i].MaterialKey);
            _xray.Build(_camera, replay, time, _options);
            _raster.Paint(_xray, origin, size, _background);
        }
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        if (!_raster.Draw(dl, origin))
        {
            dl.AddRectFilled(origin, origin + size, _background);
            var flags = dl.Flags;
            dl.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            _xray.Draw(dl);
            dl.Flags = flags;
        }
        // A shot has words of its own in the picture, and the report under it names the parts it hit.
        if (Looks != Look.Outside && _shot == null)
            PartNames(model, hull, arrows == null ? null : hull.Handle!.SlotId);
        if (_shot == null && hull.Mount is { } mount)
            DrawArc(model, mount, hull.MountPicked);
        if (arrows != null)
            DrawArrows(arrows, hull);
        Legend(shown, origin, size);
        Kit.TextAt(origin + new Vector2(8, 6), _shot == null ? "" : _way == 0 ? "Hit on this design" : "Hit on " + OtherName(), Kit.Text, Kit.SmallPx);
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line), 4);
        if (hovered && !active && shown.Exact && PlateAt(model, hull, io.MousePos, cut) is { } plate)
            Tooltip(shown, model, plate);
    }

    // ----- the parts of a custom hull -----

    static readonly Vector3 _pickedColour = new(1f, 0.95f, 0.45f), _overlapColour = new(1f, 0.15f, 0.12f);

    /// <summary>The three arrows of the picked part, or two of a track, from its middle to outside of it, on the screen; null when the camera is in the way.</summary>
    List<(Vector3 Axis, string Name, Vector2 From, Vector2 To, Vector2 PerMetre)>? Arrows(ReplayModel3D model, GroundPlacedPartView picked)
    {
        if (model.Modules.FirstOrDefault(m => m.SlotId == picked.SlotId) is not { } part || !_camera.Project(V((part.Min + part.Max) * 0.5), out var middle, out _))
            return null;
        var (centre, half) = (V((part.Min + part.Max) * 0.5), V((part.Max - part.Min) * 0.5));
        var arrows = new List<(Vector3, string, Vector2, Vector2, Vector2)>();
        foreach (var (axis, name) in new[] { (Vector3.UnitX, "X front"), (Vector3.UnitY, "Y left"), (Vector3.UnitZ, "Z up") })
        {
            // All tracks stand on the same ground.
            if (picked.Set > 0 && axis == Vector3.UnitZ)
                continue;
            // Longer from further away, so that there is always something to take hold of.
            float reach = Vector3.Dot(half, axis) + _camera.Distance * 0.06f;
            if (!_camera.Project(centre + axis * reach, out var tip, out _))
                return null;
            arrows.Add((axis, name, middle, tip, (tip - middle) / reach));
        }
        return arrows;
    }

    /// <summary>Left on an arrow drags the part along it, by whole steps; a click on a part picks it.</summary>
    void PickAndDrag(ReplayModel3D model, GroundHullEditor hull, List<(Vector3 Axis, string Name, Vector2 From, Vector2 To, Vector2 PerMetre)>? arrows, bool hovered, bool active)
    {
        var mouse = ImGui.GetIO().MousePos;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _pressedAt = mouse;
            // One that points at the camera is too short to be dragged by.
            if (arrows != null && hull.Handle is { } part && arrows.Where(a => (a.To - a.From).Length() > 12 && Vector2.Distance(a.To, mouse) < 12).ToList() is { Count: > 0 } near)
            {
                var arrow = near.MinBy(a => Vector2.Distance(a.To, mouse));
                _drag = (arrow.Axis, arrow.PerMetre, mouse, part.Place);
            }
        }
        if (_drag is { } drag)
        {
            if (!active)
                _drag = null;
            else
            {
                double metres = Vector2.Dot(mouse - drag.Pointer, drag.PerMetre) / drag.PerMetre.LengthSquared();
                metres = Math.Round(metres / hull.StepM) * hull.StepM;
                var to = drag.From with { XM = drag.From.XM + metres * drag.Axis.X, YM = drag.From.YM + metres * drag.Axis.Y, ZM = drag.From.ZM + metres * drag.Axis.Z };
                if (metres != 0 || hull.Spec.Places.Any(p => p.Component == to.Component && p.Number == to.Number))
                    hull.MoveTo(to);
            }
        }
        else if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && Vector2.Distance(mouse, _pressedAt) < 4 && PartAt(model, hull, mouse) is { } slot)
        {
            if (_outside.TryGetValue(slot, out var outside))
                hull.PickOutside(outside.UniqueID);
            else
                hull.Pick(slot);
        }
    }

    /// <summary>The nearest part under the pointer, by its slot, or null.</summary>
    string? PartAt(ReplayModel3D model, GroundHullEditor hull, Vector2 mouse)
    {
        var (eye, ray) = (_camera.Eye, _camera.RayThrough(mouse));
        string? found = null;
        float nearest = float.MaxValue;
        foreach (var part in model.Modules.Where(m => _outside.ContainsKey(m.SlotId) || hull.Made?.Parts.Any(p => p.SlotId == m.SlotId) == true))
        {
            // There is mostly air in the room of a propeller: only its figure counts.
            if (_outside.ContainsKey(part.SlotId))
            {
                foreach (var t in _figures[part.SlotId])
                    if (Meets(eye, ray, t) is { } far && far < nearest)
                        (found, nearest) = (part.SlotId, far);
                continue;
            }
            Vector3 a = (V(part.Min) - eye) / ray, b = (V(part.Max) - eye) / ray, low = Vector3.Min(a, b), high = Vector3.Max(a, b);
            float into = MathF.Max(low.X, MathF.Max(low.Y, low.Z)), outOf = MathF.Min(high.X, MathF.Min(high.Y, high.Z));
            if (into <= outOf && outOf > 0 && into < nearest)
                (found, nearest) = (part.SlotId, into);
            // Also where its figure reaches out of its place in the hull: a track, a barrel, the blades of a rotor.
            foreach (var t in _figures.GetValueOrDefault(part.SlotId) ?? Array.Empty<XRayRenderer.ModuleTri>())
                if (Meets(eye, ray, t) is { } far && far < nearest)
                    (found, nearest) = (part.SlotId, far);
        }
        return found;
    }

    /// <summary>How far along a ray a triangle is, or null where it misses it.</summary>
    static float? Meets(Vector3 eye, Vector3 ray, XRayRenderer.ModuleTri t)
    {
        Vector3 ab = t.B - t.A, ac = t.C - t.A, p = Vector3.Cross(ray, ac);
        float det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-9f)
            return null;
        var from = eye - t.A;
        float u = Vector3.Dot(from, p) / det;
        var q = Vector3.Cross(from, ab);
        float v = Vector3.Dot(ray, q) / det, far = Vector3.Dot(ac, q) / det;
        return u >= 0 && v >= 0 && u + v <= 1 && far > 0 ? far : null;
    }

    void DrawArrows(List<(Vector3 Axis, string Name, Vector2 From, Vector2 To, Vector2 PerMetre)> arrows, GroundHullEditor hull)
    {
        var dl = ImGui.GetWindowDrawList();
        foreach (var arrow in arrows)
        {
            uint colour = Kit.U32(new Vector4(Vector3.Lerp(arrow.Axis, Vector3.One, 0.35f), 1));
            bool held = _drag is { } drag ? drag.Axis == arrow.Axis : Vector2.Distance(arrow.To, ImGui.GetIO().MousePos) < 12;
            dl.AddLine(arrow.From, arrow.To, colour, held ? 4 : 2.5f);
            dl.AddCircleFilled(arrow.To, held ? 8 : 6, colour);
            Kit.TextAt(arrow.To + new Vector2(10, -7), arrow.Name, Kit.Text, Kit.SmallPx);
        }
        if (_drag != null && hull.Handle is { } part)
            Kit.TextAt(ImGui.GetIO().MousePos + new Vector2(14, 14), $"{part.Place.XM:0.00}, {part.Place.YM:0.00}, {part.Place.ZM:0.00} m", part.Overlaps ? Kit.Danger : Kit.Text, Kit.SmallPx);
    }

    /// <summary>How far the guns turn on their mount: a fan round the main gun, at its height.</summary>
    void DrawArc(ReplayModel3D model, GroundMountView mount, bool picked)
    {
        if (model.Modules.FirstOrDefault(m => m.SlotId == mount.GunSlotId) is not { } gun)
            return;
        var (min, max) = XRayRenderer.Bounds(model);
        var middle = V((gun.Min + gun.Max) * 0.5);
        float reach = 0.62f * (max.X - min.X), half = (float)mount.ArcDeg / 2 * MathF.PI / 180;
        int steps = Math.Max(4, (int)(mount.ArcDeg / 6));
        var rim = new List<Vector2>();
        for (int i = 0; i <= steps; i++)
        {
            float angle = half * (2f * i / steps - 1);
            // One that is behind the camera spoils the shape.
            if (!_camera.Project(middle + reach * new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0), out var at, out _))
                return;
            rim.Add(at);
        }
        if (!_camera.Project(middle, out var centre, out _))
            return;
        var dl = ImGui.GetWindowDrawList();
        uint line = Kit.U32(new Vector4(1f, 0.8f, 0.35f, picked ? 0.95f : 0.45f)), fill = Kit.U32(new Vector4(1f, 0.8f, 0.35f, picked ? 0.10f : 0.04f));
        for (int i = 0; i < steps; i++)
        {
            dl.AddTriangleFilled(centre, rim[i], rim[i + 1], fill);
            dl.AddLine(rim[i], rim[i + 1], line, picked ? 2 : 1.2f);
        }
        if (mount.ArcDeg < 360)
        {
            dl.AddLine(centre, rim[0], line, picked ? 2 : 1.2f);
            dl.AddLine(centre, rim[^1], line, picked ? 2 : 1.2f);
        }
        Kit.TextAt(rim[steps / 2] + new Vector2(6, -7), $"{mount.ArcDeg:0}\u00b0", new Vector4(1f, 0.85f, 0.5f, 1), Kit.SmallPx);
    }

    void Frame(ReplayModel3D model, bool person, Vector2 size)
    {
        _camera.Standing = person;
        _camera.NearestM = person ? 0.4f : 2;
        _camera.Frame(model);
        // A soldier is seen from the right: the weapon points down to the left.
        _camera.SetView(person ? -35 : 35, 15);
        // Back until all of it is in the picture: a narrow one has less room for wings.
        var corners = model.Vertices.Select(V).ToList();
        foreach (var part in model.Modules)
            foreach (double x in new[] { part.Min.X, part.Max.X })
                foreach (double y in new[] { part.Min.Y, part.Max.Y })
                    foreach (double z in new[] { part.Min.Z, part.Max.Z })
                        corners.Add(new Vector3((float)x, (float)y, (float)z));
        var margin = size * 0.03f;
        for (int i = 0; i < 30; i++)
        {
            _camera.Update(Vector2.Zero, size);
            if (corners.All(c => _camera.Project(c, out var at, out _) && at.X > margin.X && at.Y > margin.Y && at.X < size.X - margin.X && at.Y < size.Y - margin.Y))
                break;
            _camera.Distance *= 1.08f;
        }
    }

    Vector3 MaterialColour(string key) => _palette[Math.Max(0, _materials.IndexOf(key)) % _palette.Length];

    /// <summary>The names of the parts, each once however many there are of it, and one under the other where they would overlap.</summary>
    /// <param name="only">The one that is being moved, by its slot: the others would hide it. Null: all.</param>
    void PartNames(ReplayModel3D model, GroundHullEditor hull, string? only)
    {
        var jobs = hull.Made?.Parts.Where(p => p.Job != "").ToDictionary(p => p.SlotId, p => p.Job) ?? new();
        var names = new List<(string Name, Vector2 At, Vector2 Size)>();
        foreach (var same in model.Modules.Where(m => only == null ? !m.SlotId.StartsWith("gear.") || _outside.ContainsKey(m.SlotId) : m.SlotId == only).GroupBy(m => _outside.GetValueOrDefault(m.SlotId)?.Name ?? jobs.GetValueOrDefault(m.SlotId) ?? m.Name))
        {
            var part = same.MinBy(m => Vector3.Distance(V((m.Min + m.Max) * 0.5), _camera.Eye))!;
            if (!_camera.Project(V((part.Min + part.Max) * 0.5), out var at, out _))
                continue;
            string name = same.Key.Replace('-', ' ');
            var size = Kit.Measure(name, Kit.SmallPx);
            names.Add((name, at - size / 2, size));
        }
        var placed = new List<(Vector2 At, Vector2 Size)>();
        foreach (var (name, wanted, size) in names.OrderBy(n => n.At.Y))
        {
            var at = wanted;
            foreach (var other in placed.OrderBy(p => p.At.Y))
                if (at.X < other.At.X + other.Size.X + 4 && other.At.X < at.X + size.X + 4 && at.Y < other.At.Y + other.Size.Y && other.At.Y < at.Y + size.Y)
                    at.Y = other.At.Y + other.Size.Y;
            placed.Add((at, size));
            Kit.TextAt(at + Vector2.One, name, new Vector4(0, 0, 0, 0.9f), Kit.SmallPx);
            Kit.TextAt(at, name, Kit.Text, Kit.SmallPx);
        }
    }

    void Legend(GroundDesignPreview shown, Vector2 origin, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        float line = Kit.SmallPx + 4, y = origin.Y + size.Y - 8;
        void Entry(Vector3 colour, string text)
        {
            y -= line;
            dl.AddRectFilled(new Vector2(origin.X + 8, y + 2), new Vector2(origin.X + 18, y + 12), Kit.U32(new Vector4(colour, 1)), 2);
            Kit.TextAt(new Vector2(origin.X + 24, y), text, Kit.Muted, Kit.SmallPx);
        }
        if (!shown.Exact || InPaint(shown))
            return;
        if (Paints == Paint.Places)
            foreach (string place in Enumerable.Reverse(_places))
                Entry(_palette[_places.IndexOf(place) % _palette.Length], place);
        else
        {
            const int steps = 24;
            const float width = 132;
            float most = Thickest(shown.Target.IsPerson);
            y -= line;
            for (int i = 0; i < steps; i++)
                dl.AddRectFilled(new Vector2(origin.X + 8 + width * i / steps, y + 3), new Vector2(origin.X + 8 + width * (i + 1) / steps, y + 11), Kit.U32(new Vector4(XRayRenderer.ThicknessColour(80f * i / (steps - 1)), 1)));
            Kit.TextAt(new Vector2(origin.X + 16 + width, y), $"0 to {most:0} mm of steel and more", Kit.Muted, Kit.SmallPx);
        }
        if (Looks != Look.Cutaway)
            return;
        y -= 4;
        foreach (string material in Enumerable.Reverse(_materials))
            Entry(MaterialColour(material), GroundDesignPreview.MaterialName(material));
        y -= line;
        Kit.TextAt(new Vector2(origin.X + 8, y), "Cut through", Kit.Faint, Kit.SmallPx);
    }

    /// <summary>
    /// The outermost plate under the pointer, by its place in the model's list, or null. In a cutaway what is left of the hull comes first,
    /// and what is taken off only where there is no part to pick behind it.
    /// </summary>
    internal int? PlateAt(ReplayModel3D model, GroundHullEditor hull, Vector2 mouse, Plane? cut)
    {
        int? found = null, off = null;
        float nearest = float.MaxValue, nearestOff = float.MaxValue;
        var ray = _camera.RayThrough(mouse);
        for (int i = 0; i < model.Plates.Count; i++)
        {
            var p = model.Plates[i];
            Vector3 a3 = V(model.Vertices[p.A]), b3 = V(model.Vertices[p.B]), c3 = V(model.Vertices[p.C]);
            if (p.Bulkhead && !_wrapped.Contains(i) || p.Layer != 0 || Looks != Look.SeeThrough && Shown!.Plates[i].Open || Vector3.Dot(V(p.Normal), _camera.Eye - a3) <= 0
                || !_camera.Project(a3, out var a, out float da) || !_camera.Project(b3, out var b, out float db) || !_camera.Project(c3, out var c, out float dc))
                continue;
            float Side(Vector2 u, Vector2 v) => (v.X - u.X) * (mouse.Y - u.Y) - (v.Y - u.Y) * (mouse.X - u.X);
            float ab = Side(a, b), bc = Side(b, c), ca = Side(c, a), depth = da + db + dc;
            if (!(ab >= 0 && bc >= 0 && ca >= 0 || ab <= 0 && bc <= 0 && ca <= 0))
                continue;
            // A plate that is cut through is taken off only in part: it depends on where the pointer meets it.
            var normal = V(p.Normal);
            var met = _camera.Eye + ray * (Vector3.Dot(normal, a3 - _camera.Eye) / Vector3.Dot(normal, ray));
            if (cut is { } plane && Plane.DotCoordinate(plane, met) > 0)
            {
                if (depth < nearestOff)
                    (off, nearestOff) = (i, depth);
            }
            else if (depth < nearest)
                (found, nearest) = (i, depth);
        }
        return found ?? (PartAt(model, hull, mouse) == null ? off : null);
    }

    void Tooltip(GroundDesignPreview shown, ReplayModel3D model, int plate)
    {
        var info = shown.Plates[plate];
        double lean = Math.Acos(Math.Clamp(Facing(model, plate), 0, 1)), met = info.SteelMm / Math.Max(0.1, Math.Cos(lean));
        DisplayHelpers.SetTooltipUnformatted($"{info.Place}\n   {string.Join("\n   ", info.Layers)}\nTogether worth {info.SteelMm:0.0} mm of steel.\nFrom here it slopes {lean * 180 / Math.PI:0}\u00b0: {met:0.0} mm to go through.");
    }

    // ----- one shot of the test fire -----

    string OtherName() => _game!.StartingGameData.GroundDesigns.GetValueOrDefault(_against)?.Name ?? "";

    /// <summary>What is fired at, and the rounds it can be fired at with, or null when there is no other design.</summary>
    (GroundDesignBlueprint Target, List<GroundRoundBlueprint> Rounds)? Duel()
    {
        if (_game == null || !_game.StartingGameData.GroundDesigns.TryGetValue(_against, out var other))
            return null;
        var mine = _game.GroundCombat.Draft(_spec! with { Name = "", Members = 1 });
        var (shooter, target) = _way == 0 ? (other, mine) : (mine, other);
        return (target, _game.GroundCombat.RoundsOf(shooter));
    }

    public void Fire() => Fire(0);

    void Fire(int number)
    {
        ClearShot();
        if (Duel() is not var (target, rounds) || rounds.Count == 0)
            return;
        var (game, aspect, round) = (_game!, (GroundAspect)_aspect, rounds.FirstOrDefault(r => r.UniqueID == _round) ?? rounds[0]);
        // The first time some hundred shots are fired, to have one to show: not in this frame.
        _firing = Task.Run(() => (game.GroundCombat.TestShot(round, target, aspect, number, out string problem), problem));
    }

    public void DrawShot()
    {
        if (Duel() is not var (_, rounds))
            return;
        // Once a shot was fired, another choice fires another.
        bool fired = _shot != null || _firing != null;
        bool changed = Kit.Segmented("preview-way", ref _way, new[] { "Hits on this", "Hits on the other" });
        Kit.Tip("Which of the two is shot at in the picture.");
        if (changed && Duel() is var (_, others))
            rounds = others;
        if (rounds.Count == 0)
        {
            if (changed)
                ClearShot();
            Kit.Small($"{(_way == 0 ? OtherName() : "It")} has nothing to fire.");
            return;
        }
        var round = rounds.FirstOrDefault(r => r.UniqueID == _round) ?? rounds[0];
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("##preview-round", round.Name))
        {
            foreach (var choice in rounds)
                if (ImGui.Selectable($"{choice.Name}##{choice.UniqueID}", choice == round) && choice != round)
                    (round, changed) = (choice, true);
            ImGui.EndCombo();
        }
        _round = round.UniqueID;
        Kit.SameLineIfFits(210);
        changed |= Kit.Segmented("preview-aspect", ref _aspect, _aspects);
        Kit.Tip("The side of the target that the shot comes at.");
        if (changed && fired)
            Fire(0);
        if (_shot is not { } shot)
        {
            if (_firing != null)
                Kit.Small("Firing...");
            if (_shotProblem.Length > 0)
                Kit.Wrapped(_shotProblem, Kit.Danger, Kit.SmallPx);
            return;
        }

        int shots = shot.Results.Count;
        if (Kit.IconButton("##preview-before", Kit.Glyph.ChevronLeft, "The shot before", size: 28))
            Fire((shot.Number + shots - 1) % shots);
        ImGui.SameLine(0, 2);
        if (Kit.IconButton("##preview-after", Kit.Glyph.ChevronRight, "The next shot", size: 28))
            Fire((shot.Number + 1) % shots);
        ImGui.SameLine(0, 6);
        int next = Enumerable.Range(1, shots).Select(i => (shot.Number + i) % shots).FirstOrDefault(i => shot.Results[i] != GroundCondition.NoEffect, -1);
        if (Kit.Button("Next that did harm##preview-harm", height: 28, px: Kit.SmallPx, enabled: next >= 0))
            Fire(next);
        Kit.SameLineIfFits(180);
        if (Kit.IconButton("##preview-play", _playing ? Kit.Glyph.Pause : Kit.Glyph.Play, _playing ? "Stop" : "Play it again", size: 28))
            (_playing, _played) = (!_playing, _played >= 1 ? 0 : _played);
        ImGui.SameLine(0, 6);
        ImGui.SetNextItemWidth(140);
        if (DotSlider.SliderFloat("##preview-played", ref _played, 0, 1, ""))
            _playing = false;
        Kit.Wrapped(Report(shot), shot.Shot.Effect == GroundCondition.NoEffect ? Kit.Muted : Kit.Text, Kit.SmallPx);
    }

    /// <summary>What a shot did, in words.</summary>
    internal static string Report(GroundTestShot shot)
    {
        var fired = shot.Shot;
        string side = Math.Abs(fired.BearingDeg) is < 1 or > 179 ? "" : fired.BearingDeg > 0 ? " to its left" : " to its right";
        string text = $"Shot {shot.Number + 1} of {shot.Results.Count}, {fired.SpeedMs:0} m/s, from {Math.Abs(fired.BearingDeg):0}\u00b0{side}: {shot.Words}.";
        if (shot.Coarse || fired.Result.Replay is not { Shots: [var what, ..] } replay)
            return text + " It was fired on a flat plan, so there is no way through to show.";
        string verdict = what.Verdict switch
        {
            "Penetration" => "went in", "Overpenetration" => "went right through", "Ricochet" => "bounced off", "NonPenetration" => "was stopped",
            _ => "ended with " + what.Verdict.ToLowerInvariant(),
        };
        if (what.FirstImpact is { } hit)
        {
            int plate = shot.Target.Model.Plates.ToList().FindIndex(p => p.Name == hit.Plate);
            string place = plate < 0 ? "" : $" on the {shot.Target.Plates[plate].Place.ToLowerInvariant()}";
            text += $" It {verdict}. The first sheet it met{place}, {hit.AngleDeg:0}\u00b0 off square, was worth {hit.EffectiveMm:0.0} mm of steel, and it can pierce {hit.PenetrationMm:0.0} mm.";
        }
        var names = replay.Model?.Modules.ToDictionary(m => m.SlotId, m => m.Name.Replace('-', ' ')) ?? new();
        var parts = replay.Modules ?? Array.Empty<ReplayModuleStatus>();
        if (parts.Count > 0 && parts.All(m => m.HpAfter <= 0))
            return text + " Nothing in it is left.";
        var hurt = parts.Where(m => m.HpAfter < m.HpBefore).GroupBy(m => $"{names.GetValueOrDefault(m.SlotId, m.SlotId)} {(m.HpAfter <= 0 ? "gone" : $"{m.HpAfter / m.MaxHp:P0} left")}")
            .Select(g => g.Count() == 1 ? g.Key : $"{g.Count()} x {g.Key}").ToList();
        return text + (hurt.Count == 0 ? " No part was hurt." : " Hit: " + string.Join(", ", hurt) + ".");
    }
}
