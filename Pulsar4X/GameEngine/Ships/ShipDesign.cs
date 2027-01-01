using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Ships
{
    [JsonObject]
    public class ShipDesign : ICargoable, IConstructableDesign, ISerializable
    {
        /// <summary>Finite collector area (m²) capable of conversion under suitable illumination,
        /// zero if none, or NaN if any positive-count panel is malformed or the area overflows.
        /// This is NOT a power rating; runtime supplies the local spectrum.</summary>
        public static double GetSolarCollectionArea(IEnumerable<(ComponentDesign design, int count)> components)
        {
            double area = 0;
            foreach (var (design, count) in components)
            {
                if (count <= 0 || !design.TryGetAttribute<Pulsar4X.Energy.EnergySolarGenerationAtb>(out var panel))
                    continue;
                var band = panel.AbsorptionWaveformCapability;
                // Validate every installed panel before skipping inert ones: NaN can poison
                // the runtime sum even when a different panel provides useful conversion.
                if (!double.IsFinite(panel.Area_m2) || panel.Area_m2 < 0
                    || !double.IsFinite(panel.BestEfficiency) || panel.BestEfficiency < 0
                    || !double.IsFinite(panel.WorstEfficiency) || panel.WorstEfficiency < 0
                    || band == null || !double.IsFinite(band.WavelengthMin_nm)
                    || !double.IsFinite(band.WavelengthAverage_nm) || !double.IsFinite(band.WavelengthMax_nm)
                    || band.WavelengthMax_nm < band.WavelengthMin_nm)
                    return double.NaN;
                if (panel.Area_m2 == 0 || (panel.BestEfficiency == 0 && panel.WorstEfficiency == 0)
                    || band.WavelengthMax_nm == band.WavelengthMin_nm)
                    continue;
                double contribution = panel.Area_m2 * count;
                if (!double.IsFinite(contribution) || !double.IsFinite(area + contribution))
                    return double.NaN;
                area += contribution;
            }
            return area;
        }

        public ConstructableGuiHints GuiHints { get; } = ConstructableGuiHints.CanBeLaunched;
        public int ID { get; private set; } = Game.GetEntityID();
        public string UniqueID { get; private set; } = Guid.NewGuid().ToString();
        public string Name { get; set; }
        public string CargoTypeID { get; }
        public int DesignVersion { get; set; }= 0;
        public bool IsObsolete { get; set; } = false;
        /// <summary>Fleet role: park at a survey parent, do not take survey jobs. Copied to
        /// <see cref="ShipInfoDB.Tanker"/> at spawn.</summary>
        public bool Tanker { get; set; } = false;
        /// <summary>
        /// A station (<see cref="Stations"/>): it has no thrust and cannot move, carries orbital facilities, and has a heavy structure
        /// (<see cref="StructureMassKg"/>). Set before <see cref="Recalculate"/>, which adds the structure.
        /// </summary>
        public bool Station { get; set; } = false;
        public bool IsValid { get; set; } = true; // Used by ship designer & production
        public long MassPerUnit { get; private set; }
        public double VolumePerUnit { get; private set; }
        public double Density { get; }

        private int _factionId;

        /// <summary>
        /// m^3
        /// </summary>
        //public double Volume;

        /// <summary>
        /// This lists all the components in order for the design, from front to back, and how many "wide".
        /// note that component types can be split/arranged ie:
        /// (bridge,1), (fueltank,2), (cargo,1)(fueltank,1)(engine,3) would have a bridge at teh front,
        /// then two fueltanks behind, one cargo, another single fueltank, then finaly three engines.
        /// </summary>
        public List<(ComponentDesign design, int count)> Components;
        /// <summary>The armour material and the thickness of its belt, mm: the hull's sides, bow and stern (<see cref="ArmorFaces"/>).</summary>
        public (ArmorBlueprint type, float thickness) Armor;

        /// <summary>The thickness of the top and bottom (dorsal and ventral) armour, mm, of the same material. Null: as thick as the sides.</summary>
        public float? ArmorTopBottom { get; set; }

        /// <summary>The top and bottom armour's thickness, mm: <see cref="ArmorTopBottom"/>, or the sides'.</summary>
        [JsonIgnore]
        public float ArmorTopBottomMm => ArmorTopBottom ?? Armor.thickness;

        /// <summary>The thicker of the two, metres: what the layout leaves room for round the parts. 0 with no armour.</summary>
        [JsonIgnore]
        public double ArmorRoomM => Armor.type != null ? Math.Max(0, Math.Max(Armor.thickness, ArmorTopBottomMm)) / 1000.0 : 0;

        /// <summary>No armour at all, sides or top and bottom (ADA-410): the ship is drawn with no hull, its parts bare on a truss. Only the look follows from it.</summary>
        [JsonIgnore]
        public bool IsUnarmoured => !(ArmorRoomM > 0);

        public Dictionary<string, long> ResourceCosts { get; internal set; } = new Dictionary<string, long>();
        public Dictionary<string, long> MineralCosts = new Dictionary<string, long>();
        public Dictionary<string, long> MaterialCosts = new Dictionary<string, long>();
        public Dictionary<string, long> ComponentCosts = new Dictionary<string, long>();
        public Dictionary<string, long> ShipInstanceCost = new Dictionary<string, long>();
        /// <summary>Crew the design needs: part crew, without the captain; 0 for an automated design (no bridge). See <see cref="ShipCrew.CrewRequired"/>.</summary>
        public int CrewReq;

        /// <summary>Crew bunks the design has (crew quarters only; a bridge's cabins are <see cref="OfficerSlots"/>). <see cref="ShipCrew.Berths"/>.</summary>
        public int CrewBerths;

        /// <summary>Officer slots the design's bridges give (the captain for now).</summary>
        public int OfficerSlots;

        /// <summary>True when the design has a bridge and so wants a captain; false means automated (no crew, no orders of its own).</summary>
        public bool NeedsCaptain;
        public long IndustryPointCosts { get; private set; }

        /// <summary>
        /// Assembly energy of the hull job, kWh: IndustryPointCosts x ship-assembly EnergyPerPoint
        /// (5 kWh). The components are their own jobs and carry their own energy.
        /// </summary>
        [JsonProperty]
        public double EnergyCost { get; private set; }

        /// <summary>
        /// Everything a ship takes to build, kWh: assembly plus each component's build energy
        /// x its count.
        /// </summary>
        public double TotalBuildEnergy => EnergyCost + ComponentBuildEnergy(Components?.Where(c => !LocalConstructionJob.IsSiteOnly(c.design)));

        /// <summary>Σ component build energy x count, kWh.</summary>
        public static double ComponentBuildEnergy(IEnumerable<(ComponentDesign design, int count)>? components)
        {
            double sum = 0;
            if (components == null)
                return sum;
            foreach (var (design, count) in components)
                sum += design.EnergyCost * count;
            return sum;
        }

        /// <summary>Assembly energy of a hull of this mass, kWh, as <see cref="Recalculate"/> sets it.</summary>
        public static double AssemblyEnergy(FactionDataStore data, long massPerUnit)
            => (long)(massPerUnit * 0.1) * data.EnergyPerPoint(CoreIds.ShipAssembly);

        //TODO: this is one of those places where moddata has bled into hardcode...
        //the guid here is from IndustryTypeData.json "Ship Assembly"
        public string IndustryTypeID { get; } = CoreIds.ShipAssembly; //new Guid("91823C5B-A71A-4364-A62C-489F0183EFB5");
        public ushort OutputAmount { get; } = 1;

        public void OnConstructionComplete(Entity industryEntity, CargoStorageDB storage, string productionLine, IndustryJob batchJob, IConstructableDesign designInfo)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            batchJob.NumberCompleted++;
            batchJob.ResourcesRequiredRemaining = new Dictionary<string, long>(designInfo.ResourceCosts);
            batchJob.ProductionPointsLeft = designInfo.IndustryPointCosts;

            // The hull stays on this slip. LaunchComplexProcessor is the only path that creates the ship.
            var shipDesign = (ShipDesign)designInfo;
            // Named after its design ("Newton Tug I", "Newton Tug II", ...) like the starting ships, so the
            // ship can be traced back to the job. A random theme name used to make it look unrelated.
            string shipName = NextShipName(industryEntity, shipDesign.Name);
            var line = industryDB.ProductionLines[productionLine];
            line.Hulls.Add(new IndustryAbilityDB.YardHull
            {
                DesignId = shipDesign.UniqueID,
                Name = shipName,
                Mass = shipDesign.MassPerUnit,
            });
            if (industryEntity.Manager != null)
                industryEntity.Manager.Game.Events.Publish(Pulsar4X.Events.Event.Create(
                    Pulsar4X.Events.EventType.ProductionCompleted,
                    industryEntity.StarSysDateTime,
                    $"{shipName} ({shipDesign.Name}) finished on {line.Name}; "
                    + (Stations.IsStation(industryEntity) ? "the station releases it into orbit" : "it launches from the Spaceport"),
                    industryEntity.FactionOwnerID,
                    industryEntity.Manager.ManagerID,
                    industryEntity.Id));

            if (batchJob.NumberCompleted == batchJob.NumberOrdered)
            {
                industryDB.ProductionLines[productionLine].Jobs.Remove(batchJob);
                if (batchJob.Auto)
                {
                    batchJob.NumberCompleted = 0;
                    industryDB.ProductionLines[productionLine].Jobs.Add(batchJob);
                }
            }
        }

        /// <summary>The design name and the next roman numeral not used by the faction's ships or hulls waiting on a slip.</summary>
        internal static string NextShipName(Entity industryEntity, string designName)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var game = industryEntity.Manager?.Game;
            if (game != null)
            {
                foreach (var system in game.Systems)
                {
                    foreach (var ship in system.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>())
                        if (ship.FactionOwnerID == industryEntity.FactionOwnerID && ship.TryGetDataBlob<NameDB>(out var name))
                            taken.Add(name.GetName(industryEntity.FactionOwnerID));
                    foreach (var yard in system.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
                        if (yard.FactionOwnerID == industryEntity.FactionOwnerID)
                        {
                            if (!yard.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
                            foreach (var l in industryAbilityDB.ProductionLines.Values)
                                foreach (var hull in l.Hulls)
                                    taken.Add(hull.Name);
                        }
                }
            }
            for (int n = 1; ; n++)
            {
                string candidate = designName + " " + Roman(n);
                if (!taken.Contains(candidate))
                    return candidate;
            }
        }

        static string Roman(int n)
        {
            var parts = new (int Value, string Text)[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") };
            var text = new System.Text.StringBuilder();
            foreach (var (value, roman) in parts)
                for (; n >= value; n -= value)
                    text.Append(roman);
            return text.ToString();
        }

        public int CreditCost;
        public EntityDamageProfileDB DamageProfileDB;

        /// <summary>
        /// The design's plan-view layout (see <see cref="ShipLayout"/>), saved with the design. Made when the design is created
        /// or saved (<see cref="Recalculate"/>); null only for saves from before layouts, which get one from <see cref="GetOrCreateLayout"/>.
        /// </summary>
        public ShipLayout? Layout { get; set; }

        /// <summary>The layout's version: 0 with no layout, 1 for the first, one more for each re-layout.</summary>
        [JsonIgnore]
        public int LayoutVersion => Layout?.LayoutVersion ?? 0;

        /// <summary>
        /// The layout style: the id of one of the faction's house styles (<see cref="FactionInfoDB.LayoutStyles"/>) or of a
        /// <see cref="LayoutStylePresets"/> preset. Null or unknown means the default style.
        /// </summary>
        public string? LayoutStyleId { get; set; }

        /// <summary>
        /// The design's own layout rules, on top of its style: each field left null inherits from the style. Null (as in saves
        /// from before overrides) overrides nothing. See <see cref="ShipDesignLayout.StyleFor(ShipDesign)"/>.
        /// </summary>
        public LayoutStyle? LayoutStyleOverrides { get; set; }

        /// <summary>
        /// How the ship goes together when it is built from hull sections (docs/plans/hull-sections.md): each part, and what holds it. It
        /// counts the same parts as <see cref="Components"/> (<see cref="Recalculate"/> sees to it), and <see cref="Layout"/> is read
        /// off it. Null, as in saves from before it: the layout is worked out from the parts list.
        /// </summary>
        public Pulsar4X.Api.ShipHullSpec? Hull { get; set; }

        /// <summary>
        /// The class's own livery, part by part over the faction's (<see cref="FactionInfoDB.ShipLivery"/>). Null, as in saves from
        /// before it: the faction's.
        /// </summary>
        public ShipLiverySpec? Livery { get; set; }

        /// <summary>
        /// The faction whose house styles <see cref="LayoutStyleId"/> may name. Not saved: set when the design is made or
        /// recalculated, and by the faction after a load.
        /// </summary>
        [JsonIgnore]
        internal FactionInfoDB? LayoutFaction { get; set; }

        /// <summary>
        /// The armour material the structural supports are made of (an id in the faction's armour list). Null (as in saves from before
        /// supports): <see cref="ShipSupports.DefaultMaterialId"/>. See <see cref="ShipSupports"/>.
        /// </summary>
        public string? SupportMaterialId { get; set; }

        /// <summary>The structural supports' mass, kg, as <see cref="Recalculate"/> last worked it out (part of <see cref="MassPerUnit"/>).</summary>
        [JsonIgnore]
        public double SupportMassKg { get; private set; }

        /// <summary>A station's structure, kg (<see cref="Stations.StructureKg"/>, part of <see cref="MassPerUnit"/>); 0 for a ship.</summary>
        [JsonIgnore]
        public double StructureMassKg => Station ? Stations.StructureKg(Components) : 0;

        /// <summary>Hull diameter in metres. Null works it out from the volume and the style's aspect (see <see cref="ShipDesignLayout.HullFor"/>).</summary>
        public double? HullDiameterM { get; set; }

        /// <summary>
        /// The saved layout while it still places exactly the design's slots; otherwise a new one, laid out with the old as
        /// previous (pinned slots stay put), saved on the design and returned.
        /// </summary>
        public ShipLayout GetOrCreateLayout(ModDataStore? data)
        {
            var slots = ShipDesignLayout.SlotInputs(this, data);
            var layout = Layout;
            if (layout != null && ShipDesignLayout.Matches(layout, slots))
                return layout;
            layout = ShipDesignLayout.Solve(this, slots, layout);
            Layout = layout;
            return layout;
        }

        /// <summary>
        /// Lays the design out again (after a style or hull change, or Auto-Layout), the current layout as previous: pinned slots stay,
        /// held ones (<see cref="SlotPlacement.Held"/>) are let go first. Returns the new layout.
        /// </summary>
        public ShipLayout Relayout(ModDataStore? data)
        {
            if (Layout != null)
                Layout = ShipDesignLayout.WithUnheld(Layout);
            Layout = ShipDesignLayout.Solve(this, ShipDesignLayout.SlotInputs(this, data), Layout);
            return Layout;
        }

        /// <summary>
        /// Lays the design out again and keeps the result only when it differs from the saved layout's plan, so an unchanged
        /// design keeps its layout (and version). Called by <see cref="Recalculate"/>: every created or saved design has a layout.
        /// </summary>
        public ShipLayout RefreshLayout(ModDataStore? data)
        {
            var fresh = ShipDesignLayout.Solve(this, ShipDesignLayout.SlotInputs(this, data), Layout);
            if (Layout == null || !ShipDesignLayout.SamePlan(Layout, fresh))
                Layout = fresh;
            return Layout;
        }

        /// <summary>
        /// Moves slot <paramref name="slotId"/> so its centre is at (<paramref name="x"/>, <paramref name="y"/>) metres in the plan view
        /// (+X fore, +Y port), turns it to <paramref name="rotationDeg"/> (0, 90, 180 or 270) and pins it. Nothing else moves until the
        /// next <see cref="Relayout"/>, which keeps it there. False when the design has no layout or the layout no such slot.
        /// </summary>
        public bool PinSlot(string slotId, double x, double y, int rotationDeg, double? tiltDeg = null, double? zM = null)
        {
            if (Layout == null)
                return false;
            var pinned = ShipDesignLayout.WithPinned(Layout, slotId, x, y, rotationDeg, tiltDeg, zM);
            if (pinned == null)
                return false;
            Layout = pinned;
            return true;
        }

        /// <summary>
        /// Holds slot <paramref name="slotId"/> at (<paramref name="x"/>, <paramref name="y"/>) turned <paramref name="rotationDeg"/>
        /// (and <paramref name="tiltDeg"/>): as <see cref="PinSlot"/>, but held, not pinned (<see cref="SlotPlacement.Held"/>; a saved
        /// design's held slots come back this way). False when the design has no layout or no such slot.
        /// </summary>
        public bool HoldSlot(string slotId, double x, double y, int rotationDeg, double tiltDeg = 0, double? zM = null)
        {
            if (!PinSlot(slotId, x, y, rotationDeg, tiltDeg, zM))
                return false;
            Layout = Layout! with { Slots = Layout.Slots.Select(s => s.SlotId == slotId ? s with { Pinned = false, Held = true } : s).ToList() };
            return true;
        }

        /// <summary>
        /// Unpins slot <paramref name="slotId"/> (an engine of a ring with its whole ring, <see cref="ShipDesignLayout.EngineRingOf"/>);
        /// it stays where it is until the next <see cref="Relayout"/>. False when it was not pinned.
        /// </summary>
        public bool UnpinSlot(string slotId)
        {
            if (Layout?.Find(slotId) is not { Pinned: true })
                return false;
            var ring = ShipDesignLayout.EngineRingOf(this, Layout, slotId);
            Layout = ShipDesignLayout.WithUnpinned(Layout, ring.Count > 0 ? ring : new List<string> { slotId });
            return true;
        }

        /// <summary>
        /// Ship designer 1222b: lays the design out again after its parts list was reordered, so list order alone sets the order
        /// along the ship: every part inside the hull and every engine is let go (unpinned, unheld) first; parts outside the hull
        /// keep their pins, except (ship designer 1224) one pinned where the new order does not let it stand. Returns the new layout.
        /// </summary>
        public ShipLayout RelayoutInListOrder(ModDataStore? data)
        {
            if (Layout != null)
            {
                var engines = new HashSet<string>(Components.Where(c => ShipDesignLayout.CategoryOf(c.design) == CoreCategory.Engines)
                    .Select(c => c.design.UniqueID), StringComparer.Ordinal);
                var letGo = Layout.Slots.Where(s => s.Side == SlotSide.Inside || engines.Contains(s.ComponentDesignId)).Select(s => s.SlotId).ToList();
                Layout = ShipDesignLayout.WithUnheld(ShipDesignLayout.WithUnpinned(Layout, letGo));
            }
            var slots = ShipDesignLayout.SlotInputs(this, data);
            Layout = ShipDesignLayout.Solve(this, slots, Layout);
            var strays = LayoutRules.OutOfListOrder(Layout, slots).SelectMany(p => new[] { p.Before, p.After })
                .Where(id => Layout.Find(id)!.Pinned).ToHashSet(StringComparer.Ordinal);
            if (strays.Count > 0)
                Layout = ShipDesignLayout.Solve(this, slots, ShipDesignLayout.WithUnpinned(Layout, strays));
            return Layout;
        }

        /// <summary>Unpins every slot; they stay where they are until the next <see cref="Relayout"/>. Returns how many were pinned.</summary>
        public int UnpinAllSlots()
        {
            if (Layout == null)
                return 0;
            int count = Layout.Slots.Count(s => s.Pinned);
            if (count > 0)
                Layout = ShipDesignLayout.WithUnpinned(Layout, null);
            Layout = ShipDesignLayout.WithUnheld(Layout);
            return count;
        }

        /// <summary>
        /// Job solar-mounts-layout-1219: mounts the solar panels named in <paramref name="slotIds"/> on the plan's sides, and every
        /// other solar panel upright on the hull's spine, dorsal or ventral (<see cref="SlotPlacement.Spine"/>, the default); a slot
        /// that may not mount on the spine (<see cref="LayoutRules.CanMountOnSpine"/>), or is no solar panel (a scanner goes through
        /// <see cref="SetSpineMountSlots"/>), stays as it is. A panel whose mount changes is
        /// let go (unpinned, unheld) so it is placed afresh; then the design is laid out again round the other pins. Auto-Layout and
        /// Reset Pins keep the choice (<see cref="ShipDesignLayout.Solve"/>).
        /// </summary>
        public ShipLayout SetSideMountSlots(IReadOnlyCollection<string> slotIds, ModDataStore? data)
        {
            var slots = ShipDesignLayout.SlotInputs(this, data);
            var layout = GetOrCreateLayout(data);
            var mountable = slots.Where(s => LayoutRules.CanMountOnSpine(s) && LayoutRules.SpineByDefault(s)).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
            Layout = layout with
            {
                Slots = layout.Slots.Select(s =>
                {
                    if (!mountable.Contains(s.SlotId) || slotIds.Contains(s.SlotId) != s.SpineMounted)
                        return s;
                    // Which side of the hull it lands on is the layout's to choose: any spine mount here asks for the spine, and none
                    // for a side (three or more on a side stand in a ring, job mount-roll-thirds-1220).
                    return s with
                    {
                        Spine = s.SpineMounted ? SpineMount.None : SpineMount.Dorsal, RadialDeg = null, SpanM = 0, SideRing = false, Pinned = false, Held = false,
                    };
                }).ToList(),
            };
            Layout = ShipDesignLayout.Solve(this, slots, Layout);
            return Layout;
        }

        /// <summary>
        /// Job dorsal-ventral-sensors-1219: mounts each sensor or scanner named in <paramref name="mounts"/> on the hull's spine,
        /// on top of the hull (<see cref="SpineMount.Dorsal"/>) or under it (<see cref="SpineMount.Ventral"/>), and every other
        /// one at its usual mount (the default). A slot that is no scanner that may mount on the spine
        /// (<see cref="LayoutRules.CanMountOnSpine"/>; solar panels go through <see cref="SetSideMountSlots"/>) stays as it is.
        /// A scanner whose mount changes is let go (unpinned, unheld)
        /// so it is placed afresh; then the design is laid out again round the other pins. Auto-Layout and Reset Pins keep the
        /// choice (<see cref="ShipDesignLayout.Solve"/>).
        /// </summary>
        public ShipLayout SetSpineMountSlots(IReadOnlyDictionary<string, SpineMount> mounts, ModDataStore? data)
        {
            var slots = ShipDesignLayout.SlotInputs(this, data);
            var layout = GetOrCreateLayout(data);
            var mountable = slots.Where(s => LayoutRules.CanMountOnSpine(s) && !LayoutRules.SpineByDefault(s)).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
            Layout = layout with
            {
                Slots = layout.Slots.Select(s =>
                {
                    var mount = mounts.TryGetValue(s.SlotId, out var m) ? m : SpineMount.None;
                    if (!mountable.Contains(s.SlotId) || mount == s.Spine)
                        return s;
                    return s with { Spine = mount, Pinned = false, Held = false };
                }).ToList(),
            };
            Layout = ShipDesignLayout.Solve(this, slots, Layout);
            return Layout;
        }

        /// <summary>
        /// Sets the layout style (a house style or preset id; null or unknown is the default style) and lays the design out again. Ship
        /// designer 1224: the parts list takes the style's order (<see cref="ShipDesignLayout.OrderRowsByStyle"/>), unless the player
        /// pinned a part inside the hull; the list's order rules from then on.
        /// </summary>
        public ShipLayout SetLayoutStyle(string? styleId, ModDataStore? data)
        {
            LayoutStyleId = styleId;
            if (Layout == null || !Layout.Slots.Any(s => s.Pinned && s.Side == SlotSide.Inside))
                ShipDesignLayout.OrderRowsByStyle(this, data);
            return Relayout(data);
        }

        /// <summary>Checks the design's layout (made first if it has none) against its slots and style.</summary>
        public LayoutValidationResult ValidateLayout(ModDataStore? data)
        {
            var layout = GetOrCreateLayout(data);
            return new LayoutValidator().Validate(layout, ShipDesignLayout.SlotInputs(this, data), ShipDesignLayout.StyleFor(this));
        }

        /// <summary><see cref="ValidateLayout"/> as readable lines, errors first, slots named by their components.</summary>
        public List<string> LayoutProblems(ModDataStore? data)
            => ShipDesignLayout.Describe(ValidateLayout(data), ShipDesignLayout.SlotNames(this));

        [JsonConstructor]
        internal ShipDesign()
        {
        }

        public ShipDesign(FactionInfoDB faction, string name, List<(ComponentDesign design, int count)> components, (ArmorBlueprint armorType, float thickness) armor, string? id = null, bool station = false, float? armorTopBottom = null)
        {
            Station = station;
            if(id != null) UniqueID = id;
            _factionId = faction.OwningEntity.Id;
            Name = name;
            Components = components;
            Armor = armor;
            ArmorTopBottom = armorTopBottom;
            Recalculate(faction);
        }

        /// <summary>
        /// Recalculates all derived properties (costs, mass, crew, etc.) from the current Components and Armor.
        /// </summary>
        public void Recalculate(FactionInfoDB faction)
        {
            MassPerUnit = 0;
            CrewReq = 0;
            CreditCost = 0;
            VolumePerUnit = 0;
            ResourceCosts.Clear();
            MineralCosts.Clear();
            MaterialCosts.Clear();
            ComponentCosts.Clear();
            ShipInstanceCost.Clear();

            CrewBerths = ShipCrew.Berths(Components);
            OfficerSlots = ShipCrew.OfficerSlots(Components);
            NeedsCaptain = ShipCrew.NeedsCaptain(Components);
            CrewReq = ShipCrew.CrewRequired(Components);

            // A colony-only facility (a station's Zero-G Module or drydock) is no crate a factory makes: the yard builds it into the
            // hull, so its own materials, points and energy are the hull's.
            long siteBuiltPoints = 0;
            double siteBuiltEnergy = 0;
            foreach (var component in Components)
            {
                MassPerUnit += component.design.MassPerUnit * component.count;
                CreditCost += component.design.CreditCost * component.count;
                VolumePerUnit += component.design.VolumePerUnit * component.count;
                if (LocalConstructionJob.IsSiteOnly(component.design))
                {
                    foreach (var (id, amount) in component.design.ResourceCosts)
                        MaterialCosts[id] = MaterialCosts.GetValueOrDefault(id) + amount * component.count;
                    siteBuiltPoints += component.design.IndustryPointCosts * component.count;
                    siteBuiltEnergy += component.design.EnergyCost * component.count;
                    continue;
                }
                if (ComponentCosts.ContainsKey(component.design.UniqueID))
                {
                    ComponentCosts[component.design.UniqueID] = ComponentCosts[component.design.UniqueID] + component.count;
                }
                else
                {
                    ComponentCosts.Add(component.design.UniqueID, component.count);
                }

            }
            DamageProfileDB = new EntityDamageProfileDB(Components, Armor);
            var data = ShipDesignLayout.DataFor(faction);
            LayoutFaction = faction;
            // A parts list changed on its own (a station built onto) takes its hull with it.
            if (Hull != null && data != null && Pulsar4X.Ships.Hulls.HullAssembly.Of(this, data) == null)
                Hull = Pulsar4X.Ships.Hulls.HullEdits.Fitted(Hull, Components, data);
            RefreshLayout(data);
            // Overlap audit M3: the armour's mass and material follow the layout's skin, the hull the damage scene and the views use.
            ArmorMassKg = LayoutArmorMass(faction.Data.CargoGoods, data);
            MassPerUnit += (long)Math.Round(ArmorMassKg);
            if (Armor.type != null && ArmorMassKg > 0 && faction.Data.CargoGoods.GetAny(Armor.type.ResourceID) is { MassPerUnit: > 0 } armorResource)
                MaterialCosts[Armor.type.ResourceID] = MaterialCosts.GetValueOrDefault(Armor.type.ResourceID)
                                                       + (long)Math.Ceiling(ArmorMassKg / armorResource.MassPerUnit);
            // The structural supports follow the layout: their mass, and their material as a resource cost.
            SupportMassKg = ShipSupports.Of(this, Layout, faction.Data, data).Sum(s => s.MassKg);
            MassPerUnit += (long)Math.Round(SupportMassKg);
            var supportMaterial = ShipSupports.MaterialOf(this, faction.Data);
            if (supportMaterial != null && SupportMassKg > 0 && faction.Data.CargoGoods.GetAny(supportMaterial.ResourceID) is { MassPerUnit: > 0 } supportResource)
                MaterialCosts[supportMaterial.ResourceID] = MaterialCosts.GetValueOrDefault(supportMaterial.ResourceID)
                                                            + (long)Math.Ceiling(SupportMassKg / supportResource.MassPerUnit);
            if (Station)
            {
                MassPerUnit += (long)Math.Round(StructureMassKg);
                if (faction.Data.CargoGoods.GetAny(Stations.StructureMaterialId) is { MassPerUnit: > 0 } steel)
                    MaterialCosts[Stations.StructureMaterialId] = MaterialCosts.GetValueOrDefault(Stations.StructureMaterialId)
                                                                  + (long)Math.Ceiling(StructureMassKg / steel.MassPerUnit);
            }
            MineralCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            MaterialCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            ComponentCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            IndustryPointCosts = (long)(MassPerUnit * 0.1);
            EnergyCost = IndustryPointCosts * faction.Data.EnergyPerPoint(IndustryTypeID) + siteBuiltEnergy;
            IndustryPointCosts += siteBuiltPoints;
        }

        /// <summary>
        /// Recalculates derived properties and stores the design in the factionInfo.
        /// </summary>
        /// <param name="faction"></param>
        public void Initialise(FactionInfoDB faction)
        {
            Recalculate(faction);
            faction.ShipDesigns[UniqueID] = this;
            faction.IndustryDesigns[UniqueID] = this;
        }

        /// <summary>The armour mass, kg, as <see cref="Recalculate"/> last worked it out from the layout's skin (part of <see cref="MassPerUnit"/>).</summary>
        public double ArmorMassKg { get; private set; }

        /// <summary>
        /// Overlap audit M3: the armour's mass, kg: the area of the layout skin (the damage scene's hull body, <see cref="ShipScene.Hull"/>,
        /// shaped round the parts with the armour standoff and the hull moulding), each panel times its own thickness (the sides' or the
        /// top and bottom's, <see cref="ArmorFaces"/>), times the armour's density (<see cref="ArmorDensity"/>). 0 with no armour. Without the mod data (a remote client) the layout has no template shapes,
        /// so the skin is the one that client lays out.
        /// </summary>
        public double LayoutArmorMass(CargoDefinitionsLibrary cargoLibrary, ModDataStore? data)
        {
            if (IsUnarmoured)
                return 0;
            var scene = ShipSceneBuilder.BuildForDesign(this, data ?? new ModDataStore());
            if (scene?.Hull is not { Stations.Count: >= 2 } hull)
                return 0;
            var (sideM2, topBottomM2) = HullSkinAreaM2(hull);
            double volumeM3 = (sideM2 * Math.Max(0, Armor.thickness) + topBottomM2 * Math.Max(0, ArmorTopBottomMm)) / 1000.0;
            return volumeM3 * ArmorDensity(Armor.type, cargoLibrary, data);
        }

        /// <summary>
        /// The outside area of a hull body, m², split into its side panels and its top and bottom ones (<see cref="ArmorFaces"/>): the loft through its stations, each station its section
        /// (<see cref="HullSection"/>: the style's shape, and the lateral moulding), with an end cap where an end is not a point.
        /// The damage scene's hull, not the nose the map smooths for drawing (item 47 R3).
        /// </summary>
        public static (double SideM2, double TopBottomM2) HullSkinAreaM2(HullBody3D hull)
        {
            var stations = hull.Stations;
            if (stations.Count < 2)
                return (0, 0);
            int sides = HullSection.Sides(hull, DesignModel3D.Segments);
            var rings = new (double X, double Y, double Z)[stations.Count][];
            for (int i = 0; i < stations.Count; i++)
            {
                rings[i] = new (double X, double Y, double Z)[sides];
                for (int k = 0; k < sides; k++)
                {
                    var (y, z) = HullSection.Point(hull, i, 2 * Math.PI * k / sides);
                    rings[i][k] = (stations[i].XM, y, z);
                }
            }
            double side = 0, topBottom = 0;
            void Add((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c)
            {
                double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
                double vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                double area = Math.Sqrt(nx * nx + ny * ny + nz * nz) / 2;
                if (ArmorFaces.IsTopOrBottom(new Vec3d(nx, ny, nz)))
                    topBottom += area;
                else
                    side += area;
            }
            for (int i = 1; i < stations.Count; i++)
            {
                var p = rings[i - 1];
                var r = rings[i];
                for (int k = 0; k < sides; k++)
                {
                    int k1 = (k + 1) % sides;
                    Add(p[k], r[k1], r[k]);
                    Add(p[k], p[k1], r[k1]);
                }
            }
            void Cap(int i)
            {
                var st = stations[i];
                if (!(st.HalfWidthM > 1e-6 && st.HalfHeightM > 1e-6))
                    return;
                var centre = (st.XM, 0.0, 0.0);
                for (int k = 0; k < sides; k++)
                    Add(centre, rings[i][(k + 1) % sides], rings[i][k]);
            }
            Cap(0);
            Cap(stations.Count - 1);
            return (side, topBottom);
        }

        /// <summary>
        /// The density armour mass is charged at, kg/m³: the density of the armour's PartMat (its own <see cref="ArmorBlueprint.PartMatUniqueID"/>,
        /// else its resource's), which is the 3D model's armour density too; without the mod data (<paramref name="data"/> null, a remote
        /// client) or a PartMat, the resource's bulk density (mass per unit over volume per unit).
        /// </summary>
        public static double ArmorDensity(ArmorBlueprint armor, CargoDefinitionsLibrary cargoLibrary, ModDataStore? data)
        {
            if (data != null && MaterialTable.PartMatOf(data, armor) is { Density: > 0 } partMat)
                return partMat.Density;
            var resource = cargoLibrary.GetAny(armor.ResourceID);
            return resource.MassPerUnit / resource.VolumePerUnit;
        }

        /// <summary>
        /// Note: this itterates through the design list, so it's not particuarly efficent for per frame use.
        /// </summary>
        /// <param name="components">out list of components that have the given attribute</param>
        /// <typeparam name="T">attribute type</typeparam>
        /// <returns>true if design has componenst with this attribute</returns>
        public bool TryGetComponentsByAttribute<T>(out List<(ComponentDesign design, int count)> components)
            where T : IComponentDesignAttribute
        {
            bool hasComponents = false;
             components = new ();
            foreach (var component in Components)
            {
                if (component.design.HasAttribute<T>())
                {
                    hasComponents = true;
                    components.Add(component);
                }
            }
            return hasComponents;
        }

        /// <summary>
        /// Returns a dictionary of component designs by attribute type.
        /// Note that there will be doubleups of components where a component has multiple attributes.
        /// </summary>
        /// <returns></returns>
        public Dictionary<Type, List<(ComponentDesign design, int count)>> GetComponentsByAttribute()
        {
            Dictionary<Type, List<(ComponentDesign design, int count)>> dict = new();
            foreach (var component in Components)
            {
                foreach (var kvp in component.design.AttributesByType)
                {
                    if (!dict.ContainsKey(kvp.Key))
                        dict.Add(kvp.Key, new List<(ComponentDesign design, int count)>());
                    dict[kvp.Key].Add(component);
                }
            }
            return dict;
        }


        public void GetObjectData(SerializationInfo info, StreamingContext context)
        {
            info.AddValue(nameof(UniqueID), UniqueID);
            info.AddValue(nameof(Name), Name);
            info.AddValue(nameof(_factionId), _factionId);
            info.AddValue(nameof(Armor), Armor);
            info.AddValue(nameof(ArmorTopBottom), ArmorTopBottom);
            info.AddValue(nameof(Components), Components);
            info.AddValue(nameof(Tanker), Tanker);
            info.AddValue(nameof(Station), Station);
        }

        /// <summary>
        /// creates a clone of this object
        /// </summary>
        /// <returns></returns>
        public ShipDesign Clone(FactionInfoDB faction)
        {
            var components = new List<(ComponentDesign design, int count)>(Components);
            var armor = Armor;
            var newDesign = new ShipDesign(faction, Name, components, armor, station: Station, armorTopBottom: ArmorTopBottom)
            {
                Tanker = Tanker,
                IsObsolete = IsObsolete,
                // Same components, so the same slot ids: the layout carries over.
                Layout = Layout,
                LayoutStyleId = LayoutStyleId,
                LayoutStyleOverrides = LayoutStyleOverrides,
                HullDiameterM = HullDiameterM,
                SupportMaterialId = SupportMaterialId,
                Livery = Livery,
                Hull = Hull,
            };

            return newDesign;

        }
    }
}
