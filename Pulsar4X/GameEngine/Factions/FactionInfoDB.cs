using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.Serialization;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Interfaces;
using Pulsar4X.Events;
using Pulsar4X.Datablobs;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions
{
    public class FactionInfoDB : BaseDataBlob
    {
        public string Abbreviation { get; internal set; } = "";

        /// <summary>
        /// The unique index (0-31) for this faction used in Masked&lt;T&gt; bit masks.
        /// Use FactionMask property to get the actual bit mask value.
        /// </summary>
        public int FactionMaskIndex { get; internal set; } = -1;

        /// <summary>
        /// The bit mask for this faction, computed from FactionMaskIndex.
        /// Use this value with Masked&lt;T&gt;.For() to retrieve faction-visible data.
        /// </summary>
        [JsonIgnore]
        public int FactionMask => FactionMaskIndex >= 0 ? 1 << FactionMaskIndex : 0;

        public Ledger Money { get; internal set; } = new ();

        public FactionDataStore Data { get; internal set; } = new FactionDataStore();

        public List<Entity> Species { get; internal set; } = new ();


        public List<string> KnownSystems { get; internal set; } = new ();

        /// <summary>
        /// Generated systems our ships entered for the first time and the player has not yet named or waved through, oldest
        /// first. The client offers one naming prompt at a time from the front (<see cref="Pulsar4X.Galaxy.SystemNames"/>).
        /// </summary>
        public List<string> SystemsToName { get; internal set; } = new ();

        [JsonIgnore]
        public ReadOnlyDictionary<string, List<Entity>> KnownJumpPoints => new (InternalKnownJumpPoints);
        [JsonProperty]
        internal Dictionary<string, List<Entity>> InternalKnownJumpPoints = new ();

        /// <summary>
        /// Record a jump point the faction has actually found. Unknown points stay out of the dictionary.
        /// </summary>
        internal void RememberJumpPoint(Entity jumpPoint)
        {
            if (jumpPoint?.Manager == null)
                return;

            string systemId = jumpPoint.Manager.ManagerID;
            if (!InternalKnownJumpPoints.TryGetValue(systemId, out var list))
            {
                list = new List<Entity>();
                InternalKnownJumpPoints[systemId] = list;
            }

            if (!list.Contains(jumpPoint))
                list.Add(jumpPoint);
        }


        public List<Entity> KnownFactions { get; internal set; } = new ();

        /// <summary>
        /// This faction's stance toward another faction, keyed by that faction's entity id.
        /// A missing key means <see cref="FactionStance.Hostile"/>.
        /// </summary>
        public Dictionary<int, FactionStance> Stances { get; internal set; } = new ();

        /// <summary>
        /// Grants this faction has given, keyed by the receiver's entity id.
        /// A missing key means nothing is granted. <see cref="FactionGrants.None"/> is a stored "no".
        /// </summary>
        public Dictionary<int, FactionGrants> Grants { get; internal set; } = new ();


        [PublicAPI]
        public List<Entity> Colonies { get; internal set; } = new ();

        /// <summary>True once this faction has owned at least one colony; factions that never held a colony are never eliminated for having none.</summary>
        [JsonProperty]
        public bool HasHeldColony { get; internal set; }

        /// <summary>True while an NPC faction has no colonies left but still has captured colonies under occupation that could rise up.</summary>
        [JsonProperty]
        public bool IsDormant { get; internal set; }

        /// <summary>
        /// True for a computer-run faction. It hires from its colonies' candidate pools on each refresh.
        /// A player faction never auto-hires.
        /// </summary>
        public bool AutoHires { get; internal set; }

        /// <summary>The last day crew wages were paid (crew plan phase 5); null before the first payday.</summary>
        public DateTime? LastCrewPayday { get; internal set; }

        /// <summary>The last day the obsolete-design sweep ran for this faction (<see cref="Pulsar4X.Industry.ObsoleteDesigns.DailySweep"/>); null before the first.</summary>
        public DateTime? LastObsoleteSweep { get; internal set; }

        /// <summary>
        /// Monthly billing: the first day of the game month the accrued wages and research below belong to.
        /// Null before anything has accrued (and in saves from before monthly billing, which start fresh).
        /// On the first run in a later month the accrual is billed (one Wages and one Research line) and reset.
        /// </summary>
        public DateTime? AccrualMonth { get; internal set; }

        /// <summary>Crew wages owed for <see cref="AccrualMonth"/>, accrued daily and not yet billed, cr.</summary>
        public decimal AccruedWages { get; internal set; }

        /// <summary>Crew-days behind <see cref="AccruedWages"/> (crew on payroll summed over the accrued days).</summary>
        public long AccruedWageCrewDays { get; internal set; }

        /// <summary>Days of wages behind <see cref="AccruedWages"/>.</summary>
        public int AccruedWageDays { get; internal set; }

        /// <summary>Research lab running costs owed for <see cref="AccrualMonth"/>, accrued daily and not yet billed, cr.</summary>
        public decimal AccruedResearch { get; internal set; }

        /// <summary>Lab-days behind <see cref="AccruedResearch"/> (one per lab per day it researched).</summary>
        public int AccruedLabDays { get; internal set; }

        /// <summary>Everything accrued this month and not yet billed, cr.</summary>
        [JsonIgnore]
        public decimal AccruedOwed => AccruedWages + AccruedResearch + AccruedStaffWages + AccruedArmyWages;

        /// <summary>Multi-faction phase 6: an NPC with its own economy (the Earth blocs): pays crew and staff wages,
        /// collects tax, and stops bidding below three months of running costs. Other NPCs (Luna, Ceres) are exempt.</summary>
        [JsonProperty]
        public bool NpcEconomy { get; internal set; }

        /// <summary>
        /// With <see cref="NpcEconomy"/>: tax per resident per month, in place of the game's <c>BlocTaxPerPersonPerMonth</c>
        /// (<see cref="FactionSpending.TaxPerPersonPerMonth"/>). Null: the game's. Set from the colony data (Luna Concord's levy).
        /// </summary>
        [JsonProperty]
        public decimal? TaxPerPersonPerMonth { get; internal set; }

        /// <summary>Multi-faction phase 9: the sponsor bloc of a runtime NPC company; 0 if this faction was not chartered at runtime.</summary>
        [JsonProperty]
        public int SponsorFactionId { get; internal set; }

        /// <summary>Multi-faction phase 9: the good a runtime NPC company was chartered to supply.</summary>
        [JsonProperty]
        public string? SpawnedGood { get; internal set; }

        /// <summary>Multi-faction phase 6: staff wages owed for <see cref="AccrualMonth"/> (own staff and commuters), cr.</summary>
        [JsonProperty]
        public decimal AccruedStaffWages { get; internal set; }

        /// <summary>Staff-days behind <see cref="AccruedStaffWages"/>.</summary>
        [JsonProperty]
        public long AccruedStaffDays { get; internal set; }

        /// <summary>The part of <see cref="AccruedStaffWages"/> owed to each bloc for its commuters, by bloc faction id.</summary>
        [JsonProperty]
        public Dictionary<int, decimal> AccruedCommuterWages { get; internal set; } = new();

        /// <summary>Standing army wages owed for <see cref="AccrualMonth"/>, cr.</summary>
        [JsonProperty]
        public decimal AccruedArmyWages { get; internal set; }

        /// <summary>Soldier-days behind <see cref="AccruedArmyWages"/>.</summary>
        [JsonProperty]
        public long AccruedArmySoldierDays { get; internal set; }

        /// <summary>Pending 1s game-time Hostile reciprocations keyed by aggressor faction id -> dueAt.</summary>
        [JsonProperty]
        public Dictionary<int, DateTime> PendingHostileReactions { get; internal set; } = new();

        /// <summary>Next scheduled lightweight NPC ground-combat AI check for this faction.</summary>
        [JsonProperty]
        public DateTime? NextGroundAiCheck { get; internal set; }

        /// <summary>Last time the NPC ground-combat AI ran for this faction.</summary>
        [JsonProperty]
        public DateTime? LastGroundAiCheck { get; internal set; }

        /// <summary>The bodies where the NPC ground-combat AI is outmatched and stays at home, by entity id, and until when at least.</summary>
        [JsonProperty]
        public Dictionary<int, DateTime> OutmatchedUntil { get; internal set; } = new();

        public SafeList<Entity> Commanders { get; internal set; } = new ();

        public Dictionary<string, ShipDesign> ShipDesigns = new ();

        public Dictionary<string, OrdnanceDesign> MissileDesigns = new ();

        /// <summary>
        /// The faction's house layout styles, saved from the Ship Designer: a design names one by <see cref="ShipDesign.LayoutStyleId"/>.
        /// Ids never clash with a <see cref="Pulsar4X.Ships.Layout.LayoutStylePresets"/> preset or the default style.
        /// </summary>
        public List<Pulsar4X.Ships.Layout.LayoutStyle> LayoutStyles { get; internal set; } = new ();

        /// <summary>
        /// The faction's auto-naming rules for component and ship designs, set from the designers' name rule popups
        /// (<see cref="Pulsar4X.Api.SaveNamingRuleCommand"/>).
        /// </summary>
        public Pulsar4X.Naming.NamingRules NamingRules { get; internal set; } = new ();

        /// <summary>
        /// The livery the player chose for the faction's ships (<see cref="Pulsar4X.Api.SetFactionLiveryCommand"/>). Null, as in saves
        /// from before it: the one the faction's id gives it.
        /// </summary>
        [JsonProperty]
        public Pulsar4X.Api.ShipLiverySpec? ShipLivery { get; internal set; }

        /// <summary>Attached user-space faction profile and any saved designs waiting on tech/component prerequisites.</summary>
        [JsonProperty]
        public FactionProfileState? ProfileState { get; internal set; }

        /// <summary>
        /// This includes non researched and not constructible designs.
        /// Does Not Include Refined Materials
        /// </summary>
        [JsonIgnore]
        public ReadOnlyDictionary<string, ComponentDesign> ComponentDesigns => new (InternalComponentDesigns);
        [JsonProperty]
        internal Dictionary<string, ComponentDesign> InternalComponentDesigns = new ();


        /// <summary>
        /// this shoudl only be designs we can construct.
        /// Does Include Refined Materials.
        /// </summary>
        public Dictionary<string, IConstructableDesign> IndustryDesigns = new ();




        /// <summary>
        /// stores sensor contacts for the entire faction, when a contact is created it gets added here.
        /// A re-acquired entity's new contact replaces the old one. A contact on a destroyed entity is forgotten after
        /// <see cref="Pulsar4X.Engine.DataRetentionSettings.ForgetDestroyedContactDays"/> (<see cref="SensorContactRetention"/>).
        /// </summary>
        [JsonProperty]
        internal Dictionary<int, SensorContact> SensorContacts = new ();

        /// <summary>
        /// The contacts the player tracks, by entity id (<see cref="ContactTracking"/>). A track outlives its contact and its ghost,
        /// so a ship found again is still tracked.
        /// </summary>
        [JsonProperty]
        internal Dictionary<int, ContactTrack> TrackedContacts = new ();

        /// <summary>Where hostile ships were seen, and what they shot with (<see cref="GameEngine.Engine.Orders.CombatIntel"/>).</summary>
        [JsonProperty]
        public GameEngine.Engine.Orders.MemoryBook Intel { get; internal set; } = new();

        /// <summary>The game day <see cref="SensorContactRetention.ForgetDestroyed"/> last ran. Not saved: after a load it runs again.</summary>
        [JsonIgnore]
        internal DateTime LastContactForgetDay;

        public Dictionary<EventType, bool> HaltsOnEvent { get; } = new ();

        [JsonProperty]
        private Dictionary<Entity, uint> FactionAccessRoles { get; set; } = new ();
        internal ReadOnlyDictionary<Entity, AccessRole> AccessRoles => new (FactionAccessRoles.ToDictionary(kvp => kvp.Key, kvp => (AccessRole)kvp.Value));

        public IEventLog EventLog { get; internal set; }

        public FactionInfoDB()
        {
            var componentDesigns = new Dictionary<string, ComponentDesign>();
            var shipClasses = new Dictionary<string, ShipDesign>();
            SetIndustryDesigns(componentDesigns, shipClasses);
            HaltsOnEvent.Add(EventType.OrdersHalt, true);
        }

        public FactionInfoDB(
            FactionDataStore factionDataStore,
            List<Entity> species,
            List<string> knownSystems,
            List<Entity> colonies,
            Dictionary<string, ComponentDesign> componentDesigns,
            Dictionary<string, ShipDesign> shipClasses)
        {
            Data = factionDataStore;
            Species = species;
            KnownSystems = knownSystems;
            Colonies = colonies;
            InternalComponentDesigns = componentDesigns;
            ShipDesigns = shipClasses;
            KnownFactions = new List<Entity>();
            SetIndustryDesigns(componentDesigns, shipClasses);
            HaltsOnEvent.Add(EventType.OrdersHalt, true);
        }


        public FactionInfoDB(FactionInfoDB factionDB)
        {
            Data = factionDB.Data;
            Species = new List<Entity>(factionDB.Species);
            KnownSystems = new List<string>(factionDB.KnownSystems);
            SystemsToName = new List<string>(factionDB.SystemsToName);
            KnownFactions = new List<Entity>(factionDB.KnownFactions);
            Stances = new Dictionary<int, FactionStance>(factionDB.Stances ?? new Dictionary<int, FactionStance>());
            Grants = new Dictionary<int, FactionGrants>(factionDB.Grants ?? new Dictionary<int, FactionGrants>());
            Colonies = new List<Entity>(factionDB.Colonies);
            AutoHires = factionDB.AutoHires;
            LastCrewPayday = factionDB.LastCrewPayday;
            LastObsoleteSweep = factionDB.LastObsoleteSweep;
            AccrualMonth = factionDB.AccrualMonth;
            AccruedWages = factionDB.AccruedWages;
            AccruedWageCrewDays = factionDB.AccruedWageCrewDays;
            AccruedWageDays = factionDB.AccruedWageDays;
            AccruedResearch = factionDB.AccruedResearch;
            AccruedLabDays = factionDB.AccruedLabDays;
            NpcEconomy = factionDB.NpcEconomy;
            TaxPerPersonPerMonth = factionDB.TaxPerPersonPerMonth;
            SponsorFactionId = factionDB.SponsorFactionId;
            SpawnedGood = factionDB.SpawnedGood;
            AccruedStaffWages = factionDB.AccruedStaffWages;
            AccruedStaffDays = factionDB.AccruedStaffDays;
            AccruedCommuterWages = new Dictionary<int, decimal>(factionDB.AccruedCommuterWages ?? new Dictionary<int, decimal>());
            AccruedArmyWages = factionDB.AccruedArmyWages;
            AccruedArmySoldierDays = factionDB.AccruedArmySoldierDays;
            PendingHostileReactions = new Dictionary<int, DateTime>(factionDB.PendingHostileReactions ?? new Dictionary<int, DateTime>());
            NextGroundAiCheck = factionDB.NextGroundAiCheck;
            LastGroundAiCheck = factionDB.LastGroundAiCheck;
            OutmatchedUntil = new Dictionary<int, DateTime>(factionDB.OutmatchedUntil);
            InternalKnownJumpPoints = new Dictionary<string, List<Entity>>(factionDB.KnownJumpPoints);

            ShipDesigns = new Dictionary<string, ShipDesign>(factionDB.ShipDesigns);
            LayoutStyles = new List<Pulsar4X.Ships.Layout.LayoutStyle>(factionDB.LayoutStyles);
            NamingRules = (factionDB.NamingRules ?? new Pulsar4X.Naming.NamingRules()).Clone();
            ShipLivery = factionDB.ShipLivery;
            ProfileState = factionDB.ProfileState?.Clone();
            Intel = factionDB.Intel.Clone();
            InternalComponentDesigns = new Dictionary<string, ComponentDesign>(factionDB.ComponentDesigns);
            IndustryDesigns = new Dictionary<string, IConstructableDesign>(factionDB.IndustryDesigns);
            HaltsOnEvent.Add(EventType.OrdersHalt, true);

        }

        public override object Clone()
        {
            return new FactionInfoDB(this);
        }

        /// <summary>After a load, points each design back at this faction so it finds the house layout styles.</summary>
        [OnDeserialized]
        private void LinkDesignsToFaction(StreamingContext context)
        {
            foreach (var design in ShipDesigns.Values)
                design.LayoutFaction = this;
        }

        void SetIndustryDesigns(
            Dictionary<string, ComponentDesign> componentDesigns,
            Dictionary<string, ShipDesign> shipClasses)
        {
            foreach (var mat in Data.CargoGoods.GetMaterialsList())
            {
                IndustryDesigns[mat.UniqueID] = mat;
            }
            foreach (var design in componentDesigns)
            {
                IndustryDesigns[design.Key] = design.Value;
            }
            foreach (var design in shipClasses)
            {
                IndustryDesigns[design.Key] = design.Value;
            }
        }
    }
}