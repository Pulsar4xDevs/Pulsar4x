using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.GroundCombat;

/// <summary>What a triangle of a <see cref="GroundDesignPreview"/>'s model is, for the player.</summary>
/// <param name="Place">Where on the unit it is: "Torso, front", "Sides".</param>
/// <param name="Layers">Every layer from this one in, outermost first: "10 mm hard steel".</param>
/// <param name="SteelMm">What those layers are worth together, square on, as rolled armour steel.</param>
/// <param name="Open">Of a block that is open to the eye (<see cref="GroundBlockBlueprint.Open"/>): not to be drawn from outside.</param>
public sealed record GroundPlateInfo(string Place, IReadOnlyList<string> Layers, double SteelMm, bool Open);

/// <summary>A ground design as something to look at: the very model that the damage engine shoots at in the duel tables.</summary>
/// <param name="Model">In the frame of <see cref="GroundTarget.Scene"/>, where a person lies along X.</param>
/// <param name="Plates">For each of the model's plates.</param>
/// <param name="Gear">Weapons outside the hull, and a soldier's ammunition, for the looks only: the damage engine is not told of them.</param>
/// <param name="Exact">The damage engine's own model. False: just the shape, because the engine in use fights on a flat plan.</param>
/// <param name="Missing">What could not be put in, and why; empty when all of the design is there.</param>
public sealed record GroundDesignPreview(GroundTarget Target, ReplayModel3D Model, IReadOnlyList<GroundPlateInfo> Plates, IReadOnlyList<ReplayModule3D> Gear, bool Exact, string Missing)
{
    /// <summary>
    /// The preview of a design, or null, with the reason, when there is nothing to show yet. A design with something wrong with it is shown
    /// without the components that do not go in.
    /// </summary>
    internal static GroundDesignPreview? Of(GroundDesignBlueprint design, ModDataStore data, DuelTableSampler sampler, out string problem)
    {
        problem = "";
        GroundTarget? target = null;
        try
        {
            target = GroundSceneBuilder.Build(design, data);
        }
        catch (ArgumentException e)
        {
            problem = e.InnerException?.Message ?? e.Message;
        }
        if (target == null)
        {
            // Each component that goes in with those before it.
            var parts = new List<string>();
            foreach (string id in design.Components)
            {
                parts.Add(id);
                try
                {
                    target = GroundSceneBuilder.Build(new GroundDesignBlueprint { UniqueID = design.UniqueID, Species = design.Species, Components = parts, Fittings = design.Fittings, CustomHull = design.CustomHull }, data);
                }
                catch (ArgumentException)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            if (target == null)
                return null;
            design = new GroundDesignBlueprint { UniqueID = design.UniqueID, Species = design.Species, Components = parts, Fittings = design.Fittings, CustomHull = design.CustomHull };
        }
        var exact = sampler.ModelOf(target);
        var model = exact ?? DesignModel3D.From(target.Scene);
        return new GroundDesignPreview(target, model, PlatesOf(model, target, design, data, exact != null), GearOf(design, target, data), exact != null, problem)
        {
            Parts = target.IsPerson ? new Dictionary<string, GroundComponentBlueprint>() : FittedIn(design, target, data),
            DraftM = target.IsPerson ? 0 : GroundFloating.DraftM(design.PartsIn(data).ToList()),
            Blocks = target.IsPerson ? new List<GroundBlockBlueprint>() : BlocksOf(design, data),
            Weapon = target.IsPerson ? design.GearIn(data).FirstOrDefault(p => p.Kind == GroundComponentKind.Gun && GroundDesigner.ForSoldiers(p))?.UniqueID ?? "" : "",
            Mounted = target.IsPerson ? design.GearIn(data).FirstOrDefault(p => p.Kind == GroundComponentKind.Gun && !GroundDesigner.ForSoldiers(p))?.UniqueID ?? "" : "",
            Body = target.IsPerson ? GroundSceneBuilder.BodyOf(design, data) : null,
            Carried = target.IsPerson ? design.GearIn(data).ToList() : new List<GroundComponentBlueprint>(),
        };
    }

    /// <summary>The weapon that a soldier holds, by its id; empty for none, and for a vehicle, whose weapons are among the parts of its scene.</summary>
    public string Weapon { get; private init; } = "";

    /// <summary>The gun on the mount of power armour, by its id; empty for none.</summary>
    public string Mounted { get; private init; } = "";

    /// <summary>It is power armour.</summary>
    public bool Powered => Carried.Any(p => p.Kind == GroundComponentKind.PoweredFrame);

    /// <summary>The body plan of a person; null for a vehicle.</summary>
    public BodyPlanBlueprint? Body { get; private init; }

    /// <summary>All that a person wears and carries, as it is adjusted; empty for a vehicle.</summary>
    public IReadOnlyList<GroundComponentBlueprint> Carried { get; private init; } = new List<GroundComponentBlueprint>();

    /// <summary>The parts of a vehicle as they are adjusted for it, by the slot of each in its scene, and by their own ids those on the outside of its hull.</summary>
    public IReadOnlyDictionary<string, GroundComponentBlueprint> Parts { get; private init; } = new Dictionary<string, GroundComponentBlueprint>();

    /// <summary>The flat-sided blocks that the hull of a vehicle is made of, the body first; none for a person. The names of the plates begin with theirs.</summary>
    public IReadOnlyList<GroundBlockBlueprint> Blocks { get; private init; } = new List<GroundBlockBlueprint>();

    /// <summary>Where the head of a harvester is: 1 in front of the hull, -1 behind it, 0 for a unit without one.</summary>
    public int HeadAhead => Blocks.FirstOrDefault(b => b.Name == GroundHullWrap.HeadBlock) is not { } head ? 0 : head.Levels[0].FrontM > Blocks[0].Levels.Max(l => l.FrontM) ? 1 : -1;

    /// <summary>From the head of a harvester to the hull.</summary>
    public const double HeadGapM = GroundHullWrap.HeadGapM;

    /// <summary>How deep it lies in the water; 0 for what does not float.</summary>
    public double DraftM { get; private init; }

    static List<GroundBlockBlueprint> BlocksOf(GroundDesignBlueprint design, ModDataStore data) => design.PartsIn(data).Select(p => p.Hull).OfType<GroundHullBlueprint>().SelectMany(h => h.Blocks).ToList();

    static Dictionary<string, GroundComponentBlueprint> FittedIn(GroundDesignBlueprint design, GroundTarget target, ModDataStore data)
    {
        // Each by its slot: two of the crew can have other postures.
        var gear = design.GearIn(data).ToList();
        var parts = gear.GroupBy(p => p.UniqueID).SelectMany(g => g.Select((p, i) => (Slot: $"{g.Key}.{i + 1}", Part: p))).ToDictionary(p => p.Slot, p => p.Part);
        var fitted = target.Scene.Modules!.ToDictionary(m => m.SlotId, m => parts[m.SlotId]);
        foreach (var part in gear.Where(p => p.Outside))
            fitted[part.UniqueID] = part;
        return fitted;
    }

    /// <summary>The rollers that hold up the top of a track, on each side: one for every two road wheels, or every 1.7 m when that is more, and never more than road wheels. Only for its looks.</summary>
    public static int ReturnRollers(GroundComponentBlueprint track) => Math.Min(track.Wheels, (int)Math.Round(Math.Max(track.Wheels / 2.0, track.SizeM[0] / 1.7), MidpointRounding.AwayFromZero));

    /// <summary>It is seen as an antenna. No figure of it says that, only its name.</summary>
    public static bool IsRadar(GroundComponentBlueprint part) => part.Name.Contains("radar", StringComparison.OrdinalIgnoreCase);

    /// <summary>A wing that is seen as swept back. No figure of it says that either.</summary>
    public static bool IsSwept(GroundComponentBlueprint wing) => wing.Name.Contains("swept", StringComparison.OrdinalIgnoreCase);

    /// <summary>An engine of a ground vehicle that burns its fuel, and has a pipe for the smoke.</summary>
    public static bool Smokes(GroundComponentBlueprint part) => GroundPropulsion.DriveOf(part) is GroundDrive.Combustion or GroundDrive.GasTurbine;

    /// <summary>Whether tracks with their top so high are under the body of a hull, and not beside it.</summary>
    public static bool IsUnder(IReadOnlyList<GroundBlockBlueprint> blocks, double topM) => blocks.Count > 0 && topM <= blocks[0].Levels[0].ZM + 1e-3;

    /// <summary>How high the belly of a hull on wheels, or on tracks beside it, is drawn over the ground.</summary>
    internal const double OverGroundM = 0.15;

    /// <summary>Between the hull and the wheels or tracks beside it.</summary>
    internal const double BesideM = 0.05;

    /// <summary>What each plate is. The layers behind an outer plate are those that a line straight in from its middle goes through.</summary>
    static List<GroundPlateInfo> PlatesOf(ReplayModel3D model, GroundTarget target, GroundDesignBlueprint design, ModDataStore data, bool exact)
    {
        var body = target.IsPerson ? GroundSceneBuilder.BodyOf(design, data) : null;
        var corners = model.Plates.Select(p => (A: model.Vertices[p.A], B: model.Vertices[p.B], C: model.Vertices[p.C])).ToList();
        // An engine's name for a plate has that of its face in it.
        var open = design.PartsIn(data).Select(c => c.Hull).OfType<GroundHullBlueprint>().SelectMany(h => h.Blocks).Where(b => b.Open).Select(b => b.Name + " ").ToList();
        // No armour is this thick, and the other side of a body is further away.
        double deep = 0.45 * Math.Min(target.Scene.Hull!.Stations.Max(s => s.HalfWidthM), target.Scene.Hull.Stations.Max(s => s.HalfHeightM));
        return model.Plates.Select((plate, i) =>
        {
            var middle = (corners[i].A + corners[i].B + corners[i].C) * (1.0 / 3);
            string place = PlaceOf(plate.Zone, middle.X, body);
            bool isOpen = open.Any(plate.Name.Contains);
            if (!exact || plate.Bulkhead)
                return new GroundPlateInfo(place, Array.Empty<string>(), 0, isOpen);
            // The nearest of each layer.
            var nearest = new SortedList<int, (ReplayPlate3D Plate, double Depth)> { [plate.Layer] = (plate, 0) };
            for (int k = 0; k < model.Plates.Count; k++)
            {
                var p = model.Plates[k];
                if (p.Bulkhead || p.Layer <= plate.Layer || p.Normal.Dot(plate.Normal) < 0.95)
                    continue;
                double depth = DepthAt(corners[k], p.Normal, middle, plate.Normal);
                if (depth >= 0 && depth <= deep && (!nearest.TryGetValue(p.Layer, out var known) || depth < known.Depth))
                    nearest[p.Layer] = (p, depth);
            }
            var through = nearest.Values.Select(p => p.Plate).ToList();
            return new GroundPlateInfo(place, through.Select(p => $"{p.ThicknessMm:0.#} mm {MaterialName(p.MaterialKey)}").ToList(), through.Sum(p => p.RhaMm), isOpen);
        }).ToList();
    }

    /// <summary>How far in along -<paramref name="normal"/> from <paramref name="from"/> a triangle is, or -1 where the line misses it.</summary>
    static double DepthAt((Vec3d A, Vec3d B, Vec3d C) t, Vec3d facing, Vec3d from, Vec3d normal)
    {
        double depth = (from - t.A).Dot(facing) / normal.Dot(facing);
        var at = from - normal * depth;
        // A hair outside still counts: the layers of one facet have their corners a little nearer together.
        bool Inside(Vec3d a, Vec3d b) => Cross(b - a, at - a).Dot(facing) >= -1e-6;
        return depth >= 0 && Inside(t.A, t.B) && Inside(t.B, t.C) && Inside(t.C, t.A) || depth >= 0 && Inside(t.B, t.A) && Inside(t.C, t.B) && Inside(t.A, t.C) ? depth : -1;
    }

    static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    static string PlaceOf(string zoneName, double x, BodyPlanBlueprint? body)
    {
        if (!Enum.TryParse(zoneName, out HullZone zone))
            return zoneName;
        if (body == null)
            return zone switch { HullZone.Bow => "Front", HullZone.Stern => "Rear", HullZone.Dorsal => "Roof", HullZone.Ventral => "Belly", _ => "Side" };
        // Armour stands off the body a little, over the head too.
        x = Math.Clamp(x, body.Stations[0].XM, body.Stations[^1].XM);
        string side = zone switch { HullZone.Dorsal => "front", HullZone.Ventral => "back", HullZone.Broadside => "side", _ => "" };
        string? place = body.Areas.SelectMany(a => a.Stretches).FirstOrDefault(s => x >= s.FromM && x <= s.ToM && s.Zones.Contains(zone))?.Name;
        return place == null ? side : side == "" ? place : $"{place}, {side}";
    }

    public static string MaterialName(string key) => MaterialKeys.Parse(key).Id.Replace('-', ' ');

    /// <summary>
    /// The barrels of a vehicle's guns, forward from where each gun was placed, the room of its wheels and tracks beside the hull and of all else that shows outside, and what a soldier
    /// holds: the weapon at the right shoulder and the ammunition at the belt, and equipment on the chest or the back. Their sizes are guesses from calibre and weight.
    /// </summary>
    static List<ReplayModule3D> GearOf(GroundDesignBlueprint design, GroundTarget target, ModDataStore data)
    {
        var parts = design.GearIn(data).ToList();
        var gear = new List<ReplayModule3D>();
        void Add(string id, string name, string category, params ZoneSolid3D[] solids)
        {
            // Every solid here lies along X, Y or Z.
            Vec3d Half(ZoneSolid3D s) => s.AxisM.X != 0 ? new Vec3d(s.LengthM, s.WidthM, s.HeightM) * 0.5 : s.AxisM.Y != 0 ? new Vec3d(s.WidthM, s.LengthM, s.HeightM) * 0.5 : new Vec3d(Math.Max(s.WidthM, s.HeightM), Math.Max(s.WidthM, s.HeightM), s.LengthM) * 0.5;
            var (low, high) = (solids.Select(s => s.CenterM - Half(s)).ToList(), solids.Select(s => s.CenterM + Half(s)).ToList());
            gear.Add(new ReplayModule3D("gear." + id, name, category, new Vec3d(low.Min(p => p.X), low.Min(p => p.Y), low.Min(p => p.Z)), new Vec3d(high.Max(p => p.X), high.Max(p => p.Y), high.Max(p => p.Z)), 1)
            {
                Solids = solids.Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList(),
            });
        }
        static ZoneSolid3D Solid(SolidForm form, Vec3d centre, Vec3d axis, double length, double width, double height) => new(form, centre, axis, length, width, height, length * width * height);

        if (!target.IsPerson)
        {
            Vec3d forward = new(1, 0, 0), across = new(0, 1, 0);
            // Without the head of a harvester, which is lower than the hull and can be wider.
            var corners = target.Scene.Hull!.Faces?.Where(f => !f.Name.StartsWith(GroundHullWrap.HeadBlock)).SelectMany(f => f.CornersM).ToList();
            double floor = corners?.Min(c => c.Z) ?? -target.Scene.Hull.Stations.Max(s => s.HalfHeightM);
            var blocks = BlocksOf(design, data);
            bool flies = parts.Any(p => p.Lift != GroundLiftKind.None);
            var slots = FittedIn(design, target, data);
            // Tracks beside the hull are drawn outside of its plates, and one that is further out than another stays so.
            var tracks = target.Scene.Geometry3D!.Modules.Where(m => GroundHullLayout.IsTrack(slots[m.SlotId])).ToList();
            double innermost = tracks.Select(m => Math.Abs(m.CenterM.Y) - m.HalfExtentsM.Y).DefaultIfEmpty(0).Min();
            // A hull that stands on tracks under it is drawn with those on the ground, and else a little over it.
            double wheelsOn = tracks.Any(m => IsUnder(blocks, m.CenterM.Z + m.HalfExtentsM.Z)) ? floor : floor - OverGroundM;
            foreach (var slot in target.Scene.Modules!)
            {
                var part = slots[slot.SlotId];
                var volume = target.Scene.Geometry3D!.Modules.First(m => m.SlotId == slot.SlotId);
                if (part.Kind == GroundComponentKind.RunningGear)
                {
                    var (at, half) = (volume.CenterM, volume.HalfExtentsM);
                    if (part.Legs > 0)
                    {
                        Legs(slot.SlotId, part, at, half);
                        continue;
                    }
                    if (part.Wheels > 0)
                    {
                        Wheels(slot.SlotId, part, at, half);
                        continue;
                    }
                    if (part.Mobility is GroundMobility.Boat or GroundMobility.Hover)
                    {
                        OnWater(slot.SlotId, part, at);
                        continue;
                    }
                    double ground = floor - OverGroundM, radius = Math.Min(half.X, (at.Z + half.Z - ground) / 2), axle = ground + radius;
                    bool axleOnly = Math.Abs(at.Y) < 1e-6;
                    double side = axleOnly ? target.Scene.Hull.Stations.Max(s => s.HalfWidthM) : Math.Abs(at.Y) + half.Y, outside = axleOnly ? side : target.Scene.Hull.Stations.Max(s => s.HalfWidthM) + 0.05;
                    foreach (int left in axleOnly ? new[] { 1, -1 } : new[] { Math.Sign(at.Y) })
                    {
                        var solids = new List<ZoneSolid3D>();
                        double from = at.X - half.X + radius, to = at.X + half.X - radius, wide = axleOnly ? 0.3 : outside - Math.Abs(at.Y) + half.Y, y = left * (outside - wide / 2);
                        int wheels = 1 + (int)((to - from) / (2 * radius));
                        for (int i = 0; i < wheels; i++)
                            solids.Add(Solid(SolidForm.Cylinder, new Vec3d(wheels == 1 ? at.X : from + (to - from) * i / (wheels - 1), y, axle), across, wide, 2 * radius, 2 * radius));
                        if (wheels > 1)
                            foreach (double z in new[] { ground, ground + 2 * radius })
                                solids.Add(Solid(SolidForm.Cuboid, new Vec3d(at.X, y, z), forward, to - from, wide, 0.06));
                        Add($"{slot.SlotId}.{left}", part.Name, "Other", solids.ToArray());
                    }
                    continue;
                }
                OverTheRoof(slot.SlotId, part, volume.CenterM, volume.HalfExtentsM);
                if (part is not { Kind: GroundComponentKind.Gun } gun || !data.GroundRounds.TryGetValue(gun.Round, out var round))
                    continue;
                // Bombs and missiles hang under an aircraft: there is no barrel.
                if ((gun.Indirect || gun.Profiles.Count > 0 || gun.AirHitChance > 0) && parts.Any(p => p.Kind == GroundComponentKind.Lift))
                    continue;
                // Forty calibres long, a gun that lobs its shells shorter, and always some way out of the hull.
                double calibre = round.CalibreMm / 1000, breech = volume.CenterM.X + volume.HalfExtentsM.X;
                double length = Math.Max((gun.Indirect ? 25 : 40) * calibre, target.Scene.Hull!.Stations[^1].XM + 15 * calibre - breech);
                Add(slot.SlotId, gun.Name + ", barrel", "Other",Solid(SolidForm.Cylinder, new Vec3d(breech + length / 2, volume.CenterM.Y, volume.CenterM.Z), forward, length, 1.7 * calibre, 1.7 * calibre));
            }
            foreach (var part in parts.Where(p => p.Outside && p.SelfSmokeCharges > 0).DistinctBy(p => p.UniqueID))
                OnTheSides(part);
            foreach (var part in parts.Where(p => p.Propulsion is GroundPropulsionKind.ThrustFan or GroundPropulsionKind.SwimDrive).DistinctBy(p => p.UniqueID))
                AtTheStern(part);
            TailRotor();
            Exhausts(parts.Where(p => p.Propulsion == GroundPropulsionKind.JetExhaust).ToList());
            Propellers(parts.Where(p => p.Propulsion == GroundPropulsionKind.Propeller).ToList());
            return gear;

            // Beside the hull, down to the ground: a wheel at each end of an axle, or a track, which goes as high as its part does in the hull, but in proportion to its wheels. Tracks under the hull are where they are.
            void Wheels(string slot, GroundComponentBlueprint part, Vec3d at, Vec3d half)
            {
                bool axle = GroundHullLayout.IsAxle(part), track = part.Wheels > 1, under = track && IsUnder(blocks, at.Z + half.Z);
                double ground = wheelsOn, wheel = part.WheelM;
                double wide = axle ? part.WheelWideM : 2 * half.Y, top = ground + (track ? Math.Clamp(at.Z + half.Z - ground, GroundHullLayout.TrackOverWheel * wheel, 1.9 * wheel) : wheel), middle = (ground + top) / 2;
                Add(slot, track ? $"{part.Name}: {part.Wheels} road wheels" : part.Name, "Other", (axle ? new[] { 1, -1 } : new[] { at.Y < 0 ? -1 : 1 }).Select(left =>
                {
                    double y = under ? at.Y : left * (SideOf(left, top) + BesideM + wide / 2 + (track ? Math.Abs(at.Y) - half.Y - innermost : 0));
                    return track ? Solid(SolidForm.Cuboid, new Vec3d(at.X, y, middle), forward, 2 * half.X, wide, top - ground) : Solid(SolidForm.Cylinder, new Vec3d(at.X, y, middle), across, wide, wheel, wheel);
                }).ToArray());
            }

            // The propeller or the nozzle of a vessel behind its stern, and the skirt all round the lower half of a hovercraft, down to the ground.
            void OnWater(string slot, GroundComponentBlueprint part, Vec3d at)
            {
                if (blocks.Count == 0)
                    return;
                double belly = blocks[0].Levels[0].ZM, deck = blocks[0].Levels[^1].ZM, rear = blocks[0].Levels.Min(l => l.RearM), front = blocks[0].Levels.Max(l => l.FrontM), wide = 2 * blocks[0].Levels.Max(l => l.HalfWidthM), round = 2 * part.BladeM;
                if (part.Mobility == GroundMobility.Hover)
                {
                    double ground = belly - 0.4, top = belly + 0.5 * (deck - belly);
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d((rear + front) / 2, blocks[0].CentreYM, (ground + top) / 2), forward, front - rear + 1.9, wide + 0.9, top - ground));
                }
                else
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cylinder, new Vec3d(rear - 0.25, at.Y, part.Blades > 0 ? belly - 0.1 * round : belly + 0.5 * round + 0.05), forward, 0.45, round, round));
            }

            // The two fans of a hovercraft on the rear end of its deck; and the two nozzles of a swim drive low on the stern, with the board that keeps the bow wave off the front.
            void AtTheStern(GroundComponentBlueprint part)
            {
                if (blocks.Count == 0)
                    return;
                var body = blocks[0];
                double belly = body.Levels[0].ZM, deck = body.Levels[^1].ZM, rear = body.Levels.Min(l => l.RearM), half = body.Levels.Max(l => l.HalfWidthM);
                bool fans = part.Propulsion == GroundPropulsionKind.ThrustFan;
                double round = fans ? 2.24 * part.BladeM : 2 * part.BladeM, y = fans ? round / 2 + 0.03 : 0.55 * half;
                foreach (int left in new[] { 1, -1 })
                    Add($"{part.UniqueID}.{left}", part.Name, "Other", Solid(SolidForm.Cylinder, fans ? new Vec3d(rear + 0.1, body.CentreYM + left * y, deck + round / 2 + 0.05) : new Vec3d(rear - 0.12, body.CentreYM + left * y, belly + round / 2 + 0.05), forward, fans ? part.SizeM[0] : 0.35, round, round));
                if (fans)
                    return;
                var nose = body.Levels.MaxBy(l => l.FrontM)!;
                Add($"{part.UniqueID}.vane", part.Name + ", trim vane", "Other", Solid(SolidForm.Cuboid, new Vec3d(nose.FrontM + 0.28, body.CentreYM, nose.ZM + 0.2), forward, 0.5, 1.8 * half, 0.5));
            }

            // Along the side of the body from hips in it down to the ground, which is as far under the belly as the legs are high.
            void Legs(string slot, GroundComponentBlueprint part, Vec3d at, Vec3d half)
            {
                double ground = floor - part.LegM, top = at.Z + half.Z, foot = GroundGoing.FootLongM(part.LegM);
                // As far out as the legs reach, with the hips close beside the hull.
                double wide = LegRoomM(at.Z - ground, part.Legs, foot);
                double rear = blocks.Count > 0 ? blocks[0].Levels.Min(l => l.RearM) : at.X - half.X, front = blocks.Count > 0 ? blocks[0].Levels.Max(l => l.FrontM) : at.X + half.X;
                // The feet are clear of one another, also on a short hull.
                double apart = part.Legs < 2 ? 0 : Math.Max(0.74 * (front - rear) / (part.Legs - 1), 1.35 * foot);
                int left = at.Y < 0 ? -1 : 1;
                Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(part.Legs < 2 ? at.X : (rear + front) / 2, left * (SideOf(left, top) + BesideM + wide / 2), (ground + top) / 2), forward, apart * (part.Legs - 1) + 1.2 * foot, wide, top - ground));
            }

            // The same as GroundModel3D.LegRoomM, which draws the legs in that room.
            static double LegRoomM(double hip, int legs, double foot)
            {
                double thick = 0.055 * hip + 0.05, splay = 0.3 + 0.24 * hip, hipOut = Math.Min(0.42 * splay, 1.05 * thick + 0.01);
                double At(double share) => hipOut + (share - 0.42) * splay * 0.35;
                double knee = At(legs > 2 ? 0.82 : 0.62) + 1.25 * thick;
                double footOut = At(0.56) + Math.Max(0.35 * foot, 1.05 * thick);
                return Math.Max(Math.Max(hipOut + 1.3 * thick, knee), footOut) + 0.02;
            }

            // How far the hull goes out to one side, where it is no higher than this.
            double SideOf(int left, double top) => corners?.Where(c => c.Z <= top).Max(c => left * c.Y) ?? target.Scene.Hull!.Stations.Max(s => s.HalfWidthM);

            // The top of the hull over a place in it.
            double? RoofOver(Vec3d at) => blocks.Where(b => at.X > b.Levels[^1].RearM && at.X < b.Levels[^1].FrontM && Math.Abs(at.Y - b.CentreYM) < b.Levels[^1].HalfWidthM).Select(b => (double?)b.Levels[^1].ZM).Max();

            // What looks or reaches out of the roof, or under the chin of an aircraft, and a rotor turning over it.
            void OverTheRoof(string slot, GroundComponentBlueprint part, Vec3d at, Vec3d half)
            {
                if (part.Lift == GroundLiftKind.Rotors && part.BladeM > 0)
                {
                    // Its housing ends where the plate over it does.
                    double hub = at.Z + half.Z + (design.CustomHull is { Spec: var s } ? s.ClearanceM + s.RoofMm / 1000 : 0) + 0.06 + 0.05 * part.BladeM;
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(at.X, at.Y, hub - 0.05), forward, 2 * part.BladeM, 2 * part.BladeM, 0.1));
                }
                else if (part.Lift == GroundLiftKind.FanPods)
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, at, forward, GroundHullLayout.DuctM(part), GroundHullLayout.DuctM(part), GroundHullLayout.DuctHighM(part)));
                else if (part.Lift == GroundLiftKind.FlappingWings)
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, at + new Vec3d(0, (at.Y < 0 ? -0.5 : 0.5) * part.BladeM, 0), forward, GroundHullLayout.BeatingChordM(part), part.BladeM, part.SizeM[2]));
                else if (flies && part.SpotsShare > 1 && blocks.Count > 0)
                {
                    double ball = Math.Clamp(0.5 * Math.Min(part.SizeM[1], part.SizeM[2]), 0.28, 0.5);
                    var chin = blocks[0].Levels[0];
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(Math.Max(chin.RearM + ball, chin.FrontM - 0.7), blocks[0].CentreYM, chin.ZM - 0.3 * ball), forward, ball, ball, ball));
                }
                else if (!flies && part.Lift == GroundLiftKind.None && (part.RepairSkill > 0 || part.ProcessKgPerDay > 0 || part.SpotsShare > 1 || GroundGunMounts.IsSight(part)) && RoofOver(at) is { } roof)
                {
                    double high = (part.RepairSkill > 0 ? 1.1 : part.ProcessKgPerDay > 0 ? 0.35 : IsRadar(part) ? 1.8 : 0.9) * part.SizeM[2];
                    Add(slot, part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(at.X, at.Y, roof + high / 2), forward, part.SizeM[0], part.SizeM[1], high));
                }
            }

            // At the end of the boom behind a rotor that is alone: it keeps the body from turning with it.
            void TailRotor()
            {
                if (parts.Where(p => p.Lift == GroundLiftKind.Rotors).ToList() is not [{ BladeM: > 0 } main] || blocks.FirstOrDefault(b => b.Name == "tail boom") is not { } boom)
                    return;
                double round = 0.36 * main.BladeM;
                Add("tail-rotor", "Tail rotor", "Other", Solid(SolidForm.Cylinder, new Vec3d(boom.Levels[0].RearM + 0.12, boom.CentreYM + boom.Levels[0].HalfWidthM + 0.12, (boom.Levels[0].ZM + boom.Levels[^1].ZM) / 2), new Vec3d(0, 1, 0), 0.1, round, round));
            }

            // On both sides of the turret, or of the hull, near the front of its top.
            void OnTheSides(GroundComponentBlueprint part)
            {
                if ((blocks.FirstOrDefault(b => b.Name == "turret") ?? blocks.FirstOrDefault()) is not { } block)
                    return;
                var (under, over) = (block.Levels[^2], block.Levels[^1]);
                double z = Math.Max(over.ZM - 0.22, (under.ZM + over.ZM) / 2), t = (z - under.ZM) / (over.ZM - under.ZM), halfWidth = under.HalfWidthM + t * (over.HalfWidthM - under.HalfWidthM), front = under.FrontM + t * (over.FrontM - under.FrontM);
                double length = Math.Min(part.SizeM[0] * Math.Max(1, part.SelfSmokeCharges), front - under.RearM);
                foreach (int left in new[] { 1, -1 })
                    Add($"{part.UniqueID}.{left}", part.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(front - 0.1 - length / 2, block.CentreYM + left * (halfWidth + part.SizeM[1] / 2), z), forward, length, part.SizeM[1], part.SizeM[2]));
            }

            // Out of the rear of the body behind the engines, side by side: four are two over two. As wide as the engines they are for, but no wider than there is body for them.
            void Exhausts(List<GroundComponentBlueprint> exhausts)
            {
                if (exhausts.Count == 0 || blocks.Count == 0)
                    return;
                var engines = target.Scene.Modules!.Where(m => parts.First(p => p.UniqueID == m.DesignId) is { Kind: GroundComponentKind.Engine } e && GroundPropulsion.DriveOf(e) is GroundDrive.Jet or GroundDrive.GasTurbine)
                    .Select(m => target.Scene.Geometry3D!.Modules.First(g => g.SlotId == m.SlotId)).ToList();
                // The first block is the body; wings, fin and tail are others.
                var body = blocks[0];
                double low = body.Levels[0].ZM, high = body.Levels[^1].ZM, rear = body.Levels.Min(l => l.RearM), engine = engines.Count == 0 ? 0.8 : engines.Average(e => 2 * Math.Min(e.HalfExtentsM.Y, e.HalfExtentsM.Z));
                int rows = exhausts.Count > 3 ? 2 : 1, inRow = (exhausts.Count + rows - 1) / rows;
                double wide = Math.Min(0.8 * engine, 0.9 * Math.Min(2 * body.Levels.Max(l => l.HalfWidthM) / inRow, (high - low) / rows)), middle = engines.Count == 0 || rows > 1 ? (low + high) / 2 : Math.Clamp(engines.Average(e => e.CenterM.Z), low + wide / 2, high - wide / 2);
                for (int i = 0; i < exhausts.Count; i++)
                {
                    var part = exhausts[i];
                    double share = Math.Clamp(wide, 0.25, 1.6) / (part.SizeM[1] / part.NozzleShare), length = part.SizeM[0] * share, across = part.SizeM[1] * share;
                    var at = new Vec3d(rear + 0.08 - length / 2, body.CentreYM + (i % inRow - (inRow - 1) / 2.0) * 1.08 * across, middle + (rows - 1) * (0.5 - i / inRow) * 1.08 * across);
                    Add($"{part.UniqueID}.{i + 1}", part.Name, "Other", Solid(SolidForm.Cylinder, at, forward, length, across, across));
                }
            }

            // One on the nose, two in front of the wings, three on both, and four two on each wing. Those on the wings have a nacelle that reaches back to the middle of the wing.
            void Propellers(List<GroundComponentBlueprint> propellers)
            {
                if (propellers.Count == 0 || blocks.Count == 0)
                    return;
                var body = blocks[0];
                int next = 0;
                if (propellers.Count % 2 == 1)
                {
                    var part = propellers[next++];
                    var nose = body.Levels.MaxBy(l => l.FrontM)!;
                    Put(part, nose.FrontM - 0.03, body.CentreYM, nose.ZM, 0);
                }
                int onEach = (propellers.Count - next) / 2;
                foreach (int left in new[] { 1, -1 })
                {
                    var wing = target.Scene.Modules!.Where(m => parts.First(p => p.UniqueID == m.DesignId).Lift == GroundLiftKind.Wings).Select(m => target.Scene.Geometry3D!.Modules.First(g => g.SlotId == m.SlotId)).OrderByDescending(g => left * g.CenterM.Y).FirstOrDefault();
                    if (wing == null)
                        return;
                    double side = body.Levels.Max(l => l.HalfWidthM) + left * body.CentreYM;
                    for (int i = 0; i < onEach; i++)
                    {
                        var part = propellers[next++];
                        double y = Math.Min(side + 0.1 + part.BladeM * (1 + 2.1 * i), left * wing.CenterM.Y + wing.HalfExtentsM.Y);
                        Put(part, wing.CenterM.X + wing.HalfExtentsM.X + 0.12, left * y, wing.CenterM.Z, wing.HalfExtentsM.X + 0.12);
                    }
                }

                // Its back is at x, and the nacelle goes on from there.
                void Put(GroundComponentBlueprint part, double x, double y, double z, double nacelle)
                    => Add($"{part.UniqueID}.{next}", part.Name, "Other", Solid(SolidForm.Cylinder, new Vec3d(x + (part.SizeM[0] - nacelle) / 2, y, z), forward, part.SizeM[0] + nacelle, 2 * part.BladeM, 2 * part.BladeM));
            }
        }

        var ahead = new Vec3d(0, 0, 1);
        double tall = target.Scene.Hull!.LengthM;
        // Heavy equipment stacked down the back can reach past the hull's stations: then take the nearest station, not none.
        double Out(double x, Func<HullStation, double> half)
        {
            var stations = target.Scene.Hull.Stations;
            var near = stations.Where(s => Math.Abs(s.XM - x) < 0.15 * tall).ToList();
            return near.Count > 0 ? near.Max(half) : stations.MinBy(s => Math.Abs(s.XM - x)) is { } nearest ? half(nearest) : 0;
        }
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Gun && GroundDesigner.ForSoldiers(p)) is { } weapon)
        {
            double length = 0.6 * Math.Cbrt(weapon.MassKg), thick = 0.045 * Math.Cbrt(weapon.MassKg);
            double x = 0.76 * tall, side = -0.5 * Out(x, s => s.HalfWidthM), front = Out(x, s => s.HalfHeightM);
            Add("weapon", weapon.Name, "Other",Solid(SolidForm.Cuboid, new Vec3d(x, side, front + length * 0.3), ahead, length * 0.6, thick, thick * 1.8),
                Solid(SolidForm.Cylinder, new Vec3d(x + thick * 0.4, side, front + length * 0.8), ahead, length * 0.4, thick * 0.5, thick * 0.5));
        }
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Gun && !GroundDesigner.ForSoldiers(p)) is { } mounted)
        {
            // Over the left shoulder.
            double x = 0.93 * tall, side = Out(0.8 * tall, s => s.HalfWidthM);
            Add("mounted", mounted.Name, "Other", Solid(SolidForm.Cuboid, new Vec3d(x, side, mounted.SizeM[0] / 4), ahead, mounted.SizeM[0], mounted.SizeM[1], mounted.SizeM[2]));
        }
        double carried = parts.Where(p => p.Kind == GroundComponentKind.Ammunition).Sum(p => p.MassKg);
        if (carried > 0)
        {
            double size = 0.1 * Math.Cbrt(carried), x = 0.53 * tall;
            Add("ammunition", "Ammunition", "Cargo",Solid(SolidForm.Cuboid, new Vec3d(x, 0, Out(x, s => s.HalfHeightM) + size * 0.25), new Vec3d(1, 0, 0), size, 2 * size, size * 0.5));
        }
        // What is light hangs on the chest, the rest is a pack on the back, one over the other.
        double top = 0.8 * tall;
        foreach (var (item, i) in parts.Where(GroundDesigner.IsEquipment).Select((item, i) => (item, i)))
        {
            double size = 0.13 * Math.Cbrt(item.MassKg), x = item.MassKg < 3 ? 0.7 * tall : top - size;
            double z = item.MassKg < 3 ? Out(x, s => s.HalfHeightM) + size * 0.25 : -Out(x, s => s.HalfHeightM) - size * 0.4;
            Add($"equipment.{i}", item.Name, "Cargo", Solid(SolidForm.Cuboid, new Vec3d(x, 0, z), new Vec3d(1, 0, 0), 1.4 * size, 1.2 * size, item.MassKg < 3 ? size * 0.5 : size * 0.8));
            if (item.MassKg >= 3)
                top -= 1.45 * size;
        }
        return gear;
    }
}

/// <summary>One shot of the unit designer's test fire, to look at.</summary>
/// <param name="Results">What every shot from that side did, in the order of their numbers.</param>
/// <param name="Words">What this one did.</param>
public sealed record GroundTestShot(GroundDesignPreview Target, DuelReplay Shot, int Number, IReadOnlyList<GroundCondition> Results, string Words, bool Coarse);
