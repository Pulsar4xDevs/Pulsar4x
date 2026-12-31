using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>Edges of a zone the Component Shape Editor can drag, in the component's own terms.</summary>
    [Flags]
    public enum ZoneHandle
    {
        None = 0,
        /// <summary>The fore edge, X + W (on the canvas the left edge: the nose points left).</summary>
        Fore = 1 << 0,
        /// <summary>The aft edge, X (the right edge on the canvas).</summary>
        Aft = 1 << 1,
        /// <summary>The port edge (the bottom edge on the canvas).</summary>
        Port = 1 << 2,
        /// <summary>The starboard edge (the top edge on the canvas).</summary>
        Starboard = 1 << 3,
    }

    /// <summary>A template file could not be patched; the message says why. The file is left as it was.</summary>
    public class ShapePatchException : Exception
    {
        public ShapePatchException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// The plain logic behind the Component Shape Editor (a debug window in the client host): canvas mapping, zone
    /// moving and resizing, shape JSON in the TemplateFiles style, and writing one template's Shape block back to its file.
    /// <para>
    /// Normalized canvas coordinates: x is the zone X axis (0 = aft end, 1 = fore end); y runs across the envelope,
    /// 0 = the starboard edge, 1 = the port edge (port is +Y in the ship frame). The canvas draws the nose to the left
    /// and port down, like the Ship Designer and the Hit Replay Viewer: x = 1 is the canvas's left side, y = 1 its bottom.
    /// </para>
    /// </summary>
    public static class ComponentShapeEditorLogic
    {
        public const double DefaultGrid = 0.05;
        public const double DefaultMinSize = 0.02;

        /// <summary>Digits kept for numbers written to JSON, so snapping noise (0.15000000000000002) does not reach the files.</summary>
        public const int JsonDigits = 6;

        // ---- canvas mapping ----

        /// <summary>Pixel position of normalized (x, y) on a canvas box at (originX, originY) of the given size: +x goes left, +y down.</summary>
        public static (double Px, double Py) ToCanvas(double x, double y, double originX, double originY, double width, double height)
            => (originX + (1 - x) * width, originY + y * height);

        /// <summary>Normalized (x, y) of a pixel on the canvas box; the inverse of <see cref="ToCanvas"/>.</summary>
        public static (double X, double Y) ToNormalized(double px, double py, double originX, double originY, double width, double height)
            => (width > 0 ? 1 - (px - originX) / width : 0, height > 0 ? (py - originY) / height : 0);

        /// <summary>
        /// The zone's box in normalized coordinates. A zone has no Y of its own: Port and Starboard zones sit against
        /// that edge, all others (Center, Fore, Aft) on the centreline, as the damage scene builder lays them out.
        /// </summary>
        public static (double X0, double X1, double Y0, double Y1) ZoneBox(ShapeZone zone)
        {
            double x0 = zone.X, x1 = zone.X + zone.W, h = zone.H;
            return zone.Side switch
            {
                ShapeSide.Port => (x0, x1, 1 - h, 1),
                ShapeSide.Starboard => (x0, x1, 0, h),
                _ => (x0, x1, 0.5 - h / 2, 0.5 + h / 2),
            };
        }

        /// <summary>A hardpoint's normalized point. Its own Y is 0 at the port edge, so it flips.</summary>
        public static (double X, double Y) HardpointPoint(ShapeHardpoint hardpoint) => (hardpoint.X, 1 - hardpoint.Y);

        /// <summary>The last (topmost) zone under normalized (x, y), or -1. Discs only count inside their ellipse.</summary>
        public static int ZoneAt(ComponentShapeSpec spec, double x, double y)
        {
            for (int i = spec.Zones.Count - 1; i >= 0; i--)
            {
                var zone = spec.Zones[i];
                var (x0, x1, y0, y1) = ZoneBox(zone);
                if (x < x0 || x > x1 || y < y0 || y > y1)
                    continue;
                if (zone.Op == ZoneOp.Disc)
                {
                    double rx = (x1 - x0) / 2, ry = (y1 - y0) / 2;
                    if (rx <= 0 || ry <= 0)
                        continue;
                    double dx = (x - (x0 + rx)) / rx, dy = (y - (y0 + ry)) / ry;
                    if (dx * dx + dy * dy > 1)
                        continue;
                }
                return i;
            }
            return -1;
        }

        /// <summary>
        /// The edges of <paramref name="zone"/> within the given tolerances of normalized (x, y). The edge a Port or
        /// Starboard zone is anchored to cannot be dragged, so it is never returned.
        /// </summary>
        public static ZoneHandle HandleAt(ShapeZone zone, double x, double y, double tolX, double tolY)
        {
            var (x0, x1, y0, y1) = ZoneBox(zone);
            if (x < x0 - tolX || x > x1 + tolX || y < y0 - tolY || y > y1 + tolY)
                return ZoneHandle.None;
            var handle = ZoneHandle.None;
            double toFore = Math.Abs(x - x1), toAft = Math.Abs(x - x0);
            if (toFore <= tolX && toFore <= toAft)
                handle |= ZoneHandle.Fore;
            else if (toAft <= tolX)
                handle |= ZoneHandle.Aft;
            double toStarboard = Math.Abs(y - y0), toPort = Math.Abs(y - y1);
            if (zone.Side != ShapeSide.Starboard && toStarboard <= tolY && (toStarboard <= toPort || zone.Side == ShapeSide.Port))
                handle |= ZoneHandle.Starboard;
            else if (zone.Side != ShapeSide.Port && toPort <= tolY)
                handle |= ZoneHandle.Port;
            return handle;
        }

        // ---- moving and resizing ----

        /// <summary><paramref name="value"/> to the nearest multiple of <paramref name="grid"/>; unchanged when the grid is 0 or less.</summary>
        public static double Snap(double value, double grid)
            => grid > 0 ? Clean(Math.Round(value / grid) * grid) : value;

        /// <summary>
        /// The side a zone dragged to normalized height <paramref name="y"/> should anchor to: the starboard third,
        /// the port third, or the centre. A full-width zone keeps its side, and so does a Fore or Aft zone left in the centre.
        /// </summary>
        public static ShapeSide LaneSide(double y, ShapeSide current, double h)
        {
            if (h >= 1)
                return current;
            if (y < 1.0 / 3)
                return ShapeSide.Starboard;
            if (y > 2.0 / 3)
                return ShapeSide.Port;
            return current is ShapeSide.Fore or ShapeSide.Aft or ShapeSide.Center ? current : ShapeSide.Center;
        }

        /// <summary>
        /// Moves <paramref name="zone"/> so its aft edge is at <paramref name="x"/> less <paramref name="grabDx"/> (where on
        /// the zone it was grabbed), snapped, and kept inside 0..1; its side follows <paramref name="y"/> (see <see cref="LaneSide"/>).
        /// </summary>
        public static void MoveZone(ShapeZone zone, double grabDx, double x, double y, double grid)
        {
            zone.X = Clean(Math.Clamp(Snap(x - grabDx, grid), 0, Math.Max(0, 1 - zone.W)));
            zone.Side = LaneSide(y, zone.Side, zone.H);
        }

        /// <summary>
        /// Drags the <paramref name="handle"/> edges of <paramref name="zone"/> to normalized (x, y), snapped, keeping the
        /// zone inside 0..1 and at least <paramref name="minSize"/> long and wide. The opposite edge stays put; a centred
        /// zone grows on both sides at once.
        /// </summary>
        public static void ResizeZone(ShapeZone zone, ZoneHandle handle, double x, double y, double grid, double minSize = DefaultMinSize)
        {
            if (handle.HasFlag(ZoneHandle.Fore))
            {
                double x1 = Math.Clamp(Snap(x, grid), Math.Min(zone.X + minSize, 1), 1);
                zone.W = Clean(x1 - zone.X);
            }
            else if (handle.HasFlag(ZoneHandle.Aft))
            {
                double x1 = zone.X + zone.W;
                double x0 = Math.Clamp(Snap(x, grid), 0, Math.Max(0, x1 - minSize));
                zone.X = Clean(x0);
                zone.W = Clean(x1 - x0);
            }
            if ((handle & (ZoneHandle.Port | ZoneHandle.Starboard)) != 0)
            {
                double h = zone.Side switch
                {
                    ShapeSide.Port => 1 - y,
                    ShapeSide.Starboard => y,
                    _ => 2 * Math.Abs(y - 0.5),
                };
                zone.H = Clean(Math.Clamp(Snap(h, grid), minSize, 1));
            }
        }

        /// <summary>Pulls a zone's numbers back inside the envelope after a typed edit: W and H in [minSize, 1], X in [0, 1 - W], Thickness in [0, 0.5].</summary>
        public static void ClampZone(ShapeZone zone, double minSize = DefaultMinSize)
        {
            zone.W = Math.Clamp(zone.W, minSize, 1);
            zone.X = Math.Clamp(zone.X, 0, 1 - zone.W);
            zone.H = Math.Clamp(zone.H, minSize, 1);
            zone.Thickness = Math.Clamp(zone.Thickness, 0, 0.5);
        }

        static double Clean(double value) => Math.Round(value, 9);

        // ---- copies and starters ----

        public static ComponentShapeSpec DeepCopy(ComponentShapeSpec spec)
        {
            return new ComponentShapeSpec
            {
                Envelope = new ShapeEnvelope
                {
                    Aspect = spec.Envelope.Aspect, Height = spec.Envelope.Height, AspectProperty = spec.Envelope.AspectProperty,
                    AspectMin = spec.Envelope.AspectMin, AspectMax = spec.Envelope.AspectMax,
                },
                Placement = new ShapePlacement
                {
                    Exposure = spec.Placement.Exposure,
                    Faces = spec.Placement.Faces,
                    ClearArcDeg = spec.Placement.ClearArcDeg,
                    SpansBeam = spec.Placement.SpansBeam,
                    SideDoors = spec.Placement.SideDoors,
                },
                Form = spec.Form,
                Zones = spec.Zones.Select(CopyZone).ToList(),
                Hardpoints = spec.Hardpoints.Select(h => new ShapeHardpoint { Id = h.Id, Kind = h.Kind, X = h.X, Y = h.Y, Faces = h.Faces }).ToList(),
                Site = spec.Site == null ? null : new ShapeSite { Kind = spec.Site.Kind, Hardness = spec.Site.Hardness, Albedo = spec.Site.Albedo, HeightM = spec.Site.HeightM, AreaProperty = spec.Site.AreaProperty },
            };
        }

        public static ShapeZone CopyZone(ShapeZone zone)
        {
            return new ShapeZone
            {
                Id = zone.Id,
                Side = zone.Side,
                Op = zone.Op,
                X = zone.X,
                W = zone.W,
                H = zone.H,
                Thickness = zone.Thickness,
                Resources = new Dictionary<string, double>(zone.Resources),
                Bond = zone.Bond,
                Stretch = zone.Stretch,
                Contents = zone.Contents,
                Form = zone.Form,
                Round = zone.Round,
                Domed = zone.Domed,
                Dish = zone.Dish,
                ArmorLineX = zone.ArmorLineX,
                DriveW = CopyDrive(zone.DriveW),
                DriveH = CopyDrive(zone.DriveH),
                DriveThickness = CopyDrive(zone.DriveThickness),
                Rise = zone.Rise == null ? null : new ZoneRise { Form = zone.Rise.Form, Base = zone.Rise.Base, Top = zone.Rise.Top, WallM = zone.Rise.WallM, WidthM = zone.Rise.WidthM },
            };
        }

        static ShapeDrive? CopyDrive(ShapeDrive? drive)
            => drive == null ? null : new ShapeDrive { Property = drive.Property, Ref = drive.Ref, Exponent = drive.Exponent, Min = drive.Min, Max = drive.Max, Floor = drive.Floor, Ceiling = drive.Ceiling };

        static JObject DriveToJObject(ShapeDrive drive)
        {
            var d = new JObject
            {
                ["Property"] = drive.Property,
                ["Ref"] = Number(drive.Ref),
                ["Exponent"] = Number(drive.Exponent),
                ["Min"] = Number(drive.Min),
                ["Max"] = Number(drive.Max),
            };
            if (drive.Floor is double floor)
                d["Floor"] = Number(floor);
            if (drive.Ceiling is double ceiling)
                d["Ceiling"] = Number(ceiling);
            return d;
        }

        /// <summary>"fuel" or "cargo" for a storage template (one with a CargoStorageAtb property), else null.</summary>
        public static string? StorageContents(ComponentTemplateBlueprint template)
        {
            var storage = template.Properties?.FirstOrDefault(p => p.AttributeType?.EndsWith("CargoStorageAtb", StringComparison.Ordinal) == true);
            if (storage == null)
                return null;
            return (storage.PropertyFormula ?? "").Contains(ShipDesignLayout.FuelStoreTypeId, StringComparison.Ordinal) ? "fuel" : "cargo";
        }

        /// <summary>True for a thruster template (one with a NewtonionThrustAtb property): its zones default to a Cylinder.</summary>
        public static bool IsThruster(ComponentTemplateBlueprint template)
            => template.Properties?.Any(p => p.AttributeType?.EndsWith(".NewtonionThrustAtb", StringComparison.Ordinal) == true) == true;

        /// <summary>
        /// The form a zone (or, with <paramref name="zone"/> null, the shape) takes when it names none: what the Form box's
        /// "default" stands for (<see cref="ComponentShapes.FormOf"/>).
        /// </summary>
        public static ZoneForm InheritedForm(ComponentShapeSpec spec, ShapeZone? zone, bool thruster)
        {
            if (zone == null)
                return thruster ? ZoneForm.Cylinder : ZoneForm.Cuboid;
            return ComponentShapes.FormOf(spec, new ShapeZone { Op = zone.Op }, thruster);
        }

        /// <summary>One zone in the editor's side view: its aft and fore edges (0..1 of the length), its height and its form.</summary>
        public readonly record struct SideZone(int Index, double X0, double X1, double HeightOverDiameter, ZoneForm Form);

        /// <summary>
        /// The side view the editor draws under the plan: each zone's length and the height its solid gets in the damage scene
        /// (<see cref="Pulsar4X.Damage.ZoneSolids.Heights"/>), as a share of the hull's diameter, for a part <paramref name="widthOverDiameter"/>
        /// hull diameters wide whose plan footprint holds its volume at the slice's depth (πD/4), as the layout gives it. 1 is
        /// the cap: no solid stands taller than the hull.
        /// </summary>
        public static List<SideZone> SideView(ComponentShapeSpec spec, bool thruster, double widthOverDiameter)
        {
            double width = Math.Max(1e-3, widthOverDiameter), length = Math.Max(0.05, spec.Envelope.Aspect) * width;
            var forms = spec.Zones.Select(z => ComponentShapes.FormOf(spec, z, thruster)).ToList();
            var heights = Pulsar4X.Damage.ZoneSolids.Heights(spec, forms, length, width, length * width * Math.PI / 4, 1, Math.PI / 4);
            return spec.Zones.Select((z, i) => new SideZone(i, z.X, z.X + z.W, heights[i], forms[i])).ToList();
        }

        /// <summary>The fallback a template without a Shape block gets in game: a tank for storage, else one solid block.</summary>
        public static ComponentShapeSpec StarterShape(ComponentTemplateBlueprint template, IReadOnlyDictionary<string, long> cost)
        {
            string? contents = StorageContents(template);
            return contents != null ? ComponentShapes.Tank(cost, contents) : ComponentShapes.Default(cost);
        }

        static readonly Regex MassShare = new(@"^\s*\[Mass\]\s*\*\s*([0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)\s*$", RegexOptions.CultureInvariant);

        /// <summary>
        /// A rough ResourceCost for a design of <paramref name="massKg"/>: formulas of the form "[Mass] * k" give k x mass,
        /// any other formula 10% of the mass (listed in <paramref name="guessed"/>). Only for previews.
        /// </summary>
        public static Dictionary<string, long> SampleCost(ComponentTemplateBlueprint template, double massKg, out List<string> guessed)
        {
            guessed = new List<string>();
            var cost = new Dictionary<string, long>();
            foreach (var (id, formula) in template.ResourceCost ?? new Dictionary<string, string>())
            {
                var match = MassShare.Match(formula ?? "");
                double share;
                if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out share))
                {
                    share = 0.1;
                    guessed.Add(id);
                }
                cost[id] = Math.Max(1, (long)Math.Round(share * massKg));
            }
            return cost;
        }

        // ---- validation ----

        /// <summary>
        /// <see cref="ComponentShapes.Validate"/> plus editor warnings: shares of resources the template does not cost,
        /// template resources no zone names, an armour line on an internal part, and hardpoint ids.
        /// <paramref name="templateResources"/> may be null to skip the resource checks.
        /// </summary>
        public static List<string> Validate(ComponentShapeSpec spec, IEnumerable<string>? templateResources)
        {
            var problems = ComponentShapes.Validate(spec);
            if (templateResources != null)
            {
                var costed = new HashSet<string>(templateResources, StringComparer.Ordinal);
                foreach (var zone in spec.Zones)
                {
                    foreach (var id in zone.Resources.Keys.Where(id => !costed.Contains(id)))
                        problems.Add($"zone '{zone.Id}': '{id}' is not in the template's ResourceCost, its share is ignored");
                }
                var named = new HashSet<string>(spec.Zones.SelectMany(z => z.Resources.Where(r => r.Value > 0).Select(r => r.Key)), StringComparer.Ordinal);
                foreach (var id in costed.Where(id => !named.Contains(id)).OrderBy(id => id, StringComparer.Ordinal))
                    problems.Add($"'{id}' is in no zone: all of it goes to the first zone without Contents");
            }
            if (spec.Placement.Exposure == ShapeExposure.Internal && spec.Zones.Any(z => z.ArmorLineX != null))
                problems.Add("ArmorLineX is set but Placement.Exposure is Internal");
            var hardpointIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hardpoint in spec.Hardpoints)
            {
                if (string.IsNullOrEmpty(hardpoint.Id))
                    problems.Add("hardpoint without Id");
                else if (!hardpointIds.Add(hardpoint.Id))
                    problems.Add($"hardpoint id '{hardpoint.Id}' repeated");
            }
            return problems;
        }

        // ---- JSON ----

        /// <summary>
        /// The spec as a TemplateFiles "Shape" object: the property order of the hand-written files, Op in lower case,
        /// other enums by name, and Thickness, Contents, ArmorLineX, Bond and Stretch only when they say something.
        /// </summary>
        public static JObject ToJObject(ComponentShapeSpec spec)
        {
            var zones = new JArray();
            foreach (var zone in spec.Zones)
            {
                var z = new JObject
                {
                    ["Id"] = zone.Id,
                    ["Side"] = zone.Side.ToString(),
                    ["Op"] = zone.Op.ToString().ToLowerInvariant(),
                    ["X"] = Number(zone.X),
                    ["W"] = Number(zone.W),
                    ["H"] = Number(zone.H),
                };
                if (zone.Op == ZoneOp.Shell || zone.Thickness != 0)
                    z["Thickness"] = Number(zone.Thickness);
                var resources = new JObject();
                foreach (var (id, share) in zone.Resources)
                    resources[id] = Number(share);
                z["Resources"] = resources;
                if (zone.Contents != null)
                    z["Contents"] = zone.Contents;
                if (zone.Form is ZoneForm form)
                    z["Form"] = form.ToString();
                if (zone.Round)
                    z["Round"] = true;
                if (zone.Domed)
                    z["Domed"] = true;
                if (zone.Dish)
                    z["Dish"] = true;
                if (zone.ArmorLineX is double line)
                    z["ArmorLineX"] = Number(line);
                if (zone.Bond != ZoneBond.Welded)
                    z["Bond"] = zone.Bond.ToString();
                if (zone.Stretch != ZoneStretch.Both)
                    z["Stretch"] = zone.Stretch.ToString();
                if (zone.DriveW != null)
                    z["DriveW"] = DriveToJObject(zone.DriveW);
                if (zone.DriveH != null)
                    z["DriveH"] = DriveToJObject(zone.DriveH);
                if (zone.DriveThickness != null)
                    z["DriveThickness"] = DriveToJObject(zone.DriveThickness);
                if (zone.Rise != null)
                {
                    var rise = new JObject { ["Form"] = zone.Rise.Form.ToString() };
                    if (zone.Rise.Base != 0)
                        rise["Base"] = Number(zone.Rise.Base);
                    rise["Top"] = Number(zone.Rise.Top);
                    if (zone.Rise.WallM is double wall)
                        rise["WallM"] = Number(wall);
                    if (zone.Rise.WidthM is double width)
                        rise["WidthM"] = Number(width);
                    z["Rise"] = rise;
                }
                zones.Add(z);
            }
            var hardpoints = new JArray();
            foreach (var hardpoint in spec.Hardpoints)
            {
                hardpoints.Add(new JObject
                {
                    ["Id"] = hardpoint.Id,
                    ["Kind"] = hardpoint.Kind,
                    ["X"] = Number(hardpoint.X),
                    ["Y"] = Number(hardpoint.Y),
                    ["Faces"] = hardpoint.Faces.ToString(),
                });
            }
            var envelope = new JObject { ["Aspect"] = Number(spec.Envelope.Aspect) };
            if (spec.Envelope.Height is double height)
                envelope["Height"] = Number(height);
            if (spec.Envelope.AspectProperty != null)
            {
                envelope["AspectProperty"] = spec.Envelope.AspectProperty;
                envelope["AspectMin"] = Number(spec.Envelope.AspectMin);
                envelope["AspectMax"] = Number(spec.Envelope.AspectMax);
            }
            var result = new JObject
            {
                ["Envelope"] = envelope,
                ["Placement"] = new JObject
                {
                    ["Exposure"] = spec.Placement.Exposure.ToString(),
                    ["Faces"] = spec.Placement.Faces.ToString(),
                    ["ClearArcDeg"] = WholeOrNumber(spec.Placement.ClearArcDeg),
                },
            };
            if (spec.Placement.SpansBeam)
                ((JObject)result["Placement"]!)["SpansBeam"] = true;
            if (spec.Placement.SideDoors)
                ((JObject)result["Placement"]!)["SideDoors"] = true;
            if (spec.Form is ZoneForm shapeForm)
                result["Form"] = shapeForm.ToString();
            if (spec.Site != null)
            {
                var site = new JObject { ["Kind"] = spec.Site.Kind };
                if (spec.Site.Albedo > 0)
                    site["Albedo"] = WholeOrNumber(spec.Site.Albedo);
                if (!string.IsNullOrEmpty(spec.Site.Hardness))
                    site["Hardness"] = spec.Site.Hardness;
                site["HeightM"] = WholeOrNumber(spec.Site.HeightM);
                if (spec.Site.AreaProperty != null)
                    site["AreaProperty"] = spec.Site.AreaProperty;
                result["Site"] = site;
            }
            result["Zones"] = zones;
            result["Hardpoints"] = hardpoints;
            return result;
        }

        static JValue Number(double value) => new(Math.Round(value, JsonDigits));

        /// <summary>Whole numbers as integers, as the files write ClearArcDeg ("120", not "120.0").</summary>
        static JValue WholeOrNumber(double value)
        {
            double rounded = Math.Round(value, JsonDigits);
            return rounded == Math.Floor(rounded) && Math.Abs(rounded) < 1e15 ? new JValue((long)rounded) : new JValue(rounded);
        }

        /// <summary>The spec as indented JSON, two spaces, "\n" line ends, as it goes under "Shape" in a template file.</summary>
        public static string ToJson(ComponentShapeSpec spec)
            => ToJObject(spec).ToString(Formatting.Indented).Replace("\r\n", "\n");

        /// <summary>Reads a Shape object the way the mod loader does (enum names in any case, flags as "Port, Starboard").</summary>
        public static ComponentShapeSpec FromJson(string json)
            => JsonConvert.DeserializeObject<ComponentShapeSpec>(json) ?? throw new JsonException("no Shape object");

        // ---- patching template files ----

        /// <summary>
        /// <paramref name="fileText"/> (a TemplateFiles-style JSON array of mod instructions) with the Shape of the
        /// ComponentTemplate whose Payload.UniqueID is <paramref name="templateId"/> set to <paramref name="spec"/>.
        /// An existing Shape value is replaced in place; with none, Shape is inserted after ResourceCost (or after the
        /// last Payload property). Every other character of the file is kept, and the result is parsed back to check
        /// that only that Shape changed. Throws <see cref="ShapePatchException"/> when it cannot.
        /// </summary>
        public static string PatchTemplateShape(string fileText, string templateId, ComponentShapeSpec spec)
        {
            JArray root;
            try
            {
                root = JToken.Parse(fileText) as JArray ?? throw new ShapePatchException("the file is not a JSON array of mod instructions");
            }
            catch (JsonException e)
            {
                throw new ShapePatchException($"the file is not valid JSON: {e.Message}");
            }

            var matches = Enumerable.Range(0, root.Count).Where(i => Defines(root[i], templateId)).ToList();
            if (matches.Count == 0)
                throw new ShapePatchException($"template '{templateId}' is not in the file");
            if (matches.Count > 1)
                throw new ShapePatchException($"template '{templateId}' is in the file {matches.Count} times");
            int target = matches[0];

            int arrayStart = SkipTrivia(fileText, 0);
            var elements = Elements(fileText, arrayStart);
            if (elements.Count != root.Count)
                throw new ShapePatchException("could not line the file's text up with its JSON");
            var (elementStart, _) = elements[target];
            var payload = Members(fileText, elementStart).Members.FirstOrDefault(m => m.Key == "Payload");
            if (payload == null || fileText[payload.ValueStart] != '{')
                throw new ShapePatchException($"template '{templateId}' has no Payload object");
            var payloadMembers = Members(fileText, payload.ValueStart).Members;

            string newline = fileText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string patched;
            var shape = payloadMembers.FirstOrDefault(m => m.Key == "Shape");
            if (shape != null)
            {
                string value = IndentJson(ToJson(spec), IndentOf(fileText, shape.KeyStart), newline);
                patched = fileText.Substring(0, shape.ValueStart) + value + fileText.Substring(shape.ValueEnd);
            }
            else
            {
                var anchor = payloadMembers.FirstOrDefault(m => m.Key == "ResourceCost") ?? payloadMembers.LastOrDefault()
                             ?? throw new ShapePatchException($"template '{templateId}' has an empty Payload");
                string indent = IndentOf(fileText, anchor.KeyStart);
                string insert = "," + newline + indent + "\"Shape\": " + IndentJson(ToJson(spec), indent, newline);
                patched = fileText.Substring(0, anchor.ValueEnd) + insert + fileText.Substring(anchor.ValueEnd);
            }

            CheckPatch(root, patched, target, spec);
            return patched;
        }

        /// <summary>
        /// Patches the file at <paramref name="path"/> (see <see cref="PatchTemplateShape"/>) and writes it back through a
        /// temporary file beside it, keeping a UTF-8 byte order mark if it had one. Returns false when nothing changed.
        /// </summary>
        public static bool SaveShapeToFile(string path, string templateId, ComponentShapeSpec spec)
        {
            byte[] bytes = File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string patched = PatchTemplateShape(text, templateId, spec);
            if (patched == text)
                return false;
            string temp = path + ".shape-editor.tmp";
            File.WriteAllText(temp, patched, new UTF8Encoding(bom));
            File.Move(temp, path, true);
            return true;
        }

        /// <summary>
        /// The source file of a template, looked for in a "GameData/&lt;modFolder&gt;" (or "Pulsar4X/GameData/&lt;modFolder&gt;")
        /// folder in each start directory or any directory above it: <paramref name="jsonFileName"/> (the blueprint's
        /// file, relative to the mod folder) if it defines the template, else the first JSON file there that does. Null if none.
        /// The build's own Data copy is not a GameData folder, so it is never picked.
        /// </summary>
        public static string? FindTemplateSourceFile(IEnumerable<string> startDirectories, string modFolder, string? jsonFileName, string templateId)
        {
            foreach (var start in startDirectories.Where(d => !string.IsNullOrEmpty(d)))
            {
                for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    foreach (var gameData in new[] { Path.Combine(dir.FullName, "GameData"), Path.Combine(dir.FullName, "Pulsar4X", "GameData") })
                    {
                        string modDir = Path.Combine(gameData, modFolder);
                        if (!Directory.Exists(modDir))
                            continue;
                        if (!string.IsNullOrEmpty(jsonFileName))
                        {
                            // Mod data writes relative paths with '/', on every platform.
                            string named = Path.Combine(modDir, jsonFileName.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(named) && FileDefines(named, templateId))
                                return named;
                        }
                        foreach (var file in Directory.EnumerateFiles(modDir, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                        {
                            if (FileDefines(file, templateId))
                                return file;
                        }
                    }
                }
            }
            return null;
        }

        static bool FileDefines(string path, string templateId)
        {
            try
            {
                string text = File.ReadAllText(path);
                if (!text.Contains("\"" + templateId + "\"", StringComparison.Ordinal))
                    return false;
                return JToken.Parse(text) is JArray array && array.Any(item => Defines(item, templateId));
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        static bool Defines(JToken item, string templateId)
            => item is JObject o && (string?)o["Type"] == "ComponentTemplate" && o["Payload"] is JObject p && (string?)p["UniqueID"] == templateId;

        /// <summary>Parses the patched text and checks only the target's Shape changed, and that it is <paramref name="spec"/>.</summary>
        static void CheckPatch(JArray before, string patched, int target, ComponentShapeSpec spec)
        {
            JArray after;
            try
            {
                after = (JArray)JToken.Parse(patched);
            }
            catch (Exception e) when (e is JsonException or InvalidCastException)
            {
                throw new ShapePatchException($"the patched file did not parse, so it was not written: {e.Message}");
            }
            if (after.Count != before.Count)
                throw new ShapePatchException("the patch changed the number of entries, so it was not written");
            for (int i = 0; i < before.Count; i++)
            {
                if (i == target)
                    continue;
                if (!JToken.DeepEquals(before[i], after[i]))
                    throw new ShapePatchException($"the patch changed entry {i}, so it was not written");
            }
            var oldItem = (JObject)before[target].DeepClone();
            var newItem = (JObject)after[target].DeepClone();
            var newShape = newItem["Payload"]?["Shape"];
            ((JObject)oldItem["Payload"]!).Remove("Shape");
            ((JObject)newItem["Payload"]!).Remove("Shape");
            if (!JToken.DeepEquals(oldItem, newItem))
                throw new ShapePatchException("the patch changed more than the Shape, so it was not written");
            if (newShape == null || !JToken.DeepEquals(newShape, ToJObject(spec)))
                throw new ShapePatchException("the written Shape did not read back the same, so it was not written");
        }

        static string IndentJson(string json, string indent, string newline)
            => string.Join(newline + indent, json.Replace("\r\n", "\n").Split('\n'));

        /// <summary>The leading whitespace of the line <paramref name="index"/> is on.</summary>
        static string IndentOf(string text, int index)
        {
            int lineStart = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
            int end = lineStart;
            while (end < index && (text[end] == ' ' || text[end] == '\t'))
                end++;
            return text.Substring(lineStart, end - lineStart);
        }

        // A small JSON scanner that finds where values sit in the text, so a patch can splice one value and keep the rest
        // byte for byte. It skips // and /* */ comments, as Json.NET does.

        sealed record Member(string Key, int KeyStart, int ValueStart, int ValueEnd);

        static ShapePatchException Bad(int index) => new($"unexpected JSON at character {index}");

        static int SkipTrivia(string s, int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == '﻿')
                {
                    i++;
                }
                else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    int end = s.IndexOf('\n', i);
                    i = end < 0 ? s.Length : end + 1;
                }
                else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                        throw Bad(i);
                    i = end + 2;
                }
                else
                {
                    break;
                }
            }
            return i;
        }

        static int SkipString(string s, int i)
        {
            for (int j = i + 1; j < s.Length; j++)
            {
                if (s[j] == '\\')
                    j++;
                else if (s[j] == '"')
                    return j + 1;
            }
            throw Bad(i);
        }

        /// <summary>The index just past the value that starts at (or after trivia from) <paramref name="i"/>.</summary>
        static int SkipValue(string s, int i)
        {
            i = SkipTrivia(s, i);
            if (i >= s.Length)
                throw Bad(i);
            char c = s[i];
            if (c == '"')
                return SkipString(s, i);
            if (c == '{' || c == '[')
            {
                int depth = 0;
                for (int j = i; j < s.Length; j++)
                {
                    char d = s[j];
                    if (d == '"')
                    {
                        j = SkipString(s, j) - 1;
                    }
                    else if (d == '/' && j + 1 < s.Length && (s[j + 1] == '/' || s[j + 1] == '*'))
                    {
                        j = SkipTrivia(s, j) - 1;
                    }
                    else if (d == '{' || d == '[')
                    {
                        depth++;
                    }
                    else if (d == '}' || d == ']')
                    {
                        depth--;
                        if (depth == 0)
                            return j + 1;
                    }
                }
                throw Bad(i);
            }
            int k = i;
            while (k < s.Length && ",}] \t\r\n/".IndexOf(s[k]) < 0)
                k++;
            return k;
        }

        /// <summary>The members of the object whose '{' is at <paramref name="objectStart"/>, and the index of its '}'.</summary>
        static (List<Member> Members, int Close) Members(string s, int objectStart)
        {
            if (objectStart >= s.Length || s[objectStart] != '{')
                throw Bad(objectStart);
            var members = new List<Member>();
            int i = SkipTrivia(s, objectStart + 1);
            while (i < s.Length && s[i] != '}')
            {
                if (s[i] != '"')
                    throw Bad(i);
                int keyEnd = SkipString(s, i);
                string key = JsonConvert.DeserializeObject<string>(s.Substring(i, keyEnd - i)) ?? "";
                int colon = SkipTrivia(s, keyEnd);
                if (colon >= s.Length || s[colon] != ':')
                    throw Bad(colon);
                int valueStart = SkipTrivia(s, colon + 1);
                int valueEnd = SkipValue(s, valueStart);
                members.Add(new Member(key, i, valueStart, valueEnd));
                i = SkipTrivia(s, valueEnd);
                if (i < s.Length && s[i] == ',')
                    i = SkipTrivia(s, i + 1);
                else if (i >= s.Length || s[i] != '}')
                    throw Bad(i);
            }
            if (i >= s.Length)
                throw Bad(objectStart);
            return (members, i);
        }

        /// <summary>The (start, end) of each element of the array whose '[' is at <paramref name="arrayStart"/>.</summary>
        static List<(int Start, int End)> Elements(string s, int arrayStart)
        {
            if (arrayStart >= s.Length || s[arrayStart] != '[')
                throw Bad(arrayStart);
            var elements = new List<(int, int)>();
            int i = SkipTrivia(s, arrayStart + 1);
            while (i < s.Length && s[i] != ']')
            {
                int end = SkipValue(s, i);
                elements.Add((i, end));
                i = SkipTrivia(s, end);
                if (i < s.Length && s[i] == ',')
                    i = SkipTrivia(s, i + 1);
                else if (i >= s.Length || s[i] != ']')
                    throw Bad(i);
            }
            return elements;
        }
    }
}
