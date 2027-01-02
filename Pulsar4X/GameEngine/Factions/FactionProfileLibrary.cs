using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Naming;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions
{
    /// <summary>
    /// Save-serializable state of a faction's attached user-space profile and any saved designs still waiting
    /// on prerequisite technologies or component designs to unlock.
    /// </summary>
    public sealed class FactionProfileState
    {
        public const string ProfileDefaultLayoutStyleId = "house-profile-default";

        public string? ProfileName { get; set; }
        public string? ProfileFolder { get; set; }
        public bool LibraryEnabled { get; set; } = true;

        public List<SavedComponentDesign> PendingComponents { get; set; } = new();
        public List<SavedOrdnanceDesign> PendingOrdnance { get; set; } = new();
        public List<SavedShipDesign> PendingShips { get; set; } = new();
        public List<SavedGroundKitDesign> PendingGroundKit { get; set; } = new();
        public List<SavedGroundDesign> PendingGroundDesigns { get; set; } = new();
        public List<SavedGroundGroup> PendingGroundGroups { get; set; } = new();
        public List<SavedGroundFormation> PendingGroundFormations { get; set; } = new();

        /// <summary>Runtime path to the user-space Profiles directory (not saved in game files).</summary>
        [JsonIgnore]
        internal string? ProfilesRootPath { get; set; }

        [JsonIgnore]
        public int PendingCount =>
            (PendingComponents?.Count ?? 0)
            + (PendingOrdnance?.Count ?? 0)
            + (PendingShips?.Count ?? 0)
            + (PendingGroundKit?.Count ?? 0)
            + (PendingGroundDesigns?.Count ?? 0)
            + (PendingGroundGroups?.Count ?? 0)
            + (PendingGroundFormations?.Count ?? 0);

        public FactionProfileState Clone() => new()
        {
            ProfileName = ProfileName,
            ProfileFolder = ProfileFolder,
            LibraryEnabled = LibraryEnabled,
            ProfilesRootPath = ProfilesRootPath,
            PendingComponents = new List<SavedComponentDesign>(PendingComponents ?? new()),
            PendingOrdnance = new List<SavedOrdnanceDesign>(PendingOrdnance ?? new()),
            PendingShips = new List<SavedShipDesign>(PendingShips ?? new()),
            PendingGroundKit = new List<SavedGroundKitDesign>(PendingGroundKit ?? new()),
            PendingGroundDesigns = new List<SavedGroundDesign>(PendingGroundDesigns ?? new()),
            PendingGroundGroups = new List<SavedGroundGroup>(PendingGroundGroups ?? new()),
            PendingGroundFormations = new List<SavedGroundFormation>(PendingGroundFormations ?? new()),
        };
    }

    /// <summary>
    /// Engine coordinator for user-space faction profiles: applies livery and ship design rules at game start,
    /// holds pending saved designs until prerequisite techs/components are researched, and auto-saves newly created
    /// or edited designs back to the user's profile folder by name.
    /// </summary>
    public static class FactionProfileLibrary
    {
        /// <summary>
        /// Attaches a user-space profile to <paramref name="faction"/>, applies its livery, ship layout rules,
        /// and naming rules, and (when enabled) loads its saved designs into the pending queue and unlocks any
        /// whose prerequisites are already met.
        /// </summary>
        public static bool AttachAndApply(
            Game game,
            Entity faction,
            string profilesRoot,
            string profileFolder,
            bool? libraryEnabledOverride = null)
        {
            if (game == null || faction == null || string.IsNullOrWhiteSpace(profilesRoot) || string.IsNullOrWhiteSpace(profileFolder))
                return false;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return false;

            var profile = FactionProfileStore.Load(profilesRoot, profileFolder);
            if (profile == null)
                return false;

            ApplyProfileSettings(info, profile);

            bool enabled = libraryEnabledOverride ?? profile.LibraryEnabled;
            info.ProfileState = new FactionProfileState
            {
                ProfileName = string.IsNullOrWhiteSpace(profile.Name) ? profileFolder : profile.Name,
                ProfileFolder = profileFolder,
                LibraryEnabled = enabled,
                ProfilesRootPath = profilesRoot,
                PendingComponents = new List<SavedComponentDesign>(profile.ComponentDesigns),
                PendingOrdnance = new List<SavedOrdnanceDesign>(profile.OrdnanceDesigns),
                PendingShips = new List<SavedShipDesign>(profile.ShipDesigns),
                PendingGroundKit = new List<SavedGroundKitDesign>(profile.GroundKitDesigns),
                PendingGroundDesigns = new List<SavedGroundDesign>(profile.GroundDesigns),
                PendingGroundGroups = new List<SavedGroundGroup>(profile.GroundGroups),
                PendingGroundFormations = new List<SavedGroundFormation>(profile.GroundFormations),
            };

            if (enabled)
                EvaluateUnlocks(game, faction);

            return true;
        }

        /// <summary>Binds the runtime Profiles root directory on all factions in a loaded save so auto-save works after reload.</summary>
        public static void BindProfilesRoot(Game game, string? profilesRoot)
        {
            if (game == null || string.IsNullOrWhiteSpace(profilesRoot))
                return;
            foreach (var faction in game.Factions.Values)
            {
                if (faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.ProfileState != null)
                    info.ProfileState.ProfilesRootPath = profilesRoot;
            }
        }

        /// <summary>Applies livery, ship layout styles/rules, and naming rules from <paramref name="profile"/> onto <paramref name="info"/>.</summary>
        public static void ApplyProfileSettings(FactionInfoDB info, FactionProfileData profile)
        {
            if (profile.ShipLivery != null && !profile.ShipLivery.IsEmpty() && profile.ShipLivery.Problems().Count == 0)
                info.ShipLivery = profile.ShipLivery;

            if (profile.DefaultShipLayoutRules != null)
            {
                var defaultStyle = LayoutStyleRules.FromRules(
                    profile.DefaultShipLayoutRules,
                    FactionProfileState.ProfileDefaultLayoutStyleId,
                    string.IsNullOrWhiteSpace(profile.Name) ? "Profile Default" : $"{profile.Name} Default",
                    LayoutStyleScope.Faction,
                    out _);
                if (defaultStyle != null && !defaultStyle.IsEmpty && LayoutStyle.Resolve(defaultStyle).Problems().Count == 0)
                    UpsertLayoutStyle(info.LayoutStyles, defaultStyle);
            }

            foreach (var savedStyle in profile.LayoutStyles)
            {
                if (string.IsNullOrWhiteSpace(savedStyle.StyleId) || string.IsNullOrWhiteSpace(savedStyle.Name) || savedStyle.Rules == null)
                    continue;
                if (savedStyle.StyleId == ResolvedLayoutStyle.Defaults.Id
                    || LayoutStylePresets.All.Any(p => p.Id == savedStyle.StyleId))
                    continue;
                var parsed = LayoutStyleRules.FromRules(savedStyle.Rules, savedStyle.StyleId, savedStyle.Name, LayoutStyleScope.Faction, out _);
                if (parsed != null && LayoutStyle.Resolve(parsed).Problems().Count == 0)
                    UpsertLayoutStyle(info.LayoutStyles, parsed);
            }

            if (profile.NamingRules != null)
            {
                if (!string.IsNullOrWhiteSpace(profile.NamingRules.ComponentDefault))
                    info.NamingRules.ComponentRule = profile.NamingRules.ComponentDefault;
                if (!string.IsNullOrWhiteSpace(profile.NamingRules.Ship))
                    info.NamingRules.ShipRule = profile.NamingRules.Ship;
                if (profile.NamingRules.ComponentTemplates != null)
                {
                    foreach (var (templateId, pattern) in profile.NamingRules.ComponentTemplates)
                    {
                        if (!string.IsNullOrWhiteSpace(templateId) && !string.IsNullOrWhiteSpace(pattern))
                            info.NamingRules.TemplateRules[templateId] = pattern;
                    }
                }
            }
        }

        private static void UpsertLayoutStyle(List<LayoutStyle> styles, LayoutStyle style)
        {
            int idx = styles.FindIndex(s => string.Equals(s.Id, style.Id, StringComparison.Ordinal));
            if (idx >= 0)
                styles[idx] = style;
            else
                styles.Add(style);
        }

        /// <summary>Turns the attached profile's design library on or off for <paramref name="faction"/>.</summary>
        public static bool SetLibraryEnabled(Game game, Entity faction, bool enabled)
        {
            if (game == null || faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.ProfileState == null)
                return false;

            info.ProfileState.LibraryEnabled = enabled;

            if (!string.IsNullOrWhiteSpace(info.ProfileState.ProfilesRootPath) && !string.IsNullOrWhiteSpace(info.ProfileState.ProfileFolder))
            {
                var disk = FactionProfileStore.Load(info.ProfileState.ProfilesRootPath, info.ProfileState.ProfileFolder);
                if (disk != null)
                {
                    disk.LibraryEnabled = enabled;
                    FactionProfileStore.Save(info.ProfileState.ProfilesRootPath, disk, info.ProfileState.ProfileFolder);
                }
            }

            if (enabled)
                EvaluateUnlocks(game, faction);

            return true;
        }

        /// <summary>
        /// Checks all pending profile designs for <paramref name="faction"/> and unlocks every entry whose
        /// prerequisite techs or component designs are now satisfied. Component designs are registered as
        /// ready-to-research (not auto-researched); ships, ordnance, and ground designs appear once their
        /// components are available.
        /// </summary>
        public static int EvaluateUnlocks(Game game, Entity faction)
        {
            if (game == null || faction == null)
                return 0;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.ProfileState is not { LibraryEnabled: true } state)
                return 0;
            if (!faction.TryGetDataBlob<FactionTechDB>(out var techDb))
                return 0;

            int totalUnlocked = 0;
            int unlockedThisPass;
            do
            {
                unlockedThisPass = 0;
                unlockedThisPass += UnlockPendingComponents(faction, info, techDb, state);
                unlockedThisPass += UnlockPendingOrdnance(info, state);
                unlockedThisPass += UnlockPendingShips(info, state);
                unlockedThisPass += UnlockPendingGroundKit(game, faction, state);
                unlockedThisPass += UnlockPendingGroundDesigns(game, faction, state);
                unlockedThisPass += UnlockPendingGroundGroups(game, faction, state);
                unlockedThisPass += UnlockPendingGroundFormations(game, faction, state);
                totalUnlocked += unlockedThisPass;
            } while (unlockedThisPass > 0);

            return totalUnlocked;
        }

        /// <summary>Convenience overload for callers that only have a faction id.</summary>
        public static int EvaluateUnlocks(Game? game, int factionId)
        {
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction))
                return 0;
            return EvaluateUnlocks(game, faction);
        }

        // ---- Pending unlock evaluators -----------------------------------------------------------------------------------

        private static int UnlockPendingComponents(Entity faction, FactionInfoDB info, FactionTechDB techDb, FactionProfileState state)
        {
            if (state.PendingComponents == null || state.PendingComponents.Count == 0)
                return 0;

            int unlocked = 0;
            for (int i = state.PendingComponents.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingComponents[i];
                if (string.IsNullOrWhiteSpace(saved.Name) || string.IsNullOrWhiteSpace(saved.TemplateId))
                {
                    state.PendingComponents.RemoveAt(i);
                    continue;
                }

                // Already present on the faction by name: drop from pending.
                if (info.ComponentDesigns.Values.Any(c => string.Equals(c.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingComponents.RemoveAt(i);
                    continue;
                }

                if (!info.Data.ComponentTemplates.TryGetValue(saved.TemplateId, out var template))
                    continue;

                if (!TryBuildUnlockedComponentDesigner(info.Data, techDb, template, saved, out var designer) || designer == null)
                    continue;

                try
                {
                    designer.Name = saved.Name;
                    // Never auto-research: ComponentDesigner.CreateDesign registers the design's tech-<id>
                    // research project and keeps the component locked until researched.
                    designer.CreateDesign(faction);
                    state.PendingComponents.RemoveAt(i);
                    unlocked++;
                }
                catch
                {
                    // Prerequisites or mod data mismatch: keep pending rather than crashing.
                }
            }

            return unlocked;
        }

        private static bool TryBuildUnlockedComponentDesigner(
            FactionDataStore data,
            FactionTechDB techDb,
            ComponentTemplateBlueprint template,
            SavedComponentDesign saved,
            out ComponentDesigner? designer)
        {
            designer = null;
            try
            {
                var candidate = new ComponentDesigner(template, data, techDb);
                var inputs = saved.Inputs ?? new List<DesignerInput>();

                // Replay inputs in order, checking that each tech-bounded slider or selection is currently unlocked.
                foreach (var input in inputs)
                {
                    if (!candidate.TryGetProperty(input.PropertyName, out var prop))
                        continue;

                    if (input.NumericValue is { } num)
                    {
                        if (prop.GuiHint is GuiHint.GuiSelectionMaxMin or GuiHint.GuiSelectionMaxMinInt or GuiHint.GuiSelectionMinMaxRange)
                        {
                            prop.SetMin();
                            prop.SetMax();
                            if (num > prop.MaxValue + 1e-6 || num < prop.MinValue - 1e-6)
                                return false;
                        }
                        prop.SetValueFromInput(num);
                    }
                    else if (!string.IsNullOrEmpty(input.StringValue))
                    {
                        if (prop.GuiHint == GuiHint.GuiTechSelectionList)
                        {
                            if (prop.GuidDictionary != null && !prop.GuidDictionary.ContainsKey(input.StringValue))
                                return false;
                        }
                        else if (prop.GuiHint == GuiHint.GuiTextSelectionFormula)
                        {
                            if (prop.GuidDictionary != null && prop.GuidDictionary.ContainsKey(input.StringValue))
                                prop.SetValueFromDictionaryExpression(input.StringValue);
                            else
                                prop.SetValueFromString(input.StringValue);
                            continue;
                        }
                        else if (prop.GuiHint == GuiHint.GuiEnumSelectionList)
                        {
                            if (prop.EnumType != null && Enum.TryParse(prop.EnumType, input.StringValue, out var enumVal))
                                prop.SetValueFromInput(Convert.ToInt32(enumVal));
                            continue;
                        }
                        prop.SetValueFromString(input.StringValue);
                    }
                }

                GameEngine.People.OfficerSeatsAtb.CloseGaps(candidate);
                candidate.EvalAll();
                if (candidate.RangeGapProblem() != null || Pulsar4X.Energy.SolarPanelInputs.Problem(candidate) != null)
                    return false;

                designer = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static ComponentDesign? ResolveResearchedComponent(FactionInfoDB info, SavedNamedComponentCount entry)
        {
            if (entry == null)
                return null;

            // Match by name first (name-based identity across campaigns), only among researched/constructable designs.
            if (!string.IsNullOrWhiteSpace(entry.ComponentName))
            {
                foreach (var constructable in info.IndustryDesigns.Values)
                {
                    if (constructable is ComponentDesign { IsDeleted: false } cd
                        && string.Equals(cd.Name, entry.ComponentName, StringComparison.OrdinalIgnoreCase))
                        return cd;
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.FallbackId)
                && info.IndustryDesigns.TryGetValue(entry.FallbackId, out var byId)
                && byId is ComponentDesign { IsDeleted: false } fallbackCd)
                return fallbackCd;

            return null;
        }

        private static int UnlockPendingOrdnance(FactionInfoDB info, FactionProfileState state)
        {
            if (state.PendingOrdnance == null || state.PendingOrdnance.Count == 0)
                return 0;

            int unlocked = 0;
            for (int i = state.PendingOrdnance.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingOrdnance[i];
                if (string.IsNullOrWhiteSpace(saved.Name))
                {
                    state.PendingOrdnance.RemoveAt(i);
                    continue;
                }

                if (info.MissileDesigns.Values.Any(m => string.Equals(m.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingOrdnance.RemoveAt(i);
                    continue;
                }

                (ArmorBlueprint type, float thickness)? armorTuple = null;
                if (!string.IsNullOrWhiteSpace(saved.ArmorId))
                {
                    if (!info.Data.Armor.TryGetValue(saved.ArmorId, out var armor))
                        continue;
                    armorTuple = (armor, saved.ArmorThickness);
                }

                var resolved = new List<(ComponentDesign design, int count)>();
                bool allReady = true;
                foreach (var entry in saved.Components ?? new List<SavedNamedComponentCount>())
                {
                    var comp = ResolveResearchedComponent(info, entry);
                    if (comp == null || entry.Count <= 0)
                    {
                        allReady = false;
                        break;
                    }
                    resolved.Add((comp, entry.Count));
                }

                if (!allReady)
                    continue;

                try
                {
                    _ = new OrdnanceDesign(info, saved.Name, saved.FuelAmountKg, resolved, armor: armorTuple);
                    state.PendingOrdnance.RemoveAt(i);
                    unlocked++;
                }
                catch
                {
                    // Keep pending if ordnance construction fails.
                }
            }

            return unlocked;
        }

        private static int UnlockPendingShips(FactionInfoDB info, FactionProfileState state)
        {
            if (state.PendingShips == null || state.PendingShips.Count == 0)
                return 0;

            int unlocked = 0;
            for (int i = state.PendingShips.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingShips[i];
                if (string.IsNullOrWhiteSpace(saved.Name))
                {
                    state.PendingShips.RemoveAt(i);
                    continue;
                }

                if (info.ShipDesigns.Values.Any(s => string.Equals(s.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingShips.RemoveAt(i);
                    continue;
                }

                if (!info.Data.Armor.TryGetValue(saved.ArmorId, out var armor))
                    continue;

                if (!string.IsNullOrWhiteSpace(saved.SupportMaterialId) && !info.Data.Armor.ContainsKey(saved.SupportMaterialId))
                    continue;

                var resolved = new List<(ComponentDesign design, int count)>();
                bool allReady = true;
                foreach (var entry in saved.Components ?? new List<SavedNamedComponentCount>())
                {
                    var comp = ResolveResearchedComponent(info, entry);
                    if (comp == null || entry.Count <= 0)
                    {
                        allReady = false;
                        break;
                    }
                    resolved.Add((comp, entry.Count));
                }

                if (!allReady || resolved.Count == 0)
                    continue;

                try
                {
                    var design = new ShipDesign(info, saved.Name, resolved, (armor, saved.ArmorThickness), armorTopBottom: saved.ArmorTopBottom)
                    {
                        Tanker = saved.Tanker,
                        Station = saved.Station,
                    };

                    if (!string.IsNullOrWhiteSpace(saved.LayoutStyleId))
                        design.LayoutStyleId = saved.LayoutStyleId;
                    if (saved.LayoutOverrides != null)
                    {
                        var overrides = LayoutStyleRules.FromRules(saved.LayoutOverrides, "design", null, LayoutStyleScope.Design, out _);
                        if (overrides != null && !overrides.IsEmpty)
                            design.LayoutStyleOverrides = overrides;
                    }
                    if (!string.IsNullOrWhiteSpace(saved.SupportMaterialId))
                        design.SupportMaterialId = saved.SupportMaterialId;
                    if (saved.Livery != null && !saved.Livery.IsEmpty() && saved.Livery.Problems().Count == 0)
                        design.Livery = saved.Livery;

                    design.Initialise(info);

                    if (saved.SideMountSlots != null)
                    {
                        design.SetSideMountSlots(saved.SideMountSlots, ShipDesignLayout.DataFor(info));
                        design.Recalculate(info);
                    }
                    if (saved.SpineMountSlots != null)
                    {
                        design.SetSpineMountSlots(
                            saved.SpineMountSlots.ToDictionary(m => m.SlotId,
                                m => m.Ventral ? SpineMount.Ventral : SpineMount.Dorsal, StringComparer.Ordinal),
                            ShipDesignLayout.DataFor(info));
                        design.Recalculate(info);
                    }
                    if (saved.LayoutPins != null)
                    {
                        design.UnpinAllSlots();
                        foreach (var pin in saved.LayoutPins)
                        {
                            if (pin.Held)
                                design.HoldSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
                            else
                                design.PinSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
                        }
                        var abreast = saved.LayoutPins.Where(p => p.SideBySide).Select(p => p.SlotId).ToHashSet(StringComparer.Ordinal);
                        if (design.Layout != null)
                            design.Layout = design.Layout with { Slots = design.Layout.Slots.Select(s => s with { SideBySide = abreast.Contains(s.SlotId) }).ToList() };
                        design.Recalculate(info);
                    }

                    state.PendingShips.RemoveAt(i);
                    unlocked++;
                }
                catch
                {
                    // Keep pending if layout or ship build fails.
                }
            }

            return unlocked;
        }

        private static int UnlockPendingGroundKit(Game game, Entity faction, FactionProfileState state)
        {
            if (state.PendingGroundKit == null || state.PendingGroundKit.Count == 0)
                return 0;

            var data = game.StartingGameData;
            int unlocked = 0;
            for (int i = state.PendingGroundKit.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingGroundKit[i];
                if (string.IsNullOrWhiteSpace(saved.Name) || string.IsNullOrWhiteSpace(saved.Template))
                {
                    state.PendingGroundKit.RemoveAt(i);
                    continue;
                }

                if (data.GroundComponents.Values.Any(c => (c.OwnerFactionId ?? faction.Id) == faction.Id
                    && string.Equals(c.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingGroundKit.RemoveAt(i);
                    continue;
                }

                if (!data.GroundKitTemplates.ContainsKey(saved.Template))
                    continue;

                var spec = new GroundKitSpec(saved.Name, saved.Template, saved.Values ?? new Dictionary<string, double>());
                if (GroundKitDesigner.Save(game, faction.Id, spec, out _) is { } made)
                {
                    GroundTankSplit.Remember(data.GroundComponents[made], spec.Values);
                    state.PendingGroundKit.RemoveAt(i);
                    unlocked++;
                }
            }

            return unlocked;
        }

        private static string? ResolveGroundComponentRef(ModDataStore data, int factionId, string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;
            if (reference.StartsWith(FactionProfileStore.CustomNamePrefix, StringComparison.Ordinal))
            {
                string name = reference.Substring(FactionProfileStore.CustomNamePrefix.Length);
                return data.GroundComponents.Values
                    .FirstOrDefault(c => !c.Deleted && (c.OwnerFactionId ?? factionId) == factionId
                        && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?.UniqueID;
            }
            if (data.GroundComponents.TryGetValue(reference, out var direct) && !direct.Deleted && (direct.OwnerFactionId ?? factionId) == factionId)
                return direct.UniqueID;
            return data.GroundComponents.Values
                .FirstOrDefault(c => !c.Deleted && (c.OwnerFactionId ?? factionId) == factionId
                    && string.Equals(c.Name, reference, StringComparison.OrdinalIgnoreCase))
                ?.UniqueID;
        }

        private static int UnlockPendingGroundDesigns(Game game, Entity faction, FactionProfileState state)
        {
            if (state.PendingGroundDesigns == null || state.PendingGroundDesigns.Count == 0)
                return 0;

            var data = game.StartingGameData;
            int unlocked = 0;
            for (int i = state.PendingGroundDesigns.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingGroundDesigns[i];
                if (string.IsNullOrWhiteSpace(saved.Name))
                {
                    state.PendingGroundDesigns.RemoveAt(i);
                    continue;
                }

                if (data.GroundDesigns.Values.Any(d => (d.OwnerFactionId ?? faction.Id) == faction.Id
                    && string.Equals(d.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingGroundDesigns.RemoveAt(i);
                    continue;
                }

                var resolvedParts = new List<string>();
                bool allReady = true;
                foreach (var compRef in saved.Components ?? new List<string>())
                {
                    string? resolved = ResolveGroundComponentRef(data, faction.Id, compRef);
                    if (resolved == null)
                    {
                        allReady = false;
                        break;
                    }
                    resolvedParts.Add(resolved);
                }

                if (!allReady)
                    continue;

                resolvedParts = GroundPropulsion.WithExhausts(resolvedParts, data);
                (resolvedParts, var fittings) = GroundTankSplit.WithTanks(resolvedParts, (saved.Fittings ?? new()).ToDictionary(f => ResolveGroundComponentRef(data, faction.Id, f.Key) ?? f.Key, f => f.Value), data);
                if (!saved.TanksBySize)
                    fittings = GroundTankShape.BySize(fittings, data);
                if (saved.Fittings == null)
                    resolvedParts = GroundFittings.Renewed(resolvedParts, data);
                else if (!saved.CountsTrackSets)
                    // Before each road wheel was counted, the shortest track had 5 and was there once.
                    (resolvedParts, fittings) = GroundFittings.InSets(resolvedParts, fittings, saved.CountsRoadWheels ? 0 : 4, data);
                (resolvedParts, fittings, var hull) = GroundTrackMerge.Merged(resolvedParts, fittings, saved.CustomHull is not { } own ? null : GroundGunMounts.Renamed(own, c => ResolveGroundComponentRef(data, faction.Id, c) ?? c), data);
                var spec = new GroundDesignSpec(saved.Name, saved.Species ?? "", resolvedParts, saved.Members)
                {
                    Fittings = fittings.ToDictionary(f => f.Key, f => (IReadOnlyDictionary<string, double>)f.Value),
                    CustomHull = hull,
                };
                // Places that a player gave to parts may be too near together for the room that the parts take now: then they are arranged anew.
                if (GroundDesigner.Save(game, faction.Id, spec, out _) != null
                    || spec.CustomHull is { Places.Count: > 0 } moved && GroundDesigner.Save(game, faction.Id, spec with { CustomHull = moved with { Places = Array.Empty<GroundPartPlace>() } }, out _) != null)
                {
                    state.PendingGroundDesigns.RemoveAt(i);
                    unlocked++;
                }
            }

            return unlocked;
        }

        private static string? ResolveGroundDesignRef(ModDataStore data, int factionId, string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;
            if (reference.StartsWith(FactionProfileStore.CustomNamePrefix, StringComparison.Ordinal))
            {
                string name = reference.Substring(FactionProfileStore.CustomNamePrefix.Length);
                return data.GroundDesigns.Values
                    .FirstOrDefault(d => !d.Deleted && (d.OwnerFactionId ?? factionId) == factionId
                        && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?.UniqueID;
            }
            if (data.GroundDesigns.TryGetValue(reference, out var direct) && !direct.Deleted && (direct.OwnerFactionId ?? factionId) == factionId)
                return direct.UniqueID;
            return data.GroundDesigns.Values
                .FirstOrDefault(d => !d.Deleted && (d.OwnerFactionId ?? factionId) == factionId
                    && string.Equals(d.Name, reference, StringComparison.OrdinalIgnoreCase))
                ?.UniqueID;
        }

        private static string? ResolveGroundGroupRef(ModDataStore data, int factionId, string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;
            if (reference.StartsWith(FactionProfileStore.CustomNamePrefix, StringComparison.Ordinal))
            {
                string name = reference.Substring(FactionProfileStore.CustomNamePrefix.Length);
                return data.GroundGroups.Values
                    .FirstOrDefault(g => !g.Deleted && (g.OwnerFactionId ?? factionId) == factionId
                        && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?.UniqueID;
            }
            if (data.GroundGroups.TryGetValue(reference, out var direct) && !direct.Deleted && (direct.OwnerFactionId ?? factionId) == factionId)
                return direct.UniqueID;
            return data.GroundGroups.Values
                .FirstOrDefault(g => !g.Deleted && (g.OwnerFactionId ?? factionId) == factionId
                    && string.Equals(g.Name, reference, StringComparison.OrdinalIgnoreCase))
                ?.UniqueID;
        }

        private static string? ResolveGroundFormationRef(ModDataStore data, int factionId, string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;
            if (reference.StartsWith(FactionProfileStore.CustomNamePrefix, StringComparison.Ordinal))
            {
                string name = reference.Substring(FactionProfileStore.CustomNamePrefix.Length);
                return data.GroundFormations.Values
                    .FirstOrDefault(f => (f.OwnerFactionId ?? factionId) == factionId
                        && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?.UniqueID;
            }
            if (data.GroundFormations.TryGetValue(reference, out var direct) && (direct.OwnerFactionId ?? factionId) == factionId)
                return direct.UniqueID;
            return data.GroundFormations.Values
                .FirstOrDefault(f => (f.OwnerFactionId ?? factionId) == factionId
                    && string.Equals(f.Name, reference, StringComparison.OrdinalIgnoreCase))
                ?.UniqueID;
        }

        private static int UnlockPendingGroundGroups(Game game, Entity faction, FactionProfileState state)
        {
            if (state.PendingGroundGroups == null || state.PendingGroundGroups.Count == 0)
                return 0;

            var data = game.StartingGameData;
            int unlocked = 0;
            for (int i = state.PendingGroundGroups.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingGroundGroups[i];
                if (string.IsNullOrWhiteSpace(saved.Name))
                {
                    state.PendingGroundGroups.RemoveAt(i);
                    continue;
                }

                if (data.GroundGroups.Values.Any(g => (g.OwnerFactionId ?? faction.Id) == faction.Id
                    && string.Equals(g.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingGroundGroups.RemoveAt(i);
                    continue;
                }

                var members = new Dictionary<string, int>(StringComparer.Ordinal);
                bool allReady = true;
                foreach (var (designRef, count) in saved.Members ?? new Dictionary<string, int>())
                {
                    string? resolved = ResolveGroundDesignRef(data, faction.Id, designRef);
                    if (resolved == null || count < 1)
                    {
                        allReady = false;
                        break;
                    }
                    members[resolved] = members.GetValueOrDefault(resolved) + count;
                }

                if (!allReady || members.Count == 0)
                    continue;

                var spec = new GroundGroupSpec("", saved.Name, members);
                if (GroundFormations.Save(game, faction.Id, spec, out _) != null)
                {
                    state.PendingGroundGroups.RemoveAt(i);
                    unlocked++;
                }
            }

            return unlocked;
        }

        private static int UnlockPendingGroundFormations(Game game, Entity faction, FactionProfileState state)
        {
            if (state.PendingGroundFormations == null || state.PendingGroundFormations.Count == 0)
                return 0;

            var data = game.StartingGameData;
            int unlocked = 0;
            for (int i = state.PendingGroundFormations.Count - 1; i >= 0; i--)
            {
                var saved = state.PendingGroundFormations[i];
                if (string.IsNullOrWhiteSpace(saved.Name))
                {
                    state.PendingGroundFormations.RemoveAt(i);
                    continue;
                }

                if (data.GroundFormations.Values.Any(f => (f.OwnerFactionId ?? faction.Id) == faction.Id
                    && string.Equals(f.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    state.PendingGroundFormations.RemoveAt(i);
                    continue;
                }

                var groups = new Dictionary<string, int>(StringComparer.Ordinal);
                var subFormations = new Dictionary<string, int>(StringComparer.Ordinal);
                bool allReady = true;

                foreach (var (groupRef, count) in saved.Groups ?? new Dictionary<string, int>())
                {
                    string? resolved = ResolveGroundGroupRef(data, faction.Id, groupRef);
                    if (resolved == null || count < 1)
                    {
                        allReady = false;
                        break;
                    }
                    groups[resolved] = groups.GetValueOrDefault(resolved) + count;
                }

                if (allReady)
                {
                    foreach (var (formRef, count) in saved.Formations ?? new Dictionary<string, int>())
                    {
                        string? resolved = ResolveGroundFormationRef(data, faction.Id, formRef);
                        if (resolved == null || count < 1)
                        {
                            allReady = false;
                            break;
                        }
                        subFormations[resolved] = subFormations.GetValueOrDefault(resolved) + count;
                    }
                }

                if (!allReady || (groups.Count == 0 && subFormations.Count == 0))
                    continue;

                var spec = new GroundFormationSpec("", saved.Name, groups, subFormations);
                if (GroundFormations.Save(game, faction.Id, spec, out _) != null)
                {
                    state.PendingGroundFormations.RemoveAt(i);
                    unlocked++;
                }
            }

            return unlocked;
        }

        // ---- Auto-save helpers (name-based upsert into user-space profile) -----------------------------------------------

        private static bool TryUpdateProfileOnDisk(Entity faction, Action<FactionProfileData> mutate)
        {
            if (faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return false;
            var state = info.ProfileState;
            if (state == null || !state.LibraryEnabled
                || string.IsNullOrWhiteSpace(state.ProfilesRootPath)
                || string.IsNullOrWhiteSpace(state.ProfileFolder))
                return false;

            try
            {
                var profile = FactionProfileStore.Load(state.ProfilesRootPath, state.ProfileFolder)
                    ?? new FactionProfileData
                    {
                        Name = state.ProfileName ?? state.ProfileFolder,
                        Abbreviation = info.Abbreviation ?? "",
                        LibraryEnabled = state.LibraryEnabled,
                    };
                mutate(profile);
                FactionProfileStore.Save(state.ProfilesRootPath, profile, state.ProfileFolder);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void AutoSaveComponentDesign(Entity faction, string templateId, string name, IReadOnlyList<DesignerInput>? inputs)
        {
            if (string.IsNullOrWhiteSpace(templateId) || string.IsNullOrWhiteSpace(name))
                return;
            var entry = new SavedComponentDesign
            {
                Name = name.Trim(),
                TemplateId = templateId,
                Inputs = inputs != null ? new List<DesignerInput>(inputs) : new List<DesignerInput>(),
            };
            TryUpdateProfileOnDisk(faction, p => FactionProfileData.UpsertByName(p.ComponentDesigns, entry, c => c.Name));
        }

        public static void AutoSaveOrdnanceDesign(Entity faction, OrdnanceDesign design)
        {
            if (design == null || string.IsNullOrWhiteSpace(design.Name))
                return;
            var entry = new SavedOrdnanceDesign
            {
                Name = design.Name.Trim(),
                FuelAmountKg = Math.Max(0, design.WetMass - design.DryMass),
                Components = (design.Components ?? new List<(ComponentDesign, int)>())
                    .Select(c => new SavedNamedComponentCount(c.design.Name, c.count, c.design.UniqueID))
                    .ToList(),
                ArmorId = design.Armor.type?.UniqueID,
                ArmorThickness = design.Armor.thickness,
            };
            TryUpdateProfileOnDisk(faction, p => FactionProfileData.UpsertByName(p.OrdnanceDesigns, entry, o => o.Name));
        }

        public static void AutoSaveShipDesign(Entity faction, ShipDesign design, SaveShipDesignCommand? sourceCommand = null)
        {
            if (design == null || string.IsNullOrWhiteSpace(design.Name))
                return;

            var entry = new SavedShipDesign
            {
                Name = design.Name.Trim(),
                Components = (design.Components ?? new List<(ComponentDesign, int)>())
                    .Select(c => new SavedNamedComponentCount(c.design.Name, c.count, c.design.UniqueID))
                    .ToList(),
                ArmorId = design.Armor.type?.UniqueID ?? sourceCommand?.ArmorId ?? "",
                ArmorThickness = design.Armor.thickness,
                ArmorTopBottom = design.ArmorTopBottom,
                Tanker = design.Tanker,
                Station = design.Station,
                LayoutStyleId = design.LayoutStyleId,
                LayoutPins = sourceCommand?.LayoutPins != null ? new List<ShipLayoutPin>(sourceCommand.LayoutPins) : null,
                LayoutOverrides = design.LayoutStyleOverrides != null ? LayoutStyleRules.ToRules(design.LayoutStyleOverrides) : sourceCommand?.LayoutOverrides,
                SupportMaterialId = design.SupportMaterialId,
                SideMountSlots = sourceCommand?.SideMountSlots != null ? new List<string>(sourceCommand.SideMountSlots) : null,
                SpineMountSlots = sourceCommand?.SpineMountSlots != null ? new List<ShipSpineMount>(sourceCommand.SpineMountSlots) : null,
                Livery = design.Livery,
            };

            TryUpdateProfileOnDisk(faction, p => FactionProfileData.UpsertByName(p.ShipDesigns, entry, s => s.Name));
        }

        /// <param name="id">The weapon that was saved.</param>
        /// <param name="ammunitionBefore">Of the weapon that it has replaced, by <see cref="GroundKitDesigner.AmmunitionNames"/>; empty for a new one.</param>
        public static void AutoSaveGroundKit(Game game, Entity faction, GroundKitSpec spec, string id, IReadOnlyDictionary<string, string> ammunitionBefore)
        {
            if (game == null || spec == null || string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Template))
                return;
            var entry = new SavedGroundKitDesign
            {
                Name = spec.Name.Trim(),
                Template = spec.Template,
                Values = new Dictionary<string, double>(spec.Values ?? new Dictionary<string, double>(), StringComparer.Ordinal),
            };
            // Saved unit designs name ammunition, and could not be made in another game with some that the weapon no longer has.
            var now = GroundKitDesigner.AmmunitionNames(id, game.StartingGameData);
            var changed = ammunitionBefore.Where(a => !SameName(a.Value, now.GetValueOrDefault(a.Key)))
                .ToDictionary(a => FactionProfileStore.CustomNamePrefix + a.Value, a => now.TryGetValue(a.Key, out var name) ? FactionProfileStore.CustomNamePrefix + name : null, StringComparer.OrdinalIgnoreCase);
            void Follow(List<SavedGroundDesign>? designs)
            {
                foreach (var design in designs ?? new())
                {
                    design.Components = design.Components.Select(c => changed.TryGetValue(c, out var other) ? other : c).OfType<string>().ToList();
                    foreach (var (before, other) in changed)
                        if (design.Fittings != null && design.Fittings.Remove(before, out var set) && other != null)
                            design.Fittings[other] = set;
                    if (design.CustomHull is { } hull)
                        design.CustomHull = GroundGunMounts.Renamed(hull, c => changed.TryGetValue(c, out var other) ? other : c);
                }
            }
            if (changed.Count > 0 && faction.TryGetDataBlob<FactionInfoDB>(out var info))
                Follow(info.ProfileState?.PendingGroundDesigns);
            TryUpdateProfileOnDisk(faction, p =>
            {
                FactionProfileData.UpsertByName(p.GroundKitDesigns, entry, k => k.Name);
                if (changed.Count > 0)
                    Follow(p.GroundDesigns);
            });
        }

        /// <param name="id">The design that was saved.</param>
        public static void AutoSaveGroundDesign(Game game, Entity faction, GroundDesignSpec spec, string id)
        {
            if (game == null || spec == null || string.IsNullOrWhiteSpace(spec.Name))
                return;
            var data = game.StartingGameData;
            // One that has replaced another has the group of that, which may have a name of its own.
            var group = GroundDesigner.GroupOf(data.GroundDesigns[id], data);
            bool named = group != null && !SameName(group.Name, spec.Name);
            string Encoded(string id) => data.GroundComponents.TryGetValue(id, out var comp) && comp.OwnerFactionId == faction.Id ? FactionProfileStore.CustomNamePrefix + comp.Name : id;
            var encodedComponents = (spec.Components ?? Array.Empty<string>()).Where(data.GroundComponents.ContainsKey).Select(Encoded).ToList();

            var entry = new SavedGroundDesign
            {
                Name = spec.Name.Trim(),
                Species = spec.Species ?? "",
                Components = encodedComponents,
                CountsRoadWheels = true,
                CountsTrackSets = true,
                TanksBySize = true,
                Members = named ? 0 : group?.Members[id] ?? 0,
                Fittings = spec.Fittings.Where(f => data.GroundComponents.ContainsKey(f.Key)).ToDictionary(f => Encoded(f.Key), f => new Dictionary<string, double>(f.Value)),
                CustomHull = spec.CustomHull is not { } hull ? null : GroundGunMounts.Renamed(hull, Encoded),
            };
            string itself = FactionProfileStore.CustomNamePrefix + entry.Name;
            TryUpdateProfileOnDisk(faction, p =>
            {
                FactionProfileData.UpsertByName(p.GroundDesigns, entry, d => d.Name);
                if (named)
                    FactionProfileData.UpsertByName(p.GroundGroups, new SavedGroundGroup { Name = group!.Name, Members = new() { [itself] = group.Members[id] } }, g => g.Name);
                else if (group != null)
                    // It comes with the design's entry now.
                    p.GroundGroups.RemoveAll(g => SameName(g.Name, entry.Name) && g.Members.Count == 1 && g.Members.Keys.All(m => SameName(m, itself)));
            });
        }

        /// <param name="before">What the group was called until now; null for a new one.</param>
        public static void AutoSaveGroundGroup(Game game, Entity faction, GroundGroupSpec spec, string? before)
        {
            if (game == null || spec == null || string.IsNullOrWhiteSpace(spec.Name))
                return;
            var data = game.StartingGameData;
            var encodedMembers = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (id, count) in spec.Members ?? new Dictionary<string, int>())
            {
                string key = data.GroundDesigns.TryGetValue(id, out var d) && d.OwnerFactionId == faction.Id
                    ? FactionProfileStore.CustomNamePrefix + d.Name
                    : id;
                encodedMembers[key] = encodedMembers.GetValueOrDefault(key) + count;
            }

            var entry = new SavedGroundGroup
            {
                Name = spec.Name.Trim(),
                Members = encodedMembers,
            };
            TryUpdateProfileOnDisk(faction, p =>
            {
                if (before != null)
                {
                    // One that was saved with a unit design has an entry of its own now.
                    foreach (var design in p.GroundDesigns.Where(d => SameName(d.Name, before)))
                        design.Members = 0;
                    if (!SameName(before, entry.Name))
                    {
                        p.GroundGroups.RemoveAll(g => SameName(g.Name, before));
                        foreach (var formation in p.GroundFormations)
                            formation.Groups = Renamed(formation.Groups, before, entry.Name);
                    }
                }
                FactionProfileData.UpsertByName(p.GroundGroups, entry, g => g.Name);
            });
        }

        /// <summary>The parts of a saved formation, with the new name of one of them.</summary>
        private static Dictionary<string, int> Renamed(Dictionary<string, int> parts, string before, string name)
        {
            var renamed = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (part, count) in parts)
            {
                string key = SameName(part, FactionProfileStore.CustomNamePrefix + before) ? FactionProfileStore.CustomNamePrefix + name : part;
                renamed[key] = renamed.GetValueOrDefault(key) + count;
            }
            return renamed;
        }

        /// <param name="before">What the formation was called until now; null for a new one.</param>
        public static void AutoSaveGroundFormation(Game game, Entity faction, GroundFormationSpec spec, string? before)
        {
            if (game == null || spec == null || string.IsNullOrWhiteSpace(spec.Name))
                return;
            var data = game.StartingGameData;
            var encodedGroups = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (id, count) in spec.Groups ?? new Dictionary<string, int>())
            {
                string key = data.GroundGroups.TryGetValue(id, out var g) && g.OwnerFactionId == faction.Id
                    ? FactionProfileStore.CustomNamePrefix + g.Name
                    : id;
                encodedGroups[key] = encodedGroups.GetValueOrDefault(key) + count;
            }

            var encodedFormations = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (id, count) in spec.Formations ?? new Dictionary<string, int>())
            {
                string key = data.GroundFormations.TryGetValue(id, out var f) && f.OwnerFactionId == faction.Id
                    ? FactionProfileStore.CustomNamePrefix + f.Name
                    : id;
                encodedFormations[key] = encodedFormations.GetValueOrDefault(key) + count;
            }

            var entry = new SavedGroundFormation
            {
                Name = spec.Name.Trim(),
                Groups = encodedGroups,
                Formations = encodedFormations,
            };
            TryUpdateProfileOnDisk(faction, p =>
            {
                if (before != null && !SameName(before, entry.Name))
                {
                    p.GroundFormations.RemoveAll(f => SameName(f.Name, before));
                    foreach (var formation in p.GroundFormations)
                        formation.Formations = Renamed(formation.Formations, before, entry.Name);
                }
                FactionProfileData.UpsertByName(p.GroundFormations, entry, f => f.Name);
            });
        }

        // ---- Designs deleted in the game ---------------------------------------------------------------------------------
        // The entry leaves the profile as well, so that the library does not bring the design back. It stays while the faction still has a
        // design of that name, and a ship part in the profile also while another saved design has it as a part and could not be made without it.
        // Ground designs go whatever else is saved: what was made with one stays in the profile, and waits in a new game until there is one of that name again.

        private static bool SameName(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        public static void ForgetComponentDesign(Entity faction, string name)
        {
            if (faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || info.ComponentDesigns.Values.Any(c => !c.IsDeleted && SameName(c.Name, name)))
                return;
            info.ProfileState?.PendingComponents?.RemoveAll(c => SameName(c.Name, name));
            TryUpdateProfileOnDisk(faction, p =>
            {
                if (!p.ShipDesigns.SelectMany(s => s.Components).Concat(p.OrdnanceDesigns.SelectMany(o => o.Components)).Any(c => SameName(c.ComponentName, name)))
                    p.ComponentDesigns.RemoveAll(c => SameName(c.Name, name));
            });
        }

        public static void ForgetGroundKit(Game game, Entity faction, string name)
        {
            if (game == null || faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || game.StartingGameData.GroundComponents.Values.Any(c => !c.Deleted && c.OwnerFactionId == faction.Id && SameName(c.Name, name)))
                return;
            info.ProfileState?.PendingGroundKit?.RemoveAll(k => SameName(k.Name, name));
            TryUpdateProfileOnDisk(faction, p => p.GroundKitDesigns.RemoveAll(k => SameName(k.Name, name)));
        }

        public static void ForgetGroundDesign(Game game, Entity faction, string name)
        {
            if (game == null || faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || game.StartingGameData.GroundDesigns.Values.Any(d => !d.Deleted && d.OwnerFactionId == faction.Id && SameName(d.Name, name)))
                return;
            // A group of nothing else went with it, whatever that is called. One that the faction has still was made by hand, and only waits.
            bool OnlyOfIt(SavedGroundGroup g) => g.Members.Count > 0 && g.Members.Keys.All(m => SameName(m, FactionProfileStore.CustomNamePrefix + name))
                && !game.StartingGameData.GroundGroups.Values.Any(x => !x.Deleted && x.OwnerFactionId == faction.Id && SameName(x.Name, g.Name));
            info.ProfileState?.PendingGroundDesigns?.RemoveAll(d => SameName(d.Name, name));
            info.ProfileState?.PendingGroundGroups?.RemoveAll(OnlyOfIt);
            TryUpdateProfileOnDisk(faction, p =>
            {
                p.GroundDesigns.RemoveAll(d => SameName(d.Name, name));
                p.GroundGroups.RemoveAll(OnlyOfIt);
            });
        }

        public static void ForgetGroundGroup(Game game, Entity faction, string name)
        {
            if (game == null || faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || game.StartingGameData.GroundGroups.Values.Any(g => !g.Deleted && g.OwnerFactionId == faction.Id && SameName(g.Name, name)))
                return;
            info.ProfileState?.PendingGroundGroups?.RemoveAll(g => SameName(g.Name, name));
            TryUpdateProfileOnDisk(faction, p =>
            {
                p.GroundGroups.RemoveAll(g => SameName(g.Name, name));
                // One that was saved with a unit design comes with the design's entry.
                foreach (var design in p.GroundDesigns.Where(d => SameName(d.Name, name)))
                    design.Members = 0;
            });
        }

        public static void ForgetGroundFormation(Game game, Entity faction, string name)
        {
            if (game == null || faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || game.StartingGameData.GroundFormations.Values.Any(f => f.OwnerFactionId == faction.Id && SameName(f.Name, name)))
                return;
            info.ProfileState?.PendingGroundFormations?.RemoveAll(f => SameName(f.Name, name));
            TryUpdateProfileOnDisk(faction, p => p.GroundFormations.RemoveAll(f => SameName(f.Name, name)));
        }

        public static void AutoSaveLivery(Entity faction)
        {
            if (faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            TryUpdateProfileOnDisk(faction, p => p.ShipLivery = info.ShipLivery);
        }

        public static void AutoSaveLayoutStyle(Entity faction, LayoutStyle style)
        {
            if (style == null || string.IsNullOrWhiteSpace(style.Id) || string.IsNullOrWhiteSpace(style.Name))
                return;
            var rules = LayoutStyleRules.ToRules(style);
            var entry = new SavedLayoutStyle(style.Id, style.Name, rules);
            TryUpdateProfileOnDisk(faction, p =>
            {
                if (style.Id == FactionProfileState.ProfileDefaultLayoutStyleId)
                {
                    p.DefaultShipLayoutRules = rules;
                    return;
                }
                int idx = p.LayoutStyles.FindIndex(s => string.Equals(s.StyleId, style.Id, StringComparison.Ordinal));
                if (idx >= 0)
                    p.LayoutStyles[idx] = entry;
                else
                    p.LayoutStyles.Add(entry);
            });
        }

        public static void AutoSaveNamingRules(Entity faction)
        {
            if (faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            var rules = info.NamingRules;
            var saved = new SavedNamingRules
            {
                ComponentDefault = rules.ComponentRule,
                Ship = rules.ShipRule,
                ComponentTemplates = new Dictionary<string, string>(rules.TemplateRules, StringComparer.Ordinal),
            };
            TryUpdateProfileOnDisk(faction, p => p.NamingRules = saved);
        }
    }
}
