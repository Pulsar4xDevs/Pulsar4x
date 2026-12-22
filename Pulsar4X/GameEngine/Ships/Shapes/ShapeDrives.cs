using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Resolves the <see cref="ShapeDrive"/>s of a component's Shape against one design's property values, giving the shape that
    /// design is drawn with: the barrel as wide as the calibre asks, the magazine as long as its rounds ask. Pure and
    /// deterministic. A spec without drives (or no property values) comes back as the same instance, unchanged.
    /// </summary>
    public static class ShapeDrives
    {
        /// <summary>Smallest zone length or width, fraction of the envelope, a drive may leave.</summary>
        public const double MinZone = 0.02;

        /// <summary>The share of the other zones' room a growing zone must leave them (they never squeeze below this share of their old room).</summary>
        const double MinRestShare = 0.3;

        /// <summary>A property's value by name, or null when the design has no such number.</summary>
        public static Func<string, double?> LookupOf(ComponentDesign design)
        {
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (name, type, value) in design.TemplatePropertyValues)
            {
                if (value == null || type == typeof(string) || value is string)
                    continue;
                try
                {
                    double d = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                    if (double.IsFinite(d))
                        values[name] = d;
                }
                catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException)
                {
                }
            }
            foreach (var (name, value) in design.DisplayProperties)
            {
                if (double.IsFinite(value) && !values.ContainsKey(name))
                    values[name] = value;
            }
            return name => values.TryGetValue(name, out var v) ? v : null;
        }

        /// <summary>The live values of a design in the Component Designer: a number-valued property by name, else null.</summary>
        public static Func<string, double?> LookupOf(ComponentDesigner designer)
        {
            return name =>
            {
                if (!designer.TryGetProperty(name, out var property))
                    return null;
                try
                {
                    double d = property.Value;
                    return double.IsFinite(d) ? d : null;
                }
                catch (Exception e) when (e is InvalidCastException or FormatException or InvalidOperationException or NullReferenceException)
                {
                    return null;
                }
            };
        }

        public static bool HasDrives(ComponentShapeSpec spec)
            => spec.Envelope.AspectProperty != null || spec.Zones.Any(z => z.DriveW != null || z.DriveH != null || z.DriveThickness != null);

        /// <summary>
        /// The envelope aspect <paramref name="spec"/> takes for the property values in <paramref name="lookup"/>: its
        /// <see cref="ShapeEnvelope.AspectProperty"/>'s value held to its bounds, or the written aspect when it has none or the value
        /// is missing or not a positive number.
        /// </summary>
        public static double AspectOf(ComponentShapeSpec spec, Func<string, double?>? lookup)
        {
            var envelope = spec.Envelope;
            if (envelope.AspectProperty == null || lookup?.Invoke(envelope.AspectProperty) is not double value || !(value > 0) || !double.IsFinite(value))
                return envelope.Aspect;
            return Math.Clamp(value, Math.Min(envelope.AspectMin, envelope.AspectMax), Math.Max(envelope.AspectMin, envelope.AspectMax));
        }

        /// <summary>The drive's multiplier for a property value; 1 when the value is not a finite number.</summary>
        public static double Multiplier(ShapeDrive drive, double value)
        {
            if (!double.IsFinite(value))
                return 1;
            double min = Math.Min(drive.Min, drive.Max), max = Math.Max(drive.Min, drive.Max);
            double m;
            if (value <= 0 || !(drive.Ref > 0))
                m = drive.Exponent >= 0 ? min : max; // none of the property: the smallest (largest for a trade-off) size
            else
                m = Math.Pow(value / drive.Ref, drive.Exponent);
            if (!double.IsFinite(m))
                m = drive.Exponent >= 0 ? max : min;
            return Math.Clamp(m, min, max);
        }

        static double Apply(ShapeDrive drive, double written, double value, double lowest, double highest)
        {
            double size = written * Multiplier(drive, value);
            if (drive.Floor is double floor)
                size = Math.Max(size, floor);
            if (drive.Ceiling is double ceiling)
                size = Math.Min(size, ceiling);
            return Math.Clamp(size, lowest, highest);
        }

        /// <summary>
        /// <paramref name="spec"/> with its drives applied for the property values in <paramref name="lookup"/>. The result has no
        /// drives left, so resolving it again changes nothing. Widths and rim thicknesses are set first, then each driven length:
        /// a zone given a new length stretches its own span and the rest of the envelope shrinks or grows evenly to make room, so
        /// zones keep their order and nested zones stay inside the one holding them. Last, each <see cref="ShapeZone.Round"/> zone is
        /// made square (as long as its shorter side, in the envelope's aspect) about its armour line, or its centre without one.
        /// A spec with neither comes back as is.
        /// </summary>
        public static ComponentShapeSpec Resolve(ComponentShapeSpec spec, Func<string, double?>? lookup)
        {
            bool round = spec.Zones.Any(z => z.Round);
            if ((lookup == null || !HasDrives(spec)) && !round)
                return spec;
            var copy = ComponentShapeEditorLogic.DeepCopy(spec);
            if (lookup != null)
                ApplyDrives(copy, lookup);
            copy.Envelope.Aspect = AspectOf(spec, lookup);
            copy.Envelope.AspectProperty = null;
            foreach (var zone in copy.Zones)
            {
                zone.DriveW = null;
                zone.DriveH = null;
                zone.DriveThickness = null;
            }
            double aspect = copy.Envelope.Aspect > 0 ? copy.Envelope.Aspect : 1;
            foreach (var zone in copy.Zones.Where(z => z.Round))
            {
                // In envelope widths: the zone is W × aspect long and H wide.
                double side = Math.Min(zone.W * aspect, zone.H);
                double w = side / aspect;
                // About its armour line when it has one (the same share of it stays inside the armour), else about its centre.
                double anchor = zone.ArmorLineX is double line && zone.W > 0 ? Math.Clamp((line - zone.X) / zone.W, 0, 1) : 0.5;
                zone.X += anchor * (zone.W - w);
                zone.W = w;
                // A side zone keeps its edge on the side; a centred one stays centred.
                zone.H = side;
            }
            return copy;
        }

        static void ApplyDrives(ComponentShapeSpec copy, Func<string, double?> lookup)
        {
            foreach (var zone in copy.Zones)
            {
                if (zone.DriveH is { } dh && lookup(dh.Property) is double h)
                    zone.H = Apply(dh, zone.H, h, MinZone, 1);
                if (zone.DriveThickness is { } dt && lookup(dt.Property) is double t)
                    zone.Thickness = Apply(dt, zone.Thickness, t, 0.005, 0.5);
            }
            foreach (var zone in copy.Zones.ToList())
            {
                if (zone.DriveW is { } dw && lookup(dw.Property) is double w)
                {
                    double maxW = 1 - MinRestShare * (1 - zone.W);
                    Stretch(copy, zone, Apply(dw, zone.W, w, MinZone, Math.Max(MinZone, maxW)));
                }
            }
        }

        /// <summary>Gives <paramref name="zone"/> the length <paramref name="newW"/> and moves every X of the spec to match.</summary>
        static void Stretch(ComponentShapeSpec spec, ShapeZone zone, double newW)
        {
            double a = zone.X, w0 = zone.W, b = a + w0;
            if (w0 <= 0 || Math.Abs(newW - w0) < 1e-12 || 1 - w0 < 1e-9)
                return;
            double rest = (1 - newW) / (1 - w0);
            double Map(double t)
            {
                double mapped = t <= a ? t * rest
                    : t >= b ? a * rest + newW + (t - b) * rest
                    : a * rest + (t - a) * newW / w0;
                return Math.Clamp(mapped, 0, 1);
            }
            foreach (var z in spec.Zones)
            {
                double x0 = Map(z.X), x1 = Map(z.X + z.W);
                z.X = x0;
                z.W = Math.Max(x1 - x0, 1e-6);
                if (z.ArmorLineX is double line)
                    z.ArmorLineX = Math.Clamp(Map(line), z.X, z.X + z.W);
            }
            foreach (var hardpoint in spec.Hardpoints)
                hardpoint.X = Map(hardpoint.X);
        }
    }
}
