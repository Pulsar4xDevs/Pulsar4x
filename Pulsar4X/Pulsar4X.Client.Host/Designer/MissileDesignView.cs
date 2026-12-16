using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;
using OVector3 = Pulsar4X.Orbital.Vector3;

namespace Pulsar4X.Client
{
    /// <summary>The sections of the axial missile stack, in nose-to-tail order.</summary>
    public enum MissileSectionKind
    {
        /// <summary>The electronics suite and seeker: at the nose, ahead of the warhead.</summary>
        Guidance,
        /// <summary>A warhead that goes off: explosive, shaped charge, laser.</summary>
        Warhead,
        /// <summary>A payload bay that carries other ordnance (submunitions, later MIRV). May hold child stacks.</summary>
        PayloadBay,
        Other,
        Fuel,
        Engine,
    }

    /// <summary>
    /// One section of the missile stack. <see cref="Children"/> is the nested-payload slot: the stacks of the ordnance a
    /// payload bay carries (one entry per child design, <see cref="ChildCount"/> copies of each). Empty for every other kind.
    /// <see cref="Length_m"/> is its real axial length (<see cref="MissileBody"/>), <see cref="Diameter_m"/> the diameter it
    /// was designed to (the body diameter for a part that fills it), and <see cref="Shape"/> its component's resolved
    /// Shape zones, drawn inside the section (null for the fuel tank or a part without one).
    /// </summary>
    public sealed record MissileStackSection(
        MissileSectionKind Kind,
        string Label,
        double Mass_kg,
        int Count,
        string? ComponentDesignId,
        IReadOnlyList<MissileStack> Children,
        int ChildCount = 0,
        double Length_m = 0,
        double Diameter_m = 0,
        ComponentShapeSpec? Shape = null);

    /// <summary>A missile as the stack view sees it: its sections nose to tail, and its body diameter.</summary>
    public sealed record MissileStack(string Name, IReadOnlyList<MissileStackSection> Sections, double Diameter_m = 0)
    {
        public double Mass_kg => Sections.Sum(s => s.Mass_kg);

        /// <summary>The body length: the section lengths end to end.</summary>
        public double Length_m => Sections.Sum(s => s.Length_m);
    }

    /// <summary>A section placed along the body: x from the tail (0) to the nose tip (body length).</summary>
    public sealed record PlacedSection(MissileStackSection Section, double TailX_m, double NoseX_m)
    {
        public double Length_m => NoseX_m - TailX_m;
    }

    /// <summary>
    /// The axial side view of a missile: +X nose, Y radial. A finless space missile: a cylinder with a rounded ogive nose
    /// (<see cref="MissileNoseProfile"/>);
    /// the engine section draws its own nozzle. Pure numbers, no ImGui.
    /// </summary>
    public sealed record MissileStackGeometry(
        double Length_m,
        double Diameter_m,
        double NoseLength_m,
        IReadOnlyList<PlacedSection> Sections)
    {
        public double Radius_m => Diameter_m / 2;

        /// <summary>
        /// Half-width of the casing at <paramref name="x"/>: the body radius, then curving in over the rounded nose
        /// (<see cref="MissileNoseProfile"/>) to zero at the tip.
        /// </summary>
        public double RadiusAt(double x)
        {
            if (x <= 0 || x >= Length_m)
                return x == 0 ? Radius_m : 0;
            double noseStart = Length_m - NoseLength_m;
            if (x <= noseStart || NoseLength_m <= 0)
                return Radius_m;
            return Radius_m * MissileNoseProfile.HalfWidthFraction((Length_m - x) / NoseLength_m);
        }

        /// <summary>Everything drawn: the body. Nothing sticks out of it.</summary>
        public RectM Bounds => RectM.FromMinMax(0, -Radius_m, Length_m, Radius_m);

        /// <summary>
        /// The convex outline of the casing between <paramref name="tailX"/> and <paramref name="noseX"/>, clockwise from the
        /// upper tail corner. A slice of the cylinder is a rectangle; a slice that reaches into the nose follows its curve
        /// through the <see cref="MissileNoseProfile"/> stations inside the slice.
        /// </summary>
        public List<Vec2> SliceOutline(double tailX, double noseX)
        {
            tailX = Math.Clamp(tailX, 0, Length_m);
            noseX = Math.Clamp(noseX, tailX, Length_m);
            var top = new List<Vec2> { new(tailX, RadiusAt(tailX)) };
            if (NoseLength_m > 0)
            {
                for (int i = 0; i < MissileNoseProfile.Stations - 1; i++)
                {
                    double s = MissileNoseProfile.StationFromTip(i);
                    double x = Length_m - s * NoseLength_m;
                    if (x > tailX + 1e-12 && x < noseX - 1e-12)
                        top.Add(new Vec2(x, Radius_m * MissileNoseProfile.HalfWidthFraction(s)));
                }
            }
            double noseR = noseX >= Length_m ? 0 : RadiusAt(noseX);
            top.Add(new Vec2(noseX, noseR));

            var outline = new List<Vec2>(top);
            for (int i = top.Count - 1; i >= 0; i--)
            {
                if (top[i].Y == 0)
                    continue; // the tip is one point, not two
                outline.Add(new Vec2(top[i].X, -top[i].Y));
            }
            return outline;
        }

        /// <summary>
        /// The part of <paramref name="rect"/> inside the casing, as a convex outline (empty when they do not meet): the
        /// casing slice over the rectangle's length, cut by its top and bottom edges. A zone drawn in the nose curves in with it.
        /// </summary>
        public List<Vec2> ClipToCasing(RectM rect)
        {
            if (rect.MaxX <= 0 || rect.MinX >= Length_m || rect.MaxX <= rect.MinX)
                return new List<Vec2>();
            var outline = SliceOutline(rect.MinX, rect.MaxX);
            outline = ClipBelow(outline, rect.MaxY, 1);
            return ClipBelow(outline, rect.MinY, -1);
        }

        /// <summary>Keeps the part of a convex polygon where sign x y is at most sign x <paramref name="limit"/> (Sutherland-Hodgman, one edge).</summary>
        static List<Vec2> ClipBelow(List<Vec2> polygon, double limit, double sign)
        {
            var result = new List<Vec2>();
            for (int i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                bool aIn = sign * a.Y <= sign * limit;
                bool bIn = sign * b.Y <= sign * limit;
                if (aIn)
                    result.Add(a);
                if (aIn != bIn)
                {
                    double t = (limit - a.Y) / (b.Y - a.Y);
                    result.Add(new Vec2(a.X + t * (b.X - a.X), limit));
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Builds the missile stack from component rows, lays it out along the body, and classifies parts. Body size and every
    /// section length follow <see cref="MissileBody"/>, so the view shows the body the engine flies and hits. No ImGui.
    /// </summary>
    public static class MissileStackView
    {
        /// <summary>Nested payloads deeper than this are not expanded (also stops a design that carries itself).</summary>
        public const int MaxNestingDepth = 3;

        /// <summary>Nose length over body diameter, capped by <see cref="MaxNoseFraction"/> of the body (<see cref="MissileNoseProfile"/>).</summary>
        public const double NoseLengthToDiameter = MissileNoseProfile.LengthToDiameter;
        public const double MaxNoseFraction = MissileNoseProfile.MaxFraction;

        public static bool IsMissilePart(ComponentDesign design)
            => (design.ComponentMountType & ComponentMountType.Missile) == ComponentMountType.Missile;

        public static OrdnancePayloadAtb? PayloadOf(ComponentDesign design)
            => design.AttributesByType.Values.OfType<OrdnancePayloadAtb>().FirstOrDefault();

        public static MissileSectionKind KindOf(ComponentDesign design)
        {
            var payload = PayloadOf(design);
            if (payload is OrdnanceSubmunitionsPayload)
                return MissileSectionKind.PayloadBay;
            if (payload != null)
                return MissileSectionKind.Warhead;
            if (design.HasAttribute<NewtonionThrustAtb>())
                return MissileSectionKind.Engine;
            if (design.HasAttribute<ElectronicsSuite>() || design.HasAttribute<SensorReceiverAtb>())
                return MissileSectionKind.Guidance;
            return MissileSectionKind.Other;
        }

        /// <summary>
        /// How an engine part burns, for the Missile Designer: a solid booster burns to empty once lit, a liquid engine
        /// throttles and relights. Empty for a part that is not an engine.
        /// </summary>
        public static string ThrottleNote(ComponentDesign design)
        {
            if (!design.TryGetAttribute<NewtonionThrustAtb>(out var thrust))
                return "";
            return thrust.CanThrottle
                ? "Liquid engine: throttles, shuts down to coast and relights for midcourse and terminal guidance."
                : "Solid booster: once lit it cannot shut off or throttle; it burns at full thrust until the fuel is gone, steering by pointing its nozzle.";
        }

        /// <summary>Colours reuse the ship layout canvas groups, so the two designers read the same.</summary>
        public static LayoutColourGroup ColourGroupOf(MissileSectionKind kind) => kind switch
        {
            MissileSectionKind.Warhead => LayoutColourGroup.Weapon,
            MissileSectionKind.PayloadBay => LayoutColourGroup.Cargo,
            MissileSectionKind.Guidance => LayoutColourGroup.Sensor,
            MissileSectionKind.Fuel => LayoutColourGroup.FuelTank,
            MissileSectionKind.Engine => LayoutColourGroup.Engine,
            _ => LayoutColourGroup.Other,
        };

        public static string LabelOf(MissileSectionKind kind) => kind switch
        {
            MissileSectionKind.Warhead => "Warhead",
            MissileSectionKind.PayloadBay => "Payload bay",
            MissileSectionKind.Guidance => "Guidance / sensor",
            MissileSectionKind.Fuel => "Fuel tank",
            MissileSectionKind.Engine => "Engine",
            _ => "Other",
        };

        /// <summary>
        /// The stack of a missile made of <paramref name="components"/> and <paramref name="fuel_kg"/> of fuel at
        /// <paramref name="fuelDensity_kgm3"/>: one section per missile-mountable row (others are left out, as
        /// <see cref="OrdnanceDesign"/> leaves them out), plus a fuel tank, each as long as <see cref="MissileBody.Compute"/>
        /// makes it, sorted nose to tail by kind (rows of one kind keep their order). A payload bay's children are looked up
        /// through <paramref name="findOrdnance"/> by the submunition design id; <paramref name="shapeOf"/> gives a part's
        /// resolved Shape.
        /// </summary>
        public static MissileStack Build(string name, IEnumerable<(ComponentDesign design, int count)> components, double fuel_kg,
            Func<string, OrdnanceDesign?>? findOrdnance = null, int depth = 0,
            double fuelDensity_kgm3 = MissileBody.FallbackFuelDensity_kgm3, Func<ComponentDesign, ComponentShapeSpec?>? shapeOf = null)
        {
            var body = MissileBody.Compute(components, fuel_kg, fuelDensity_kgm3);
            var sections = new List<MissileStackSection>();
            foreach (var part in body.Sections)
            {
                if (part.Design == null)
                {
                    sections.Add(new MissileStackSection(MissileSectionKind.Fuel, "Fuel", Math.Max(0, fuel_kg), 1, null, Array.Empty<MissileStack>(),
                        Length_m: part.Length_m, Diameter_m: part.Diameter_m));
                    continue;
                }
                var design = part.Design;
                var children = new List<MissileStack>();
                int childCount = 0;
                if (PayloadOf(design) is OrdnanceSubmunitionsPayload sub)
                {
                    childCount = sub.Count;
                    var child = findOrdnance != null && !string.IsNullOrEmpty(sub.DesignId) ? findOrdnance(sub.DesignId) : null;
                    if (child != null && depth + 1 < MaxNestingDepth)
                    {
                        double childDensity = child.FuelDensity_kgm3 > 0 ? child.FuelDensity_kgm3 : MissileBody.FallbackFuelDensity_kgm3;
                        children.Add(Build(child.Name, child.Components, child.WetMass - child.DryMass, findOrdnance, depth + 1, childDensity, shapeOf));
                    }
                }
                sections.Add(new MissileStackSection(KindOf(design), design.Name, design.MassPerUnit * (double)part.Count, part.Count, design.UniqueID,
                    children, childCount, part.Length_m, part.Diameter_m, shapeOf?.Invoke(design)));
            }

            var ordered = sections.Select((s, i) => (s, i)).OrderBy(p => (int)p.s.Kind).ThenBy(p => p.i).Select(p => p.s).ToList();
            return new MissileStack(name, ordered, body.Diameter_m);
        }

        /// <summary>
        /// Places the sections along the body, the first section at the nose, each at its own length, all scaled by
        /// <paramref name="scale"/> (1 is true size). The body length is the sum of the section lengths.
        /// </summary>
        public static MissileStackGeometry Layout(MissileStack stack, double scale = 1)
        {
            scale = double.IsFinite(scale) && scale > 0 ? scale : 0;
            double length = stack.Length_m * scale;
            double diameter = stack.Diameter_m * scale;
            length = double.IsFinite(length) && length > 0 ? length : 0;
            diameter = double.IsFinite(diameter) && diameter > 0 ? diameter : 0;
            double nose = MissileNoseProfile.Length_m(length, diameter);

            var placed = new List<PlacedSection>();
            if (length > 0)
            {
                double x = length;
                for (int i = 0; i < stack.Sections.Count; i++)
                {
                    double len = Math.Max(0, stack.Sections[i].Length_m * scale);
                    double tail = i == stack.Sections.Count - 1 ? 0 : Math.Max(0, x - len);
                    placed.Add(new PlacedSection(stack.Sections[i], tail, x));
                    x = tail;
                }
            }
            return new MissileStackGeometry(length, diameter, nose, placed);
        }

        /// <summary>The section whose x range holds <paramref name="x"/> (nose-most wins on a shared edge).</summary>
        public static PlacedSection? SectionAt(MissileStackGeometry geometry, Vec2 point)
        {
            if (Math.Abs(point.Y) > geometry.RadiusAt(Math.Clamp(point.X, 0, geometry.Length_m)) || point.X < 0 || point.X > geometry.Length_m)
                return null;
            return geometry.Sections.FirstOrDefault(s => point.X >= s.TailX_m && point.X <= s.NoseX_m);
        }
    }

    /// <summary>Mass and motor numbers of a missile, as <see cref="OrdnanceDesign"/> and its launch would have them.</summary>
    public sealed record MissilePerformance(
        double DryMass_kg,
        double Fuel_kg,
        double ExhaustVelocity_ms,
        double BurnRate_kgs,
        int EngineCount)
    {
        public double WetMass_kg => DryMass_kg + Fuel_kg;
        public double Thrust_N => BurnRate_kgs * ExhaustVelocity_ms;
        public double DeltaV_ms => DryMass_kg > 0 && ExhaustVelocity_ms > 0 ? ExhaustVelocity_ms * Math.Log(WetMass_kg / DryMass_kg) : 0;
        public double AccelerationWet_ms2 => WetMass_kg > 0 ? Thrust_N / WetMass_kg : 0;
        public double AccelerationDry_ms2 => DryMass_kg > 0 ? Thrust_N / DryMass_kg : 0;
        /// <summary>Seconds of full burn; infinity with fuel and no engine, zero with no fuel.</summary>
        public double BurnTime_s => Fuel_kg <= 0 ? 0 : BurnRate_kgs > 0 ? Fuel_kg / BurnRate_kgs : double.PositiveInfinity;
        /// <summary>Kinetic energy of the dry body at the end of a full burn from rest, J: the contact-hit yardstick.</summary>
        public double BodyKineticEnergy_J => 0.5 * DryMass_kg * DeltaV_ms * DeltaV_ms;

        /// <summary>
        /// Dry mass = missile-mountable parts only. Exhaust velocity is the last engine row's (the engine assumes one engine
        /// type); burn rate counts every engine copy, as the launched missile installs each copy.
        /// </summary>
        /// <param name="armor_kg">The armour skin's mass (<see cref="MissileArmor.Mass_kg"/>), part of the dry mass as in <see cref="OrdnanceDesign"/>.</param>
        public static MissilePerformance From(IEnumerable<(ComponentDesign design, int count)> components, double fuel_kg, double armor_kg = 0)
        {
            double dry = 0, ve = 0, burn = 0;
            int engines = 0;
            foreach (var (design, count) in components)
            {
                if (!MissileStackView.IsMissilePart(design) || count <= 0)
                    continue;
                dry += design.MassPerUnit * (double)count;
                if (design.TryGetAttribute<NewtonionThrustAtb>(out var thrust))
                {
                    ve = thrust.ExhaustVelocity;
                    burn += thrust.FuelBurnRate * count;
                    engines += count;
                }
            }
            return new MissilePerformance(dry + Math.Max(0, armor_kg), Math.Max(0, fuel_kg), ve, burn, engines);
        }
    }

    public enum MissileFuzeMode
    {
        Contact,
        Proximity,
        Timer,
    }

    /// <summary>What the player asked of the fuze. Standoff is used by Proximity only, delay by Timer only.</summary>
    public sealed record MissileFuzeSettings(MissileFuzeMode Mode, double StandoffRange_m, double Delay_s)
    {
        public static MissileFuzeSettings Default => new(MissileFuzeMode.Contact, MissileGuidanceDB.DefaultProximityRadius_m, 10);
    }

    public enum FuzeMessageLevel
    {
        Info,
        Warning,
        Error,
    }

    public sealed record FuzeMessage(FuzeMessageLevel Level, string Text);

    /// <summary>The fuze settings after clamping, and every message about them. <see cref="HasError"/>: the input was unusable and was replaced.</summary>
    public sealed record FuzeValidation(MissileFuzeSettings Settings, IReadOnlyList<FuzeMessage> Messages)
    {
        public bool HasError => Messages.Any(m => m.Level == FuzeMessageLevel.Error);
        public bool HasWarning => Messages.Any(m => m.Level == FuzeMessageLevel.Warning);
    }

    /// <summary>
    /// Checks fuze input. The engine fuzes a missile by its electronics suite's Trigger Type (a design from before the
    /// fuze moved there: by each payload's own trigger), see <see cref="MissileWarheadSpec.FromComponents"/>: proximity
    /// at the suite's Proximity Standoff (<see cref="StandoffOf"/>), timer at the predicted intercept time. The delay
    /// asked for here is not stored on the design yet, so it is reported against what will fly.
    /// </summary>
    public static class MissileFuzeCheck
    {
        public const double MinStandoff_m = 1;
        public const double MaxStandoff_m = 100_000;
        public const double MinDelay_s = 0.1;
        public const double MaxDelay_s = 86_400;

        public static TriggerTypes ToTrigger(MissileFuzeMode mode) => mode switch
        {
            MissileFuzeMode.Proximity => TriggerTypes.Prox,
            MissileFuzeMode.Timer => TriggerTypes.Timer,
            _ => TriggerTypes.Contact,
        };

        /// <summary>
        /// The proximity range a payload's warhead flies with under the electronics fuze <paramref name="fuze"/>, m: the
        /// suite's Proximity Standoff for HE and shaped charges (with no suite fuze, the payload's own), else
        /// <see cref="MissileGuidanceDB.DefaultProximityRadius_m"/>; a bomb-pumped laser's detonation standoff; a
        /// submunition bay's release range.
        /// </summary>
        public static double StandoffOf(OrdnancePayloadAtb payload, ElectronicsSuite? fuze = null)
        {
            var spec = MissileWarheadSpec.FromPayload(payload, fuze);
            return spec.Standoff_m > 0 ? spec.Standoff_m : MissileGuidanceDB.DefaultProximityRadius_m;
        }

        /// <summary>
        /// How the warheads go with the electronics fuze <paramref name="fuze"/>: a warning for a warhead that ignores it
        /// (APHE and HESH need contact), a note for one that keeps its own range (bomb-pumped laser, submunition bay),
        /// and a note when the suite sets no fuze at all.
        /// </summary>
        public static List<FuzeMessage> Conflicts(IEnumerable<OrdnancePayloadAtb> payloads, ElectronicsSuite? fuze)
        {
            var messages = new List<FuzeMessage>();
            var list = payloads.ToList();
            if (list.Count == 0)
                return messages;
            if (fuze?.Trigger is not { } trigger)
            {
                messages.Add(new(FuzeMessageLevel.Info, "The electronics suite sets no fuze: each warhead flies with its own trigger (Contact for a new HE or shaped charge warhead)."));
                return messages;
            }

            bool contact = trigger is TriggerTypes.Contact or TriggerTypes.Depth;
            foreach (var payload in list)
            {
                switch (payload)
                {
                    case OrdnanceApHePayload aphe when !contact:
                        messages.Add(new(FuzeMessageLevel.Warning, $"The APHE warhead ignores the electronics suite's {trigger} fuze: it needs contact, then bursts {aphe.FuzeDelay_ms:0.##} ms after striking the hull. Use a Contact fuze."));
                        break;
                    case OrdnanceHeshPayload when !contact:
                        messages.Add(new(FuzeMessageLevel.Warning, $"The HESH warhead ignores the electronics suite's {trigger} fuze: a squash head only works on contact. Use a Contact fuze."));
                        break;
                    case OrdnanceBombPumpedLaserPayload laser when trigger != TriggerTypes.Timer:
                        messages.Add(new(FuzeMessageLevel.Info, $"The bomb-pumped laser fires at its own {laser.DetonationStandoff_m:0} m Detonation Standoff, not the suite's {trigger} fuze."));
                        break;
                    case OrdnanceSubmunitionsPayload bay when trigger != TriggerTypes.Timer:
                        messages.Add(new(FuzeMessageLevel.Info, $"The submunition bay releases at its own {bay.ReleaseRange_m:0} m Release Range whatever the fuze."));
                        break;
                }
            }
            return messages;
        }

        /// <summary>The fuze mode a payload trigger flies as; null for a trigger with no flight behaviour (Depth).</summary>
        public static MissileFuzeMode? FromTrigger(TriggerTypes trigger) => trigger switch
        {
            TriggerTypes.Contact => MissileFuzeMode.Contact,
            TriggerTypes.Prox => MissileFuzeMode.Proximity,
            TriggerTypes.Timer => MissileFuzeMode.Timer,
            _ => null,
        };

        /// <param name="payloadTriggers">The triggers of the payloads on the missile (empty: no warhead).</param>
        public static FuzeValidation Validate(MissileFuzeSettings input, IReadOnlyList<TriggerTypes> payloadTriggers)
        {
            var messages = new List<FuzeMessage>();
            double standoff = input.StandoffRange_m;
            double delay = input.Delay_s;
            var mode = Enum.IsDefined(input.Mode) ? input.Mode : MissileFuzeMode.Contact;
            if (mode != input.Mode)
                messages.Add(new(FuzeMessageLevel.Error, "Unknown fuze mode; set to Contact."));

            if (!double.IsFinite(standoff))
            {
                standoff = MissileGuidanceDB.DefaultProximityRadius_m;
                if (mode == MissileFuzeMode.Proximity)
                    messages.Add(new(FuzeMessageLevel.Error, $"Standoff range is not a number; reset to {standoff:0.#} m."));
            }
            else if (standoff < MinStandoff_m || standoff > MaxStandoff_m)
            {
                double clamped = Math.Clamp(standoff, MinStandoff_m, MaxStandoff_m);
                if (mode == MissileFuzeMode.Proximity)
                    messages.Add(new(FuzeMessageLevel.Warning, $"Standoff range {standoff:0.##} m is outside {MinStandoff_m:0}-{MaxStandoff_m:0} m; clamped to {clamped:0.##} m."));
                standoff = clamped;
            }

            if (!double.IsFinite(delay))
            {
                delay = MissileFuzeSettings.Default.Delay_s;
                if (mode == MissileFuzeMode.Timer)
                    messages.Add(new(FuzeMessageLevel.Error, $"Timer delay is not a number; reset to {delay:0.#} s."));
            }
            else if (delay < MinDelay_s || delay > MaxDelay_s)
            {
                double clamped = Math.Clamp(delay, MinDelay_s, MaxDelay_s);
                if (mode == MissileFuzeMode.Timer)
                    messages.Add(new(FuzeMessageLevel.Warning, $"Timer delay {delay:0.##} s is outside {MinDelay_s:0.#}-{MaxDelay_s:0} s; clamped to {clamped:0.##} s."));
                delay = clamped;
            }

            if (payloadTriggers.Count == 0)
            {
                messages.Add(new(FuzeMessageLevel.Warning, "No warhead: the fuze has nothing to set off (a contact hit still strikes with the body)."));
            }
            else
            {
                var wanted = ToTrigger(mode);
                foreach (var trigger in payloadTriggers.Distinct())
                {
                    if (FromTrigger(trigger) == null)
                        messages.Add(new(FuzeMessageLevel.Warning, $"A payload uses the {trigger} trigger, which does nothing in flight; it only goes off on contact (an APHE penetrator then bursts after its fuze delay)."));
                    else if (trigger != wanted)
                        messages.Add(new(FuzeMessageLevel.Warning, $"A warhead flies with the {trigger} trigger (the electronics suite's Trigger Type, or the warhead's own on an older design), not this setting. Pick an electronics suite built for {mode}."));
                }
            }

            if (mode == MissileFuzeMode.Timer)
                messages.Add(new(FuzeMessageLevel.Info, "In flight the timer is set to the predicted intercept at launch for now; this delay is not stored on the design yet."));

            return new FuzeValidation(new MissileFuzeSettings(mode, standoff, delay), messages);
        }
    }

    /// <summary>
    /// A launcher design's launch velocity and size limits, from its <see cref="MissileLauncherAtb"/>. NaN for a value the
    /// design does not record (a launcher from before the drive rework).
    /// </summary>
    public sealed record MissileLauncherSpec(string Id, string Name, double LaunchVelocity_ms, double MaxCalibre_mm, double MaxLength_m, bool IsObsolete)
    {
        public static MissileLauncherSpec? FromDesign(ComponentDesign design)
        {
            if (!design.TryGetAttribute<MissileLauncherAtb>(out var launcher))
                return null;
            static double OrNaN(double value) => value > 0 ? value : double.NaN;
            return new MissileLauncherSpec(design.UniqueID, design.Name, OrNaN(launcher.LaunchVelocity),
                OrNaN(launcher.MaxCalibre), OrNaN(launcher.MaxLength), design.IsObsolete);
        }
    }

    public sealed record LauncherFitResult(MissileLauncherSpec Launcher, bool Fits, IReadOnlyList<string> Problems);

    /// <summary>
    /// Which launcher designs can take a missile: its body diameter against Max Calibre and its length against Max Length,
    /// as <see cref="MissileLauncherAtb.CanLoadOrdnance"/> checks them. Mass is not a limit.
    /// </summary>
    public static class MissileLauncherFit
    {
        public static LauncherFitResult Check(MissileLauncherSpec launcher, double diameter_m, double length_m)
        {
            var problems = new List<string>();
            double calibre_mm = diameter_m * 1000;
            if (double.IsFinite(launcher.MaxCalibre_mm) && calibre_mm > launcher.MaxCalibre_mm)
                problems.Add($"Too wide: {calibre_mm:0} mm > {launcher.MaxCalibre_mm:0} mm calibre");
            if (double.IsFinite(launcher.MaxLength_m) && length_m > launcher.MaxLength_m)
                problems.Add($"Too long: {length_m:0.##} m > {launcher.MaxLength_m:0.##} m");
            return new LauncherFitResult(launcher, problems.Count == 0, problems);
        }

        /// <summary>Every launcher checked; fitting ones first, then current before obsolete, then by name.</summary>
        public static List<LauncherFitResult> CheckAll(IEnumerable<MissileLauncherSpec> launchers, double diameter_m, double length_m)
            => launchers.Select(l => Check(l, diameter_m, length_m))
                .OrderByDescending(r => r.Fits)
                .ThenBy(r => r.Launcher.IsObsolete)
                .ThenBy(r => r.Launcher.Name, StringComparer.Ordinal)
                .ThenBy(r => r.Launcher.Id, StringComparer.Ordinal)
                .ToList();
    }

    /// <summary>A warhead as readable lines, using the same formulas <see cref="MissileImpactBuilder"/> applies at detonation.</summary>
    public static class MissileWarheadSummary
    {
        /// <summary>Density of the armour the shaped-charge penetration estimate is against, kg/m^3 (steel).</summary>
        public const double ReferenceArmourDensity_kgm3 = 7850;

        public static string KindOf(OrdnancePayloadAtb payload) => payload switch
        {
            OrdnanceExplosivePayload => "High explosive / fragmentation",
            OrdnanceShapedPayload => "Shaped charge",
            OrdnanceApHePayload => "Armour-piercing high explosive (APHE)",
            OrdnanceHeshPayload => "High explosive squash head (HESH)",
            OrdnanceBombPumpedLaserPayload => "Bomb-pumped laser",
            OrdnanceLaserPayload => "Laser (ship laser design)",
            OrdnanceSubmunitionsPayload => "Submunitions",
            _ => "Unknown",
        };

        /// <summary>Hydrodynamic penetration estimate of a jet, m: jet length x sqrt(liner density / armour density).</summary>
        public static double JetPenetration_m(double jetLength_m)
            => jetLength_m * Math.Sqrt(MissileImpactBuilder.LinerDensity_kgm3 / ReferenceArmourDensity_kgm3);

        /// <param name="fuze">The missile's electronics suite fuze (<see cref="ElectronicsSuite.FuzeOf"/>); null: the payload's own trigger.</param>
        public static List<(string Label, string Value)> Lines(OrdnancePayloadAtb payload, Func<string, OrdnanceDesign?>? findOrdnance = null,
            ElectronicsSuite? fuze = null)
        {
            var flying = MissileWarheadSpec.FromPayload(payload, fuze);
            var lines = new List<(string, string)>
            {
                ("Type", KindOf(payload)),
                ("Trigger", fuze?.Trigger != null ? $"{flying.Trigger} (electronics suite)" : $"{flying.Trigger} (warhead's own)"),
                ("Payload mass", $"{payload.Mass:0.##} kg"),
            };
            switch (payload)
            {
                case OrdnanceExplosivePayload he:
                {
                    var blast = MissileImpactBuilder.BuildBlast(he.TntEquivalentMass, OVector3.Zero);
                    lines.Add(("TNT equivalent", $"{he.TntEquivalentMass:0.##} kg"));
                    lines.Add(("Blast", $"{blast.Energy_J / 1e6:0.#} MJ, radius {blast.Radius_m:0.#} m"));
                    double fragTotal = he.FragmentMass * he.FragmentCount;
                    double ballDiameter_mm = 2000 * MissileImpactBuilder.FragmentRadius_m(he.FragmentMass);
                    lines.Add(("Fragments", $"{he.FragmentCount:0} round steel balls (BBs) x {he.FragmentMass * 1000:0.#} g, {ballDiameter_mm:0.#} mm across"));
                    lines.Add(("Fragment speed", $"{MissileImpactBuilder.FragmentSpeed_ms(fragTotal, he.TntEquivalentMass):0} m/s (plus closing speed)"));
                    lines.Add(("Fragment cone", $"{he.FragmentConeAngle:0}°"));
                    if (flying.Trigger == TriggerTypes.Prox)
                        lines.Add(("Proximity standoff", $"{MissileFuzeCheck.StandoffOf(he, fuze):0.#} m"));
                    break;
                }
                case OrdnanceShapedPayload shaped:
                {
                    lines.Add(("TNT equivalent", $"{shaped.TntEquivalentMass:0.##} kg"));
                    lines.Add(("Liner", $"{shaped.LinerShape}: R {shaped.LinerRadius_mm:0.#} mm, H {shaped.LinerDepth_mm:0.#} mm, t {shaped.LinerThickness_mm:0.#} mm"));
                    if (flying.Trigger == TriggerTypes.Prox)
                        lines.Add(("Proximity standoff", $"{MissileFuzeCheck.StandoffOf(shaped, fuze):0.#} m"));
                    var spec = MissileWarheadSpec.FromPayload(shaped);
                    var jet = MissileImpactBuilder.BuildShapedJet(spec, OVector3.Zero, OVector3.UnitX, OVector3.Zero);
                    if (jet != null && jet.Source == MissileKineticSource.EfpSlug)
                    {
                        lines.Add(("Slug", $"{jet.Mass_kg * 1000:0.#} g at {jet.RelativeVelocity_ms.Length():0} m/s"));
                    }
                    else if (jet != null)
                    {
                        lines.Add(("Jet", $"{jet.Mass_kg * 1000:0.#} g at {jet.RelativeVelocity_ms.Length():0} m/s"));
                        lines.Add(("Penetration (est.)", $"{JetPenetration_m(jet.Length_m) * 1000:0} mm steel"));
                    }
                    else
                    {
                        lines.Add(("Jet", "none (liner or charge is zero)"));
                    }
                    break;
                }
                case OrdnanceApHePayload aphe:
                {
                    var burst = MissileImpactBuilder.BuildPenetrator(MissileWarheadSpec.FromPayload(aphe), OVector3.Zero, OVector3.UnitX, OVector3.Zero)?.InternalBurst;
                    lines.Add(("Penetrator", $"{aphe.PenetratorMass:0.##} kg, radius {aphe.PenetratorRadius_mm:0.#} mm"));
                    lines.Add(("Filler (TNT eq)", $"{aphe.TntEquivalentMass:0.##} kg, {aphe.TntEquivalentMass * MissileImpactBuilder.TntJoulesPerKg / 1e6:0.#} MJ"));
                    lines.Add(("Fuze delay", $"{aphe.FuzeDelay_ms:0.##} ms after contact"));
                    if (burst != null && burst.FragmentCount > 0)
                        lines.Add(("Internal fragments", $"{burst.FragmentCount} x {burst.FragmentMass_kg * 1000:0.#} g at {burst.FragmentSpeed_ms:0} m/s"));
                    break;
                }
                case OrdnanceHeshPayload hesh:
                    lines.Add(("Explosive (TNT eq)", $"{hesh.TntEquivalentMass:0.##} kg, {hesh.TntEquivalentMass * MissileImpactBuilder.TntJoulesPerKg / 1e6:0.#} MJ"));
                    lines.Add(("Pad radius", $"{hesh.PadRadius_mm:0} mm"));
                    break;
                case OrdnanceBombPumpedLaserPayload laser:
                    lines.Add(("Rods", $"{laser.RodCount} x {laser.EnergyPerRod_J / 1e6:0.#} MJ"));
                    lines.Add(("Detonation standoff", $"{laser.DetonationStandoff_m:0} m (the warhead's own)"));
                    break;
                case OrdnanceLaserPayload:
                    lines.Add(("Status", "Not delivered yet: flies as no warhead"));
                    break;
                case OrdnanceSubmunitionsPayload sub:
                {
                    var child = findOrdnance != null && !string.IsNullOrEmpty(sub.DesignId) ? findOrdnance(sub.DesignId) : null;
                    lines.Add(("Carries", child != null ? $"{sub.Count} x {child.Name} ({child.WetMass:0.#} kg each)" : $"{sub.Count} x (unknown design)"));
                    lines.Add(("Release range", $"{sub.ReleaseRange_m:0} m (the bay's own)"));
                    break;
                }
            }
            return lines;
        }
    }

    /// <summary>
    /// The missile being edited: one payload row, one guidance row, one engine row, fuel, and any other rows a loaded
    /// design brings. Plain data, no ImGui.
    /// </summary>
    public sealed class MissileDraft
    {
        public string Name = "New Missile";
        public ComponentDesign? Payload;
        public int PayloadCount = 1;
        public ComponentDesign? Guidance;
        public ComponentDesign? Engine;
        public int EngineCount = 1;
        public double Fuel_kg = 20;
        public List<(ComponentDesign design, int count)> Others = new();
        public MissileFuzeSettings Fuze = MissileFuzeSettings.Default;
        /// <summary>The armour skin's type (an armor.json armour the faction has), null for none, and its thickness in mm (<see cref="OrdnanceDesign.Armor"/>).</summary>
        public Pulsar4X.Blueprints.ArmorBlueprint? Armor;
        public float ArmorThickness_mm;

        public const double MaxFuel_kg = 1_000_000;
        public const float MaxArmor_mm = 50;
        public const int MaxCount = 1000;

        /// <summary>The rows <see cref="OrdnanceDesign"/> would be made from, nose parts first.</summary>
        public List<(ComponentDesign design, int count)> Components()
        {
            var rows = new List<(ComponentDesign, int)>();
            if (Payload != null && PayloadCount > 0)
                rows.Add((Payload, PayloadCount));
            if (Guidance != null)
                rows.Add((Guidance, 1));
            rows.AddRange(Others.Where(o => o.count > 0));
            if (Engine != null && EngineCount > 0)
                rows.Add((Engine, EngineCount));
            return rows;
        }

        /// <summary>Clamps counts and fuel to sane ranges; NaN fuel becomes zero.</summary>
        public void Clamp()
        {
            PayloadCount = Math.Clamp(PayloadCount, 1, MaxCount);
            EngineCount = Math.Clamp(EngineCount, 1, MaxCount);
            Fuel_kg = double.IsFinite(Fuel_kg) ? Math.Clamp(Fuel_kg, 0, MaxFuel_kg) : 0;
            ArmorThickness_mm = float.IsFinite(ArmorThickness_mm) ? Math.Clamp(ArmorThickness_mm, 0, MaxArmor_mm) : 0;
        }

        /// <summary>The armour skin's thickness in metres; 0 with no armour picked.</summary>
        public double ArmorThickness_m => Armor != null ? ArmorThickness_mm / 1000.0 : 0;

        /// <summary>A draft of an existing design: the first payload, guidance and engine rows fill the slots, the rest are kept as other rows.</summary>
        public static MissileDraft FromDesign(OrdnanceDesign design)
        {
            var draft = new MissileDraft { Name = design.Name, Fuel_kg = Math.Max(0, design.WetMass - design.DryMass), Payload = null, Guidance = null, Engine = null,
                Armor = design.Armor.type, ArmorThickness_mm = design.Armor.type != null ? design.Armor.thickness : 0 };
            foreach (var (part, count) in design.Components)
            {
                var kind = MissileStackView.KindOf(part);
                if ((kind == MissileSectionKind.Warhead || kind == MissileSectionKind.PayloadBay) && draft.Payload == null)
                {
                    draft.Payload = part;
                    draft.PayloadCount = count;
                }
                else if (kind == MissileSectionKind.Guidance && draft.Guidance == null && count == 1)
                {
                    draft.Guidance = part;
                }
                else if (kind == MissileSectionKind.Engine && draft.Engine == null)
                {
                    draft.Engine = part;
                    draft.EngineCount = count;
                }
                else
                {
                    draft.Others.Add((part, count));
                }
            }
            draft.SyncFuze();
            return draft;
        }

        /// <summary>
        /// Sets the fuze to what will fly: the payload's trigger and proximity standoff under the electronics suite's fuze
        /// (<see cref="ElectronicsSuite.FuzeOf"/>), or the payload's own with no suite fuze.
        /// </summary>
        public void SyncFuze()
        {
            if (Payload == null || MissileStackView.PayloadOf(Payload) is not { } payload)
                return;
            var fuze = ElectronicsSuite.FuzeOf(Components());
            if (MissileFuzeCheck.FromTrigger(MissileWarheadSpec.FromPayload(payload, fuze).Trigger) is { } mode)
                Fuze = Fuze with { Mode = mode, StandoffRange_m = MissileFuzeCheck.StandoffOf(payload, fuze) };
        }
    }
}
