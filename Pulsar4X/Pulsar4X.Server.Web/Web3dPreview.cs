using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Server.Web;

/// <summary>What the page asks a 3D preview of: a ship class or a ground unit, as it stands in the designer.</summary>
public sealed record Preview3dRequest(Ship3dSpec? Ship = null, GroundDesignSpec? Ground = null);

/// <summary>A ship class as the browser's designer holds it. <paramref name="DesignId"/>: the held class it changes, whose hull, layout
/// and style it keeps; null for a new one.</summary>
public sealed record Ship3dSpec(string? DesignId, IReadOnlyList<ShipComponentCount>? Components, string? ArmorId, double ArmorThickness, bool Station = false);

/// <summary>A design as something to draw, metres: X ahead, Y to port, Z up. A soldier lies along X as in the damage engine's model, his
/// head ahead and his chest up (<paramref name="Person"/>). <paramref name="Problem"/> says why something, or all, is missing.</summary>
/// <param name="Hull">The armour skin, or null for a ship with none.</param>
public sealed record Preview3d(string Problem, bool Person, Hull3d? Hull, IReadOnlyList<Part3d> Parts)
{
    /// <summary>How tall those are who sit in a vehicle.</summary>
    public double PersonM { get; init; } = 1.8;
    /// <summary>How the parts of a ship look (<see cref="ShipPartFigures"/>), each shape once: <see cref="Part3d.Figure"/> says where it stands.</summary>
    public IReadOnlyList<Figure3d> Figures { get; init; } = Array.Empty<Figure3d>();

    public static Preview3d None(string problem) => new(problem, false, null, Array.Empty<Part3d>());
}

/// <summary>The outermost armour: x, y, z of each corner, three corners to a triangle (counter-clockwise from outside), and what each
/// triangle is, an index into <paramref name="Plates"/>.</summary>
public sealed record Hull3d(double[] Points, int[] Triangles, int[] PlateOf, IReadOnlyList<Plate3d> Plates);

/// <param name="Layers">From the outside in: "10 mm hard steel".</param>
/// <param name="SteelMm">What they are worth together as armour steel; 0 when that is not worked out.</param>
public sealed record Plate3d(string Place, IReadOnlyList<string> Layers, double SteelMm);

/// <summary>A figure in its own frame: x, y, z of each corner, three corners to a triangle (counter-clockwise from outside), and what each triangle is made of (<see cref="ShipPartPaint"/> as a number).</summary>
public sealed record Figure3d(double[] Points, int[] Triangles, int[] Paints);

/// <param name="Index">Of <see cref="Preview3d.Figures"/>.</param>
/// <param name="At">Where its own origin stands, and which ways its own x, y and z point.</param>
public sealed record PlacedFigure3d(int Index, double[] At, double[] Axis, double[] Across, double[] Up);

/// <param name="Shell">A piece of the hull itself (a ship built from hull sections): the cutaway cuts it.</param>
/// <param name="Solids">Null: only its box is known.</param>
public sealed record Part3d(string Slot, string Name, string Category, bool Shell, double[] Min, double[] Max, IReadOnlyList<Solid3d>? Solids)
{
    public Ground3dPart? Ground { get; init; }
    /// <summary>What a ship's part looks like. Its <see cref="Solids"/> are then only those that the figure does not stand for.</summary>
    public PlacedFigure3d? Figure { get; init; }
}

/// <summary>A <see cref="ZoneSolid3D"/> on the wire: its middle, the way its length runs, and its length, width and height.</summary>
public sealed record Solid3d(SolidForm Form, double[] At, double[] Axis, double[] Size)
{
    /// <summary>The share of its length there is of it, when that is not all.</summary>
    public double[]? Span { get; init; }
    public bool Elliptic { get; init; }
    public bool Domed { get; init; }
    public bool Dish { get; init; }
    /// <summary>A bell's outline: station, width, station, width...</summary>
    public double[]? Profile { get; init; }
    /// <summary>Its own section: across, up, across, up...</summary>
    public double[]? Section { get; init; }
    public double[]? Bend { get; init; }
    /// <summary>What it is made of, when that is not the colour of its part.</summary>
    public ShipPartPaint? Paint { get; init; }
}

/// <summary>What the page draws a ground unit's part from: the same figures as the desktop's (GroundModel3D).</summary>
/// <param name="RoomMin">The box of what of it shows outside the hull: wheels, tracks, a rotor. Null when none does.</param>
public sealed record Ground3dPart(string Component, GroundComponentKind Kind, double[]? RoomMin, double[]? RoomMax)
{
    /// <summary>The template and its values of a designed weapon or engine; the page has the template.</summary>
    public string Template { get; init; } = "";
    public IReadOnlyDictionary<string, double> Values { get; init; } = new Dictionary<string, double>();
    public double[] Size { get; init; } = Array.Empty<double>();
    public GroundMobility? Mobility { get; init; }
    public int Wheels { get; init; }
    public double WheelM { get; init; }
    public double WheelWideM { get; init; }
    /// <summary>Of a track: how much longer it is than its road wheels need, its return rollers, and whether its sprocket is at the rear.</summary>
    public double TrackStretch { get; init; } = 1;
    public int Rollers { get; init; }
    public bool RearDrive { get; init; }
    /// <summary>How many legs there are of it on this side, and how high its hips are over the ground.</summary>
    public int Legs { get; init; }
    public double LegM { get; init; }
    public GroundLiftKind Lift { get; init; }
    public double BladeM { get; init; }
    public int Blades { get; init; }
    public GroundPropulsionKind Propulsion { get; init; }
    public bool Afterburner { get; init; }
    public CrewPosture Posture { get; init; }
    public int Seats { get; init; }
    public int Rounds { get; init; }
    /// <summary>Of ammunition: the component of the first weapon here that fires it. What a rack drops looks like what hangs from it.</summary>
    public string FiredBy { get; init; } = "";
    public double SupplyPoints { get; init; }
    public bool Repairs { get; init; }
    /// <summary>Of the head of a harvester: 1 in front of the hull, -1 behind it. 0 for all else.</summary>
    public int HeadAhead { get; init; }
    /// <summary>A spice processor.</summary>
    public bool Processes { get; init; }
    public bool Spots { get; init; }
    public bool Radar { get; init; }
    /// <summary>What a gunner aims through.</summary>
    public bool Sight { get; init; }
    /// <summary>It sees through smoke: it has a second lens for that.</summary>
    public bool Thermal { get; init; }
    public int SmokeCharges { get; init; }
    /// <summary>The weight of vehicles that it takes, as a vehicle deck.</summary>
    public double DeckKg { get; init; }
}

/// <summary>
/// The shapes behind the browser's 3D previews. They are the desktop designers' own models: a ship's damage scene
/// (<see cref="ShipSceneBuilder"/>) or its hull sections (<see cref="HullShipModel"/>), and a ground unit's target model
/// (<see cref="GroundDesignPreview"/>). Nothing is saved, and only what the faction itself may build with is drawn.
/// </summary>
public static class Web3dPreview
{
    /// <summary>The wire op of a preview, answered by the bridge itself (<see cref="Web3dPreviewChannel"/>): only browsers ask it.</summary>
    public const string Op = "preview3d";

    /// <summary>A design of more parts is not drawn: laying it out would hold up the server for a picture.</summary>
    public const int MostParts = 400;

    public static Preview3d Of(Game game, int factionId, Preview3dRequest? request)
    {
        if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return Preview3d.None("The faction has no design data.");
        // The formulas behind a design look ids up through the current game.
        using var scope = game.EnterScope();
        try
        {
            return request switch
            {
                { Ship: { } ship } => OfShip(game, info, ship),
                { Ground: { } ground } => OfGround(game, factionId, ground),
                _ => Preview3d.None("Nothing was asked for."),
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Mod data and half-made designs: refused in words, as a save is.
            return Preview3d.None($"This design cannot be drawn: {e.Message}");
        }
    }

    // ----- ships -----

    private static Preview3d OfShip(Game game, FactionInfoDB info, Ship3dSpec spec)
    {
        var components = new List<(ComponentDesign design, int count)>();
        long total = 0;
        foreach (var entry in spec.Components ?? Array.Empty<ShipComponentCount>())
        {
            if (entry == null || entry.Count <= 0) continue;
            if (entry.ComponentDesignId == null || !info.ComponentDesigns.TryGetValue(entry.ComponentDesignId, out var part))
                return Preview3d.None("One of its parts is a design we no longer hold.");
            components.Add((part, entry.Count));
            total += entry.Count;
        }
        if (components.Count == 0) return Preview3d.None("Add components to see the class.");
        if (total > MostParts) return Preview3d.None($"With more than {MostParts} parts it is too large to draw here.");
        if (spec.ArmorId == null || !info.Data.Armor.TryGetValue(spec.ArmorId, out var armor)) return Preview3d.None("Choose an armour.");
        if (!double.IsFinite(spec.ArmorThickness) || spec.ArmorThickness < 0) return Preview3d.None("The armour has no such thickness.");

        // As the save makes it (CommandTranslator.TranslateSaveShipDesign), but registered nowhere.
        var data = game.StartingGameData;
        var design = new ShipDesign(info, "preview", components, (armor, (float)spec.ArmorThickness), "preview", spec.Station);
        if (!string.IsNullOrEmpty(spec.DesignId) && info.ShipDesigns.TryGetValue(spec.DesignId, out var held))
        {
            design.Hull = held.Hull;
            design.Layout = held.Layout;
            design.LayoutStyleId = held.LayoutStyleId;
            design.LayoutStyleOverrides = held.LayoutStyleOverrides;
            design.SupportMaterialId = held.SupportMaterialId;
            design.HullDiameterM = held.HullDiameterM;
            design.Recalculate(info);
        }
        var model = design.Hull != null && HullAssembly.Of(design, data) is { } assembly ? HullShipModel.Of(assembly, data)
            : ShipSceneBuilder.BuildForDesign(design, data) is { } scene ? DesignModel3D.From(scene) : null;
        if (model == null) return Preview3d.None("It has no layout to draw.");

        string layer = $"{spec.ArmorThickness:0.##} mm {GroundDesignPreview.MaterialName(armor.UniqueID)}";
        var hull = HullOf(model, (plate, _) => new Plate3d(plate.Name == DesignModel3D.DoorPlateName ? "Bay door" : plate.Zone, new[] { layer }, 0));
        var figures = new List<ShipPartFigures.Figure>();
        var parts = model.Modules.Select(m => ShipPartOf(m, figures)).ToList();
        return new Preview3d("", false, hull, parts)
        {
            Figures = figures.Select(f => new Figure3d(f.Points.SelectMany(p => new[] { Round(p.X), Round(p.Y), Round(p.Z) }).ToArray(),
                f.Triangles.SelectMany(t => new[] { t.A, t.B, t.C }).ToArray(), f.Paints.Select(p => (int)p).ToArray())).ToList(),
        };
    }

    /// <summary>A part with its figure, when it has one: made once for all parts of the same shape, and kept in <paramref name="figures"/>.</summary>
    private static Part3d ShipPartOf(ReplayModule3D module, List<ShipPartFigures.Figure> figures)
    {
        var beside = new List<ReplaySolid3D>();
        if (module.Solids is not { Count: > 0 } solids || ShipPartFigures.Of(solids, false, beside) is not { } placed)
            return PartOf(module, module.Category);
        int index = figures.IndexOf(placed.Figure);
        if (index < 0)
        {
            index = figures.Count;
            figures.Add(placed.Figure);
        }
        return PartOf(module with { Solids = beside.Where(s => !s.IsContents).ToList() }, module.Category) with
        {
            Figure = new PlacedFigure3d(index, Flat(placed.Origin), Flat(placed.Axis, 5), Flat(placed.Across, 5), Flat(placed.Up, 5)),
        };
    }

    // ----- ground units -----

    private static Preview3d OfGround(Game game, int factionId, GroundDesignSpec spec)
    {
        var data = game.StartingGameData;
        if (spec.Components is not { Count: > 0 }) return Preview3d.None("Add parts to see the unit.");
        if (spec.Components.Count > MostParts) return Preview3d.None($"With more than {MostParts} parts it is too large to draw here.");
        // Another faction's kit is as unknown here as one that does not exist.
        if (spec.Components.Any(id => id == null || !data.GroundComponents.TryGetValue(id, out var c) || c.OwnerFactionId is { } owner && owner != factionId))
            return Preview3d.None("It has a part that we do not have.");

        var design = game.GroundCombat.Draft(spec with { Name = "preview", Species = spec.Species ?? "" });
        if (game.GroundCombat.Preview(design, out string problem) is not { } shown)
            return Preview3d.None(problem);

        bool person = shown.Target.IsPerson;
        var parts = new List<Part3d>();
        var rooms = shown.Gear.ToDictionary(g => g.SlotId, StringComparer.Ordinal);
        var guns = shown.Parts.Values.Where(p => p.Kind == GroundComponentKind.Gun).ToList();
        foreach (var module in shown.Model.Modules)
        {
            shown.Parts.TryGetValue(module.SlotId, out var made);
            string category = made != null ? made.Kind.ToString()
                : shown.Target.Roles.TryGetValue(module.SlotId, out var role) ? role.ToString() : module.Category;
            // What of it is outside comes with it, so that the page draws both as one.
            ReplayModule3D? room = null;
            if (made != null) rooms.Remove("gear." + module.SlotId, out room);
            string firedBy = made is { Kind: GroundComponentKind.Ammunition } ? guns.FirstOrDefault(g => g.AlsoFires.Prepend(g.Round).Contains(made.Round))?.UniqueID ?? "" : "";
            parts.Add(PartOf(module, category, made?.Name) with { Ground = made == null ? null : GroundOf(made, room) with { FiredBy = firedBy, HeadAhead = made.HarvestKgPerDay > 0 ? shown.HeadAhead : 0 } });
        }
        foreach (var gear in rooms.Values)
        {
            var made = person ? data.GroundComponents.GetValueOrDefault(gear.SlotId switch { "gear.weapon" => shown.Weapon, "gear.mounted" => shown.Mounted, _ => "" })
                : shown.Parts.Values.FirstOrDefault(p => gear.SlotId.StartsWith($"gear.{p.UniqueID}.", StringComparison.Ordinal));
            parts.Add(PartOf(gear, made?.Kind.ToString() ?? "Equipment") with { Ground = made == null ? null : GroundOf(made, null) });
        }
        // The page draws the real blades of rotors, fans and wings that beat, and not the bars that the damage engine has for them.
        bool blades = shown.Parts.Values.Any(p => p.Blades > 0 || p.Lift == GroundLiftKind.FlappingWings);
        var hull = HullOf(shown.Model, (plate, i) => shown.Plates[i].Open || blades && BladeBlocks.Any(plate.Name.Contains) ? null
            : new Plate3d(shown.Plates[i].Place, shown.Plates[i].Layers, Math.Round(shown.Plates[i].SteelMm, 1)));
        return new Preview3d(shown.Missing, person, hull, parts)
        {
            PersonM = game.GroundCombat.CrewHeightM(game.Factions[factionId]),
        };
    }

    /// <summary>What the names of the plates of rotors, fan pods and beating wings have in them (GroundHullWrap).</summary>
    private static readonly string[] BladeBlocks = { "rotor blade ", "fan pod ", "fan duct ", "wing blade " };

    private static Ground3dPart GroundOf(GroundComponentBlueprint p, ReplayModule3D? room)
        => new(p.UniqueID, p.Kind, room == null ? null : Flat(room.Min), room == null ? null : Flat(room.Max))
        {
            Template = p.Template, Values = p.TemplateValues, Size = p.SizeM, Mobility = p.Mobility,
            Wheels = p.Wheels, WheelM = p.WheelM, WheelWideM = p.WheelWideM, TrackStretch = p.TrackStretch, Rollers = p.Rollers, RearDrive = p.RearDrive, Legs = p.Legs, LegM = p.LegM, DeckKg = p.DeckKg,
            Lift = p.Lift, BladeM = p.BladeM, Blades = p.Blades, Propulsion = p.Propulsion, Afterburner = p.Afterburner,
            Posture = p.Posture, Seats = p.Seats, Rounds = p.Rounds, SupplyPoints = p.SupplyPoints,
            Repairs = p.RepairSkill > 0, Processes = p.ProcessKgPerDay > 0, Spots = p.SpotsShare > 1, Radar = GroundDesignPreview.IsRadar(p), SmokeCharges = p.SelfSmokeCharges,
            Sight = p.Kind == GroundComponentKind.Equipment && p.PlaceErrorShare < 1, Thermal = p.SmokeSeeThrough > 0,
        };

    // ----- both -----

    /// <summary>The outside of the skin: no bulkhead, no layer behind another, nothing that <paramref name="plateOf"/> gives null for.</summary>
    private static Hull3d? HullOf(ReplayModel3D model, Func<ReplayPlate3D, int, Plate3d?> plateOf)
    {
        var points = new List<double>();
        var corners = new Dictionary<int, int>();
        var triangles = new List<int>();
        var each = new List<int>();
        var plates = new List<Plate3d>();
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        int Corner(int vertex)
        {
            if (corners.TryGetValue(vertex, out int at)) return at;
            points.AddRange(Flat(model.Vertices[vertex]));
            return corners[vertex] = corners.Count;
        }
        for (int i = 0; i < model.Plates.Count; i++)
        {
            var p = model.Plates[i];
            if (p.Bulkhead || p.Layer != 0 || plateOf(p, i) is not { } plate) continue;
            string key = $"{plate.Place}|{string.Join('|', plate.Layers)}|{plate.SteelMm}";
            if (!known.TryGetValue(key, out int index))
            {
                known[key] = index = plates.Count;
                plates.Add(plate);
            }
            each.Add(index);
            // Counter-clockwise from outside, whichever way round the engine has it.
            Vec3d a = model.Vertices[p.A], u = model.Vertices[p.B] - a, v = model.Vertices[p.C] - a;
            bool turned = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X).Dot(p.Normal) < 0;
            triangles.Add(Corner(p.A));
            triangles.Add(Corner(turned ? p.C : p.B));
            triangles.Add(Corner(turned ? p.B : p.C));
        }
        return triangles.Count == 0 ? null : new Hull3d(points.ToArray(), triangles.ToArray(), each.ToArray(), plates);
    }

    private static Part3d PartOf(ReplayModule3D module, string category, string? name = null)
    {
        List<Solid3d>? solids = null;
        if (module.Solids is { Count: > 0 } own)
        {
            // Stores lie inside the walls that hold them, and a wall of two materials is one solid in two spans.
            var walls = own.Any(s => !s.IsContents) ? own.Where(s => !s.IsContents) : own;
            solids = walls.GroupBy(s => s.Solid).Select(g => SolidOf(g.Key, g.Min(s => s.SpanFrom), g.Max(s => s.SpanTo))).ToList();
        }
        return new Part3d(module.SlotId, name ?? module.Name, category, module.Category.StartsWith("HullSection", StringComparison.Ordinal),
            Flat(module.Min), Flat(module.Max), solids);
    }

    private static Solid3d SolidOf(ZoneSolid3D s, double from, double to) => new(s.Form, Flat(s.CenterM), Flat(s.AxisM, 5), new[] { Round(s.LengthM), Round(s.WidthM), Round(s.HeightM) })
    {
        Span = from > 0 || to < 1 ? new[] { Round(from, 4), Round(to, 4) } : null,
        Elliptic = s.Elliptic, Domed = s.Domed, Dish = s.Dish,
        Profile = s.Profile?.SelectMany(p => new[] { Round(p.X, 4), Round(p.Y, 4) }).ToArray(),
        Section = s.Section?.SelectMany(p => new[] { Round(p.X), Round(p.Y) }).ToArray(),
        Bend = s.BendM is { } bend ? Flat(bend) : null,
        Paint = ShipPartFigures.PaintOf(s),
    };

    // To the millimetre: the page draws nothing finer, and it halves the message.
    private static double Round(double metres, int digits = 3) => double.IsFinite(metres) ? Math.Round(metres, digits) : 0;

    private static double[] Flat(Vec3d v, int digits = 3) => new[] { Round(v.X, digits), Round(v.Y, digits), Round(v.Z, digits) };
    private static double[] Flat(System.Numerics.Vector3 v, int digits = 3) => new[] { Round(v.X, digits), Round(v.Y, digits), Round(v.Z, digits) };
}

/// <summary>
/// A browser's channel that answers <see cref="Web3dPreview.Op"/> itself, for the faction the game server has bound to the connection,
/// and passes every other frame through. Until the server has accepted the connect there is no answer, as for every other request.
/// </summary>
internal sealed class Web3dPreviewChannel : IWireChannel
{
    private readonly IWireChannel _inner;
    private readonly Game _game;
    // A WebSocket takes one message at a time, and these answers do not come from the server's own writer.
    private readonly SemaphoreSlim _writing = new(1, 1);
    private int _connectId;
    private int _faction = -1;

    public Web3dPreviewChannel(IWireChannel inner, Game game) => (_inner, _game) = (inner, game);

    public async Task<WireFrame?> ReadAsync(int maxBytes, CancellationToken ct)
    {
        while (await _inner.ReadAsync(maxBytes, ct).ConfigureAwait(false) is { } frame)
        {
            if (frame.Op == WireOp.Connect && Volatile.Read(ref _faction) < 0) Volatile.Write(ref _connectId, frame.Id);
            if (frame.Op != Web3dPreview.Op) return frame;
            if (Volatile.Read(ref _faction) is >= 0 and var faction && frame.Id != 0)
                await WriteAsync(new WireFrame { Op = WireOp.Response, Id = frame.Id, Body = Answer(faction, frame) }, ct).ConfigureAwait(false);
        }
        return null;
    }

    private JsonElement Answer(int faction, WireFrame frame)
    {
        Preview3dRequest? request;
        try { request = frame.Body is { } body ? WireJson.Deserialize<Preview3dRequest>(body) : null; }
        catch (JsonException) { request = null; }
        return JsonSerializer.SerializeToElement(Web3dPreview.Of(_game, faction, request), WireJson.Options);
    }

    public async Task WriteAsync(WireFrame frame, CancellationToken ct)
    {
        // Whose connection it is, is what the server says in its answer to the connect, not what the browser asked for.
        if (Volatile.Read(ref _faction) < 0 && frame.Op == WireOp.Response && frame.Id == Volatile.Read(ref _connectId) && frame.Body is { } body
            && WireJson.Deserialize<ConnectResult>(body) is { Success: true } joined)
            Volatile.Write(ref _faction, joined.Session.FactionId);
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try { await _inner.WriteAsync(frame, ct).ConfigureAwait(false); }
        finally { _writing.Release(); }
    }

    public GameEventEnvelope? Trim(GameEventEnvelope e) => _inner.Trim(e);

    public void Dispose() => _inner.Dispose();
}
