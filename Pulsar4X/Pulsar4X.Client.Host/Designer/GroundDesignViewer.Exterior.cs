using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;
using Rib = Pulsar4X.Client.GroundModel3D.Rib;

namespace Pulsar4X.Client;

/// <summary>
/// How a unit looks from outside: a soldier standing in full kit, wings, tails and pylons instead of the boxes round them, and in its paint a round body on an aircraft, and hatches, lights, fenders and the like on a vehicle.
/// All of it is drawn over the plates that the damage engine shoots at. Those stay as they are, and are what the pointer meets.
/// </summary>
public sealed partial class GroundDesignViewer
{
    /// <summary>The paint of aircraft, the second colour in it, and what is lighter under them.</summary>
    static readonly Vector3 _airColour = new(0.50f, 0.56f, 0.60f), _airPatches = new(0.36f, 0.42f, 0.46f), _airBelly = new(0.66f, 0.70f, 0.72f);
    /// <summary>The second colour in the paint of vehicles, which are otherwise as their parts.</summary>
    static readonly Vector3 _patches = new(0.33f, 0.37f, 0.27f);

    /// <summary>Outside, a unit is in its paint. Otherwise its colours tell of its armour, by <see cref="Paints"/>.</summary>
    public bool Painted { get; set; } = true;

    bool _dressed;
    /// <summary>The plates round a wing, tail or pylon, by their place in the model's list. They are not drawn with the part models, but the pointer meets them.</summary>
    readonly HashSet<int> _wrapped = new();
    /// <summary>What is left to be seen of the figures of parts inside a body that is dressed, by their slots.</summary>
    readonly Dictionary<string, IReadOnlyList<XRayRenderer.ModuleTri>> _seen = new();

    bool CanBePainted(GroundDesignPreview shown) => Looks == Look.Outside && shown.Exact && _shot == null;
    bool InPaint(GroundDesignPreview shown) => Painted && CanBePainted(shown);
    /// <summary>With all that is on it for its looks. The colours that tell of the armour are on the bare plates.</summary>
    bool Dressed(GroundDesignPreview shown) => _gear && InPaint(shown);

    static bool Flies(GroundDesignPreview shown) => shown.Parts.Values.Any(p => p.Lift != GroundLiftKind.None);

    /// <summary>The block that each plate of the model is of, by its name: the longest, for the name of a stub wing has that of a wing in it.</summary>
    static List<string> BlocksOf(GroundDesignPreview shown, ReplayModel3D model)
    {
        var blocks = shown.Blocks.Select(b => (b.Name, InPlate: b.Name + " ")).OrderByDescending(b => b.Name.Length).ToList();
        return model.Plates.Select(p => blocks.FirstOrDefault(b => p.Name.Contains(b.InPlate)).Name ?? "").ToList();
    }

    /// <summary>A block that is only a box round a wing, a tail or what hangs from a pylon. The roots and blades of beating wings have names of their own.</summary>
    internal static bool IsWrapper(string block) => block is "fin" or "tailplane" or "tail boom" || block.StartsWith("pylon ") || block.StartsWith("wing ") && char.IsAsciiDigit(block[5]);

    static float F(double v) => (float)v;

    /// <summary>The figures of the parts of an aircraft that fly it, each with where its middle is.</summary>
    static List<(GroundComponentBlueprint Part, Vector3 At, Vector3 Size)> Modules(GroundDesignPreview shown, Func<GroundComponentBlueprint, bool> which)
        => shown.Model.Modules.Where(m => shown.Parts.TryGetValue(m.SlotId, out var part) && which(part)).Select(m => (shown.Parts[m.SlotId], V((m.Min + m.Max) * 0.5), V(m.Max - m.Min))).ToList();

    static GroundModel3D WingFigure(GroundDesignPreview shown, GroundComponentBlueprint part, Vector3 at, Vector3 size, int left)
    {
        if (shown.Blocks.Count == 0)
            return GroundModel3D.MakeWing(size, left, GroundDesignPreview.IsSwept(part));
        var body = shown.Blocks[0];
        float low = F(body.Levels[0].ZM), high = F(body.Levels[^1].ZM), root = left == 0 ? 0 : MathF.Abs(at.Y) - size.Y / 2;
        // To a little way into the body that it is under or over.
        float reach = at.Z < low ? low + 0.05f - at.Z : at.Z > high ? high - 0.05f - at.Z : 0;
        return GroundModel3D.MakeWing(size, left, GroundDesignPreview.IsSwept(part), F(body.Levels.Max(l => l.HalfWidthM)) - root, reach);
    }

    /// <summary>All that is on the outside besides the figures of the parts, by a name for each.</summary>
    IEnumerable<(string Name, GroundModel3D Figure)> ExteriorOf(GroundDesignPreview shown, ReplayModel3D model)
    {
        if (shown.Blocks.Count == 0)
            yield break;
        bool flies = Flies(shown);
        var ribs = flies && _dressed ? BodyOf(shown) : null;
        if (flies)
        {
            foreach (var tail in TailOf(shown, ribs))
                yield return tail;
            if (Struts(shown) is { Faces.Count: > 0 } struts)
                yield return ("struts", struts);
        }
        if (!_dressed)
            yield break;
        bool vessel = shown.Blocks.Any(b => b.Name.StartsWith("bow "));
        yield return ("skin", Skin(shown, model, ribs != null, vessel));
        if (vessel)
            yield return ("vessel", HullFigure(shown));
        if (ribs != null)
            foreach (var part in Fuselage(shown, ribs))
                yield return part;
        else if (shown.Parts.Values.Any(p => p.Kind == GroundComponentKind.Engine))
            yield return ("fittings", OnTheArmour(shown));
    }

    /// <summary>The outermost plates, for the paint that goes over them: without those that a round body, the hull of a vessel or a figure is there for.</summary>
    static GroundModel3D Skin(GroundDesignPreview shown, ReplayModel3D model, bool round, bool vessel)
    {
        var skin = GroundModel3D.Exterior();
        var blocks = BlocksOf(shown, model);
        for (int i = 0; i < model.Plates.Count; i++)
        {
            var p = model.Plates[i];
            if (p.Bulkhead || p.Layer != 0 || shown.Plates[i].Open)
                continue;
            string block = blocks[i];
            if (IsWrapper(block) || block.StartsWith("rotor blade ") || block.StartsWith("fan pod ") || block.StartsWith("fan duct ") || block.StartsWith("wing blade ") || round && IsRounded(block) || vessel && IsUnderTheHull(block))
                continue;
            skin.Faces.Add(new(V(model.Vertices[p.A]), V(model.Vertices[p.B]), V(model.Vertices[p.C]), V(p.Normal), block.StartsWith("frame ") ? GroundPaint.SideDark : GroundPaint.Side, false));
        }
        return skin;
    }

    /// <summary>A block of an aircraft that has a round housing over it in its paint.</summary>
    static bool IsRounded(string block) => block is "hull" or "turret" || new[] { "mast ", "wing root ", "stub wing ", "thrusters " }.Any(block.StartsWith);

    // ----- aircraft -----

    /// <summary>The frames of the round body of an aircraft, from the rear: from the end of its tail, or round its exhausts, over the wings to the nose or the propeller on it.</summary>
    List<Rib> BodyOf(GroundDesignPreview shown)
    {
        var hull = shown.Blocks[0];
        float low = F(hull.Levels[0].ZM), high = F(hull.Levels[^1].ZM), tall = high - low, wide = F(hull.Levels.Max(l => l.HalfWidthM)), y = F(hull.CentreYM);
        float rear = F(hull.Levels.Min(l => l.RearM)), front = F(hull.Levels.Max(l => l.FrontM)), long_ = front - rear;
        float X(float share) => rear + share * long_;
        var wings = Modules(shown, p => p.Lift == GroundLiftKind.Wings);
        // It goes down round the roots of the wings, or up round them.
        float belly = wings.Where(w => w.At.Z < low).Select(w => w.At.Z - 0.07f).Append(low).Min(), top = wings.Where(w => w.At.Z > high).Select(w => w.At.Z + 0.07f).Append(high + 0.02f).Max();
        var ribs = new List<Rib>();

        var exhausts = OutsideRooms(shown, GroundPropulsionKind.JetExhaust);
        if (exhausts.Count > 0)
        {
            Vector3 from = exhausts.Select(e => V(e.Min)).Aggregate(Vector3.Min), to = exhausts.Select(e => V(e.Max)).Aggregate(Vector3.Max), half = (to - from) / 2 * 1.05f, middle = (from + to) / 2;
            bool burns = shown.Parts.Values.Any(p => p.Afterburner);
            ribs.Add(new(from.X + (burns ? 0.42f : 0.66f) * (to.X - from.X), half.Y, middle.Z - half.Z, middle.Z + half.Z, exhausts.Count == 1 ? 2 : 3.5f));
            ribs.Add(new(X(0.13f), 0.98f * wide, low + 0.03f * tall, high, 2.6f));
        }
        else if (Boom(shown) is { } boom)
        {
            float middle = F(boom.Levels[0].ZM + boom.Levels[^1].ZM) / 2, end = F(boom.Levels[0].RearM);
            ribs.Add(new(end - 0.2f, 0.07f, middle - 0.07f, middle + 0.09f, 2));
            ribs.Add(new(end - 0.05f, 0.11f, middle - 0.11f, middle + 0.12f, 2));
            ribs.Add(new(end + 0.6f * (rear - end), 0.17f, middle - 0.18f, middle + 0.17f, 2));
            ribs.Add(new(X(-0.03f), 0.45f * wide, middle - 0.4f * tall, high - 0.05f * tall, 2.2f));
            ribs.Add(new(X(0.17f), 0.97f * wide, low + 0.03f * tall, high, 2.5f));
        }
        else
        {
            bool tail = shown.Blocks.Any(b => b.Name == "fin");
            float cone = ConeM(shown), middle = high - 0.28f * tall;
            if (tail)
            {
                ribs.Add(new(rear - cone, 0.04f, middle - 0.05f, middle + 0.05f, 2));
                ribs.Add(new(rear - cone + 0.12f, 0.11f, middle - 0.13f, middle + 0.13f, 2));
                ribs.Add(new(rear - 0.45f * cone, 0.5f * wide, high - 0.66f * tall, high - 0.05f * tall, 2.2f));
            }
            else
            {
                ribs.Add(new(rear - cone, 0.3f * wide, low + 0.42f * tall, high - 0.22f * tall, 2.6f));
                ribs.Add(new(rear - 0.4f * cone, 0.76f * wide, low + 0.2f * tall, high - 0.07f * tall, 2.6f));
            }
            ribs.Add(new(X(0.13f), 0.98f * wide, low + 0.03f * tall, high, 2.6f));
        }

        ribs.Add(new(X(0.38f), 1.03f * wide, belly, top, 2.6f));
        ribs.Add(new(X(0.62f), 1.03f * wide, belly, top, 2.6f));
        ribs.Add(new(X(0.8f), 0.97f * wide, low, high, 2.5f));
        if (NosePropeller(shown) is { } propeller)
        {
            // Down to the ring of the propeller's hub.
            float hub = 1.35f * Math.Clamp(0.1f * F(propeller.Max.Y - propeller.Min.Y), 0.12f, 0.34f), middle = F(propeller.Min.Z + propeller.Max.Z) / 2;
            ribs.Add(new(X(0.93f), 0.45f * wide + 0.6f * hub, middle - 0.3f * (middle - low) - 0.6f * hub - 0.05f, middle + 0.4f * (high - middle) + 0.6f * hub, 2.2f));
            ribs.Add(new(front - 0.04f, hub, middle - hub, middle + hub, 2));
            return ribs;
        }
        bool fast = shown.Blocks.Any(b => b.Name == "fin") && Boom(shown) == null;
        float nose = fast ? Math.Clamp(1.1f * tall, 0.5f, 1.5f) : 0.42f * tall, tip = low + 0.36f * tall;
        ribs.Add(new(X(0.95f), 0.78f * wide, low + 0.05f * tall, low + 0.84f * tall, 2.3f));
        ribs.Add(new(front + 0.4f * nose, 0.44f * wide, low + 0.13f * tall, low + 0.62f * tall, 2.1f));
        ribs.Add(new(front + 0.9f * nose, (fast ? 0.13f : 0.2f) * wide, tip - 0.08f * tall, tip + 0.08f * tall, 2));
        ribs.Add(new(front + nose, 0.02f, tip - 0.015f, tip + 0.015f, 2));
        return ribs;
    }

    static GroundBlockBlueprint? Boom(GroundDesignPreview shown) => shown.Blocks.FirstOrDefault(b => b.Name == "tail boom");

    /// <summary>How far the tail of an aircraft that has nothing else at its rear goes on behind its hull.</summary>
    static float ConeM(GroundDesignPreview shown) => shown.Blocks.Any(b => b.Name == "fin") ? Math.Clamp(0.42f * F(shown.Blocks[0].Levels.Max(l => l.FrontM) - shown.Blocks[0].Levels.Min(l => l.RearM)), 0.8f, 2.8f) : 0.6f;

    static List<ReplayModule3D> OutsideRooms(GroundDesignPreview shown, GroundPropulsionKind kind) => shown.Gear.Where(g => OnTheOutside(shown, g)?.Propulsion == kind).ToList();

    static ReplayModule3D? NosePropeller(GroundDesignPreview shown) => OutsideRooms(shown, GroundPropulsionKind.Propeller).FirstOrDefault(p => Math.Abs((p.Min.Y + p.Max.Y) / 2 - shown.Blocks[0].CentreYM) < 0.05);

    IEnumerable<(string Name, GroundModel3D Figure)> Fuselage(GroundDesignPreview shown, List<Rib> ribs)
    {
        var hull = shown.Blocks[0];
        float y = F(hull.CentreYM), low = F(hull.Levels[0].ZM), high = F(hull.Levels[^1].ZM), tall = high - low, wide = F(hull.Levels.Max(l => l.HalfWidthM)), long_ = F(hull.Levels.Max(l => l.FrontM) - hull.Levels.Min(l => l.RearM));
        bool blows = OutsideRooms(shown, GroundPropulsionKind.JetExhaust).Count > 0;
        // Its panels meet in thin dark lines.
        var seams = new[] { 0.16f, 0.36f, 0.68f, 0.88f }.Select(s => F(hull.Levels.Min(l => l.RearM)) + s * long_).ToList();
        yield return ("fuselage", GroundModel3D.Exterior().Shell(ribs, y, (x, _) => seams.Any(s => MathF.Abs(x - s) < 0.008f) ? GroundPaint.SideDark : GroundPaint.Side,
            NosePropeller(shown) != null ? GroundPaint.Dark : null, blows ? GroundPaint.Dark : null, seams.SelectMany(s => new[] { s - 0.008f, s + 0.008f })));

        var crew = Modules(shown, p => p.Kind == GroundComponentKind.Crew);
        var turret = shown.Blocks.FirstOrDefault(b => b.Name == "turret");
        var masts = shown.Blocks.Where(b => b.Name.StartsWith("mast ")).ToList();
        if (crew.Count > 0)
        {
            float from = crew.Min(c => c.At.X - c.Size.X / 2), to = crew.Max(c => c.At.X + c.Size.X / 2);
            float half = Math.Clamp(turret == null ? crew.Max(c => MathF.Abs(c.At.Y - y) + c.Size.Y / 2) + 0.05f : F(turret.Levels.Max(l => l.HalfWidthM)), 0.3f, 0.9f * wide), top = turret == null ? high + 0.34f : F(turret.Levels[^1].ZM) + 0.05f;
            // The back goes on under what stands on it.
            float back = turret == null ? from : MathF.Min(from, F(turret.Levels[^1].RearM));
            if (turret != null && masts.Count == 1)
                back = MathF.Min(back, F(masts[0].Levels[0].RearM));
            var places = crew.Select(c => c.At.X).Order().ToList();
            yield return ("cockpit", GroundModel3D.Exterior().Cockpit(ribs, y, from, to, half, top, back, places.Skip(1).Zip(places, (a, b) => (a + b) / 2).Where((_, i) => places[i + 1] - places[i] > 0.3f)));
            if (blows)
            {
                float front = MathF.Min(from + 0.1f, F(hull.Levels.Min(l => l.RearM)) + 0.8f * long_), deep = Math.Clamp(0.26f * wide, 0.12f, 0.4f);
                var intakes = GroundModel3D.Exterior();
                foreach (int left in new[] { -1, 1 })
                    intakes.Intake(front - 0.42f * long_, front, y + left * (wide + 0.12f * deep), low + 0.56f * tall, 0.58f * tall, deep);
                yield return ("intakes", intakes);
            }
        }

        var housings = GroundModel3D.Exterior();
        foreach (var block in shown.Blocks.Where(b => b.Name is not ("hull" or "turret") && IsRounded(b.Name)))
        {
            float half = F(block.Levels[0].HalfWidthM), middle = F(block.CentreYM);
            Vector3 from = new(F(block.Levels[0].RearM), middle - half, F(block.Levels[0].ZM)), to = new(F(block.Levels[0].FrontM), middle + half, F(block.Levels[^1].ZM));
            if (block.Name.StartsWith("stub wing "))
                housings.StubWing((from + to) / 2, 1.15f * (to.X - from.X), 1.2f * (to.Z - from.Z), half + 0.1f);
            else if (block.Name.StartsWith("thrusters "))
                housings.Shell(new Rib[]
                {
                    new(from.X - 0.35f, 0.45f * half, from.Z + 0.5f * (to.Z - from.Z), to.Z + 0.1f, 3), new(from.X, 0.95f * half, from.Z + 0.04f, to.Z + 0.15f, 3.6f), new(to.X, 0.95f * half, from.Z + 0.04f, to.Z + 0.15f, 3.6f),
                    new(to.X + 0.4f, 0.4f * half, from.Z + 0.5f * (to.Z - from.Z), to.Z + 0.1f, 3),
                }, middle);
            else if (block.Name.StartsWith("mast "))
                housings.Housing(from, to, 0.25f, 0.35f, 0.8f);
            else
                housings.Housing(from, to, 0.25f, 0.2f, 0.35f);
        }
        if (housings.Faces.Count > 0)
            yield return ("housings", housings);
    }

    /// <summary>Fin, tailplane and tail boom. On the round body they are where that ends, and else at the end of the hull.</summary>
    static IEnumerable<(string Name, GroundModel3D Figure)> TailOf(GroundDesignPreview shown, List<Rib>? ribs)
    {
        var hull = shown.Blocks[0];
        float low = F(hull.Levels[0].ZM), high = F(hull.Levels[^1].ZM), wide = F(hull.Levels.Max(l => l.HalfWidthM)), y = F(hull.CentreYM), rear = F(hull.Levels.Min(l => l.RearM));
        bool swept = shown.Parts.Values.Any(p => p.Lift == GroundLiftKind.Wings && GroundDesignPreview.IsSwept(p)), whole = shown.Blocks.Any(b => b.Name == "fin");
        if (Boom(shown) is { } boom)
        {
            float middle = F(boom.Levels[0].ZM + boom.Levels[^1].ZM) / 2, end = F(boom.Levels[0].RearM);
            if (ribs == null)
                yield return ("boom", GroundModel3D.Exterior().Shell(new Rib[] { new(end - 0.2f, 0.07f, middle - 0.07f, middle + 0.09f, 2), new(end - 0.05f, 0.11f, middle - 0.11f, middle + 0.12f, 2), new(rear + 0.02f, 0.2f, middle - 0.18f, middle + 0.18f, 2) }, y));
            yield return ("fin", GroundModel3D.MakeFin(new(end - 0.15f, y, middle + 0.03f), 0.8f, whole ? 1.4f : 1.05f, 0.55f));
            yield return ("tailplane", GroundModel3D.MakeTailplane(new(end + 0.75f, y, middle), 0.6f, 0.05f, whole ? 1.6f : 1.05f, false));
        }
        else if (whole)
        {
            bool cone = ribs != null && ribs[0].X < rear - 0.01f && ribs[0].Half < 0.1f;
            float end = cone ? ribs![0].X + 0.1f : rear, chord = 1.4f, deep = 1.15f;
            var under = ribs == null ? new Rib(end, wide, low, high) : GroundModel3D.RibAt(ribs, end + 0.3f * chord);
            yield return ("fin", GroundModel3D.MakeFin(new(end, y, under.High - (ribs == null ? 0.01f : 0.1f)), chord, 1.5f, swept ? 0.75f : 0.42f));
            var beside = ribs == null ? under : GroundModel3D.RibAt(ribs, end + 0.5f * deep);
            yield return ("tailplane", GroundModel3D.MakeTailplane(new(end - 0.05f, y, ribs == null ? low + 0.6f * (high - low) : (beside.Low + beside.High) / 2 + 0.1f * (beside.High - beside.Low)), deep, cone ? 0.02f : 0.85f * beside.Half, MathF.Max(1.9f, wide + 1.2f), swept));
        }
    }

    /// <summary>From the wing, or from the belly where there is none over it, down to each rack and store that hangs there.</summary>
    static GroundModel3D Struts(GroundDesignPreview shown)
    {
        var struts = GroundModel3D.Exterior();
        var pylons = shown.Blocks.Where(b => b.Name.StartsWith("pylon ")).ToList();
        var hung = Modules(shown, p => p.Kind is GroundComponentKind.Gun or GroundComponentKind.Ammunition).Where(m => pylons.Any(b => m.At.Z > b.Levels[0].ZM && m.At.Z < b.Levels[^1].ZM && m.At.X > b.Levels[0].RearM && m.At.X < b.Levels[0].FrontM && Math.Abs(m.At.Y - b.CentreYM) < b.Levels[0].HalfWidthM)).ToList();
        var wings = Modules(shown, p => p.Lift == GroundLiftKind.Wings);
        foreach (var (_, at, size) in hung)
        {
            // The second layer hangs from the first.
            if (hung.Any(o => o.At.Z > at.Z + 0.05f && MathF.Abs(o.At.X - at.X) < (o.Size.X + size.X) / 2 && MathF.Abs(o.At.Y - at.Y) < (o.Size.Y + size.Y) / 2))
                continue;
            float chord = Math.Clamp(0.5f * size.X, 0.25f, 0.75f);
            var foot = at + new Vector3(0, 0, size.Z / 2);
            var top = new Vector3(at.X, at.Y, F(shown.Blocks[0].Levels[0].ZM) + 0.14f);
            foreach (var (wing, middle, room) in wings.Where(w => w.At.Z > at.Z && MathF.Abs(at.Y - w.At.Y) < w.Size.Y / 2).Take(1))
            {
                bool across = MathF.Abs(middle.Y) < 0.01f;
                float span = across ? room.Y / 2 : room.Y, out_ = across ? MathF.Abs(at.Y - middle.Y) / span : (MathF.Abs(at.Y) - MathF.Abs(middle.Y)) / span + 0.5f;
                var (x, up, deep) = GroundModel3D.WingAt(out_, span, room.X, GroundDesignPreview.IsSwept(wing));
                float spare = MathF.Max(0, 0.42f * deep - chord / 2);
                top = new(Math.Clamp(at.X, middle.X + x - spare, middle.X + x + spare), at.Y, middle.Z + up);
            }
            if (top.Z > foot.Z + 0.03f)
                struts.Strut(top, foot, chord);
        }
        return struts;
    }

    // ----- vehicles -----

    /// <summary>What is on the armour of a vehicle: hatches, the shield of the gun, sheets over its running gear, lights, exhaust pipes and tools.</summary>
    GroundModel3D OnTheArmour(GroundDesignPreview shown)
    {
        var on = GroundModel3D.Exterior();
        var hull = shown.Blocks[0];
        // A vessel may have two, and other things on its deck. The raised part of a casemate has the gun and the hatches as a turret has.
        var turrets = shown.Blocks.Where(b => b.Name is "turret" or "casemate").ToList();
        var turret = turrets.FirstOrDefault();
        bool naval = IsNaval(shown);
        static (float Rear, float Front, float Half) At(GroundBlockBlueprint block, float z)
        {
            // At its top there is no level above.
            int above = block.Levels.FindIndex(l => l.ZM > z), k = above < 0 ? block.Levels.Count - 1 : Math.Max(1, above);
            var (a, b) = (block.Levels[k - 1], block.Levels[k]);
            float t = Math.Clamp((z - F(a.ZM)) / F(b.ZM - a.ZM), 0, 1);
            return (F(a.RearM + t * (b.RearM - a.RearM)), F(a.FrontM + t * (b.FrontM - a.FrontM)), F(a.HalfWidthM + t * (b.HalfWidthM - a.HalfWidthM)));
        }
        float y = F(hull.CentreYM), low = F(hull.Levels[0].ZM), nose = F(hull.Levels[^2].ZM), deck = F(hull.Levels[^1].ZM), tall = deck - low;
        var roof = At(hull, deck);
        // Things that stand on a roof already, which a hatch has to be clear of. A barrel is no hindrance: it is not over a roof of its own.
        var taken = shown.Gear.Where(g => shown.Parts.TryGetValue(g.SlotId["gear.".Length..], out var p) && p.Kind is not (GroundComponentKind.Gun or GroundComponentKind.RunningGear)).Select(g => (Low: V(g.Min), High: V(g.Max)))
            .Concat(shown.Blocks.Skip(1).Where(b => naval ? !IsUnderTheHull(b.Name) : b.Name is "hood" or "storey" or "refinery").Select(b => (Low: new Vector3(F(b.Levels[0].RearM), F(b.CentreYM - b.Levels[0].HalfWidthM), F(b.Levels[0].ZM)), High: new Vector3(F(b.Levels[0].FrontM), F(b.CentreYM + b.Levels[0].HalfWidthM), F(b.Levels[^1].ZM) - 0.01f)))).ToList();
        bool Clear(Vector3 from, Vector3 to) => !taken.Any(t => t.High.Z > from.Z && t.Low.X < to.X && t.High.X > from.X && t.Low.Y < to.Y && t.High.Y > from.Y);

        // Weapons with a barrel, and where that comes out.
        var guns = Modules(shown, p => p.Kind == GroundComponentKind.Gun);
        bool InTurret(Vector3 at) => turret != null && at.Z > turret.Levels[0].ZM;
        foreach (var slot in shown.Target.Scene.Modules!)
        {
            if (shown.Gear.FirstOrDefault(g => g.SlotId == "gear." + slot.SlotId) is not { } barrel || ShapeOf(slot.DesignId, shown.Parts.GetValueOrDefault(slot.SlotId)) is not { Kind: GroundPartForm.Gun or GroundPartForm.Laser or GroundPartForm.Railgun } shape)
                continue;
            var middle = V((barrel.Min + barrel.Max) * 0.5);
            var block = InTurret(middle) ? turrets.MinBy(t => MathF.Abs(F(t.Levels[0].RearM + t.Levels[0].FrontM) / 2 - (F(barrel.Min.X))))! : hull;
            float thick = shape.RingM + shape.BarrelThickM / 2, plate = At(block, middle.Z).Front, room = At(block, middle.Z).Half - MathF.Abs(middle.Y - F(block.CentreYM));
            float round = MathF.Min(Math.Clamp(3.6f * thick, 0.1f, 0.34f), 0.9f * MathF.Min(middle.Z - F(block.Levels[0].ZM), F(block.Levels[^1].ZM) - middle.Z));
            if (round > 0.05f)
                on.Mantlet(middle with { X = plate }, thick, round, MathF.Min(1.6f * round, 0.95f * room));
        }

        // The cab of a truck has windows, and what has a gun in it a cupola.
        var crew = Modules(shown, p => p.Kind == GroundComponentKind.Crew);
        bool cab = turret != null && !guns.Any(g => InTurret(g.At)) && shown.Plates.Zip(BlocksOf(shown, shown.Model)).Where(p => p.Second == "turret").Select(p => p.First.SteelMm).DefaultIfEmpty(0).Max() < 12;
        if (cab)
            Windows(on, turret!);
        else
        {
            var block = turret ?? hull;
            float z = F(block.Levels[^1].ZM), middle = F(block.CentreYM);
            var (rear, front, half) = At(block, z);
            float round = MathF.Min(0.27f, 0.52f * half);
            bool two = half > 0.7f;
            foreach (var (side, cupola) in two ? new[] { (0.5f, true), (-0.5f, false) } : new[] { (0f, true) })
                foreach (float share in new[] { 0.36f, 0.62f, 0.2f, 0.8f })
                {
                    var at = new Vector3(rear + share * (front - rear), middle + side * half, z);
                    float room = 1.15f * round;
                    if (at.X - room < rear || at.X + room > front || !Clear(at - new Vector3(room, room, 0), at + new Vector3(room, room, 0.3f)))
                        continue;
                    on.Hatch(at, Vector3.UnitZ, Vector3.UnitX, cupola ? round : 0.9f * round, cupola);
                    if (cupola)
                        on.Antenna(new(rear + 0.12f, middle - 0.72f * half, z), 1.5f);
                    break;
                }
        }

        if (naval)
        {
            OnTheDeck(on, shown, Clear);
            return on;
        }

        // The driver's hatch on the sloped front, on the side where there is no gun.
        var glacis = At(hull, nose);
        Vector3 up = Vector3.Normalize(new Vector3(roof.Front - glacis.Front, 0, deck - nose)), out_ = Vector3.Normalize(new Vector3(up.Z, 0, -up.X));
        float slope = Vector3.Distance(new(glacis.Front, 0, nose), new(roof.Front, 0, deck));
        if (!cab && out_.Z > 0.25f && slope > 0.75f)
            on.Hatch(new Vector3(glacis.Front, y + 0.45f * glacis.Half, nose) + 0.62f * slope * up, out_, -up, 0.24f, false);

        // On the deck behind the turret: slats over the engine, or hatches over those who ride there. An engine in front has its slats on the slope's end of the deck.
        var engines = Modules(shown, p => p.Kind == GroundComponentKind.Engine);
        float behind = turret == null ? roof.Front : At(turret, F(turret.Levels[0].ZM)).Rear, ahead = turret == null ? roof.Front : At(turret, F(turret.Levels[0].ZM)).Front;
        foreach (var engine in engines)
        {
            bool atRear = engine.At.X < (roof.Rear + roof.Front) / 2;
            float from = MathF.Max(atRear ? roof.Rear + 0.05f : ahead + 0.06f, engine.At.X - engine.Size.X / 2), to = MathF.Min(atRear ? behind - 0.06f : roof.Front - 0.06f, engine.At.X + engine.Size.X / 2), half = MathF.Min(0.42f * roof.Half, 0.6f);
            foreach (int side in to - from > 0.18f ? new[] { -1, 1 } : Array.Empty<int>())
            {
                Vector3 a = new(from, y + side * 0.47f * roof.Half - half, deck), b = new(to, y + side * 0.47f * roof.Half + half, deck + 0.045f);
                if (Clear(a, b))
                    on.Grille(a, b);
            }
        }
        bool rides = shown.Parts.Values.Any(p => p.Seats > 0);
        if (rides && behind - roof.Rear > 1.3f)
            foreach (int side in new[] { -1, 1 })
            {
                float from = roof.Rear + 0.25f, to = MathF.Min(behind - 0.2f, from + 1.5f);
                Vector3 a = new(from, y + side * 0.36f * roof.Half - 0.3f * roof.Half, deck), b = new(to, y + side * 0.36f * roof.Half + 0.3f * roof.Half, deck + 0.05f);
                if (Clear(a, b))
                    on.Cover(a, b, side > 0);
            }

        // Lights on the front and rear, and the pipes of an engine that burns something.
        float lights = nose + 0.14f * (deck - nose), back = At(hull, low + 0.5f * tall).Rear;
        foreach (int side in new[] { -1, 1 })
        {
            on.Headlight(new(At(hull, lights).Front, y + side * 0.78f * glacis.Half, lights + 0.03f), 0.085f);
            on.TailLight(new(back, y + side * 0.88f * glacis.Half, low + 0.72f * tall));
            if (shown.Parts.Values.Any(p => GroundDesignPreview.Smokes(p)))
                on.ExhaustPipe(new(back, y + side * 0.7f * glacis.Half, low + 0.45f * tall), Math.Clamp(0.55f * tall, 0.4f, 0.8f));
        }
        // The door that they get out of.
        if (rides)
        {
            float half = 0.5f * glacis.Half, from = low + 0.12f * tall, to = low + 0.88f * tall;
            on.Panel(new Vector3[] { new(back, y - half, from), new(back, y + half, from), new(back, y + half, to), new(back, y - half, to) }, -Vector3.UnitX, GroundPaint.Side)
                .Panel(new Vector3[] { new(back - 0.015f, y - 0.25f * half, to - 0.3f), new(back - 0.015f, y + 0.25f * half, to - 0.3f), new(back - 0.015f, y + 0.25f * half, to - 0.16f), new(back - 0.015f, y - 0.25f * half, to - 0.16f) }, -Vector3.UnitX, GroundPaint.Glass);
        }

        foreach (var gear in shown.Gear)
            if (shown.Parts.GetValueOrDefault(gear.SlotId["gear.".Length..]) is { Kind: GroundComponentKind.RunningGear, Legs: 0 } part && !(part.Wheels > 1 && GroundDesignPreview.IsUnder(shown.Blocks, gear.Max.Z)))
                OverTheGear(on, part, V(gear.Min), V(gear.Max), y, At(hull, Math.Clamp(F(gear.Max.Z), low, deck)).Half);
        return on;
    }

    static void OverTheGear(GroundModel3D on, GroundComponentBlueprint part, Vector3 low, Vector3 high, float y, float hull)
    {
        if (part.Wheels > 1)
        {
            int left = (low.Y + high.Y) / 2 < y ? -1 : 1;
            float inner = y + left * hull, outer = left > 0 ? high.Y + 0.02f : low.Y - 0.02f, z = high.Z + 0.035f;
            on.Fender(new(low.X + 0.05f, MathF.Min(inner, outer), z), new(high.X - 0.05f, MathF.Max(inner, outer), z), left);
            // Tools are stowed on it where nobody climbs on.
            float half = 0.36f * MathF.Abs(outer - inner), middle = (inner + outer) / 2, from = low.X + 0.22f * (high.X - low.X);
            on.ToolBox(new(from, middle - half, z + 0.025f), new(from + MathF.Min(0.9f, 0.24f * (high.X - low.X)), middle + half, z + 0.2f));
        }
        else if (part.Wheels == 1)
        {
            // An axle has one at each end.
            bool axle = part.SizeM[1] > part.SizeM[0];
            float wheel = F(part.WheelM) / 2, wide = part.WheelWideM > 0 && axle ? F(part.WheelWideM) : high.Y - low.Y;
            var hub = new Vector3((low.X + high.X) / 2, 0, low.Z + wheel);
            foreach (int left in axle ? new[] { -1, 1 } : new[] { (low.Y + high.Y) / 2 < y ? -1 : 1 })
            {
                float outer = left > 0 ? high.Y : low.Y, inner = outer - left * (wide + 0.1f);
                on.Mudguard(hub, 1.13f * wheel, MathF.Min(inner, outer + left * 0.03f), MathF.Max(inner, outer + left * 0.03f));
            }
        }
    }

    /// <summary>A windscreen in two halves and a window in each door.</summary>
    static void Windows(GroundModel3D on, GroundBlockBlueprint cab)
    {
        var (foot, top) = (cab.Levels[^2], cab.Levels[^1]);
        // A place on the front, or on a side, by how far up it is and how far along.
        float Between(double a, double b, float t) => F(a + t * (b - a));
        float Z(float up) => Between(foot.ZM, top.ZM, up);
        float Half(float up) => Between(foot.HalfWidthM, top.HalfWidthM, up);
        Vector3 Front(float up, float across) => new(Between(foot.FrontM, top.FrontM, up), F(cab.CentreYM) + across * Half(up), Z(up));
        Vector3 Side(float up, float along, int left) => new(Between(Between(foot.RearM, top.RearM, up), Between(foot.FrontM, top.FrontM, up), along), F(cab.CentreYM) + left * Half(up), Z(up));
        var ahead = Vector3.Normalize(new Vector3(F(top.ZM - foot.ZM), 0, F(foot.FrontM - top.FrontM)));
        foreach (int half in new[] { -1, 1 })
            on.Panel(new[] { Front(0.2f, half * 0.06f), Front(0.2f, half * 0.9f), Front(0.86f, half * 0.88f), Front(0.86f, half * 0.06f) }, ahead, GroundPaint.Glass);
        foreach (int left in new[] { -1, 1 })
        {
            var beside = Vector3.Normalize(new Vector3(0, left * F(top.ZM - foot.ZM), F(foot.HalfWidthM - top.HalfWidthM)));
            on.Panel(new[] { Side(0.25f, 0.6f, left), Side(0.25f, 0.92f, left), Side(0.86f, 0.9f, left), Side(0.86f, 0.6f, left) }, beside, GroundPaint.Glass);
        }
    }

    // ----- soldiers -----

    /// <summary>What there is to be seen of what a soldier wears and carries. Armour is seen where it guards the body in the model that is shot at.</summary>
    SoldierLook LookOf(GroundDesignPreview shown)
    {
        var worn = shown.Carried.Where(p => p.Kind is GroundComponentKind.WornArmour or GroundComponentKind.PoweredShell).SelectMany(p => p.Layers).ToList();
        // How high a place on the body is, by the height of a person: also a body plan without areas has it.
        List<GroundLayerBlueprint> Over(double share, HullZone zone) => worn.Where(l => GroundSceneBuilder.Covers(shown.Body!, l, share * shown.Body!.Stations[^1].XM, zone)).ToList();
        double Density(GroundLayerBlueprint l) => _game!.StartingGameData.ParticleMaterials.GetValueOrDefault(l.Material)?.Density ?? 0;
        // Cloth is no armour, and plates are heavier than fibre.
        SoldierGuard Guard(List<GroundLayerBlueprint> layers) => layers.Any(l => Density(l) > 2500) ? SoldierGuard.Plate : layers.Any(l => Density(l) > 1000) ? SoldierGuard.Soft : SoldierGuard.None;
        var chest = Over(0.7, HullZone.Dorsal);
        return new SoldierLook
        {
            Head = Guard(Over(0.955, HullZone.Bow)), Face = Guard(Over(0.895, HullZone.Bow)), Chest = Guard(chest), Back = Guard(Over(0.7, HullZone.Ventral)),
            Belly = Guard(Over(0.555, HullZone.Dorsal)), Arms = Guard(Over(0.7, HullZone.Broadside)), Legs = Guard(Over(0.25, HullZone.Dorsal)),
            Vest = chest.Any(l => Density(l) is > 1000 and <= 2500), PlateMm = F(chest.Where(l => Density(l) > 2500).Sum(l => l.ThicknessMm)),
            Sealed = shown.Carried.Any(p => p.Sealed), Glasses = shown.Carried.Any(p => p.SpotsShare > 1),
            Grenades = shown.Carried.Sum(p => p.SelfSmokeCharges), AmmunitionKg = F(shown.Carried.Where(p => p.Kind == GroundComponentKind.Ammunition).Sum(p => p.MassKg)),
            Packs = shown.Carried.Select(p => (Kind: p switch
            {
                { SupplyPoints: > 0 } or { RationsKg: > 0 } => SoldierPack.Supplies, { Observer: true } => SoldierPack.Radio, { Charge.Count: > 0 } => SoldierPack.Charges,
                { MedicalCare: > 0 } => SoldierPack.Medicine, { RepairSkill: > 0 } => SoldierPack.Tools, _ => (SoldierPack?)null,
            }, Kg: F(p.MassKg))).Where(p => p.Kind != null).Select(p => (p.Kind!.Value, p.Kg)).ToList(),
        };
    }

    static PoweredLook PoweredLookOf(GroundDesignPreview shown)
    {
        var pack = shown.Carried.FirstOrDefault(p => p.Kind == GroundComponentKind.PowerPack);
        return new PoweredLook
        {
            Closed = shown.Carried.Any(p => p.Closed), PackM = pack == null ? new Vector3(0.3f, 0.3f, 0.1f) : new Vector3(F(pack.SizeM[0]), F(pack.SizeM[1]), F(pack.SizeM[2])),
            ShellMm = F(shown.Carried.Where(p => p.Kind == GroundComponentKind.PoweredShell).SelectMany(p => p.Layers).Select(l => l.ThicknessMm).DefaultIfEmpty(0).Max()),
            CarriesKg = F(shown.Carried.Sum(p => p.Kind == GroundComponentKind.Actuators ? p.CarriesKg : 0)), Mount = shown.Carried.Any(p => p.Kind == GroundComponentKind.WeaponMount),
        };
    }

    // ----- paint -----

    /// <summary>How much smaller the patches on a uniform are than those on a vehicle.</summary>
    const float SoldierPatches = 9;

    /// <summary>Of the figures of parts in the hull, only what comes out of its plates: a round body is narrower than they are here and there.</summary>
    void LeaveOutWhatIsInside(GroundDesignPreview shown, ReplayModel3D model)
    {
        // All but the frames of tracks under the hull and the head of a harvester, which are open too.
        if (shown.Blocks.Any(b => b.Open && b.Name != "harvester head" && !b.Name.StartsWith("track frame ")))
            return;
        var body = shown.Blocks.Where(b => b.Name is "hull" or "turret" or "deckhouse" or "casemate" or "hood" or "storey" or "refinery").ToList();
        bool Inside(Vector3 at) => body.Any(b =>
        {
            const float slack = 0.03f;
            for (int k = 1; k < b.Levels.Count; k++)
                if (b.Levels[k - 1] is var under && b.Levels[k] is var over && at.Z > under.ZM - slack && at.Z < over.ZM + slack)
                {
                    double t = Math.Clamp((at.Z - under.ZM) / (over.ZM - under.ZM), 0, 1);
                    if (at.X > under.RearM + t * (over.RearM - under.RearM) - slack && at.X < under.FrontM + t * (over.FrontM - under.FrontM) + slack && Math.Abs(at.Y - b.CentreYM) < under.HalfWidthM + t * (over.HalfWidthM - under.HalfWidthM) + slack)
                        return true;
                }
            return false;
        });
        foreach (var part in model.Modules)
            if (Inside(V((part.Min + part.Max) * 0.5)))
                _seen[part.SlotId] = _figures.TryGetValue(part.SlotId, out var figure) ? figure.Where(f => !(Inside(f.A) && Inside(f.B) && Inside(f.C))).ToList() : Array.Empty<XRayRenderer.ModuleTri>();
    }

    /// <summary>Above 0 in the patches of the second colour, which are a metre or two large and have no pattern that shows.</summary>
    static float Patches(Vector3 p) => MathF.Sin(1.7f * p.X + 1.4f * MathF.Sin(1.1f * p.Y + 0.4f) + 0.8f * p.Z) + MathF.Sin(2.1f * p.Y - 0.9f * p.X + 1.6f * p.Z + 1.7f) + 0.5f * MathF.Sin(3.3f * p.X + 2.6f * p.Z - 1.2f * p.Y) - 0.55f;

    /// <summary>Paints a face in two colours, with a smooth edge between them wherever that goes through it.</summary>
    static void Camouflage(XRayRenderer.ModuleTri face, bool flies, List<XRayRenderer.ModuleTri> into, float finer = 1)
    {
        if (flies && face.Normal.Z < -0.4f)
        {
            into.Add(face with { Colour = _airBelly });
            return;
        }
        // Small enough that the edge is a straight line in each. The two faces at a side divide it alike.
        float largest = 0.24f / finer;
        float ab = Vector3.DistanceSquared(face.A, face.B), bc = Vector3.DistanceSquared(face.B, face.C), ca = Vector3.DistanceSquared(face.C, face.A), most = MathF.Max(ab, MathF.Max(bc, ca));
        if (most > largest * largest)
        {
            var (p, q, r) = most == ab ? (face.A, face.B, face.C) : most == bc ? (face.B, face.C, face.A) : (face.C, face.A, face.B);
            var middle = (p + q) / 2;
            Camouflage(face with { A = p, B = middle, C = r }, flies, into, finer);
            Camouflage(face with { A = middle, B = q, C = r }, flies, into, finer);
            return;
        }
        var second = flies ? _airPatches : _patches;
        // There are thousands of these: nothing here goes on the heap. A corner of a triangle taken off leaves four at most.
        Span<Vector3> corners = stackalloc Vector3[] { face.A, face.B, face.C }, part = stackalloc Vector3[4];
        Span<float> height = stackalloc float[] { Patches(finer * face.A), Patches(finer * face.B), Patches(finer * face.C) };
        for (int side = 0; side < 2; side++)
        {
            bool patch = side == 1;
            int count = 0;
            for (int i = 0; i < 3; i++)
            {
                int next = (i + 1) % 3;
                if (height[i] > 0 == patch)
                    part[count++] = corners[i];
                if (height[i] > 0 != height[next] > 0)
                    part[count++] = Vector3.Lerp(corners[i], corners[next], height[i] / (height[i] - height[next]));
            }
            for (int i = 2; i < count; i++)
                into.Add(face with { A = part[0], B = part[i - 1], C = part[i], Colour = patch ? second : face.Colour });
        }
    }
}
