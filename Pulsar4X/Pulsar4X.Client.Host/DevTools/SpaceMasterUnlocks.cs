using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Factions;

namespace Pulsar4X.Client;

/// <summary>
/// Space Master: the rows of the Unlocks tab, one per tech, component template, cargo type, cargo good, armour, industry type or solar
/// cell material a faction's data knows, locked or not, and the unlocks the tab's buttons make (<see cref="FactionDataStore.Unlock"/>, which only
/// adds). No ImGui here, so the tab's logic is tested on its own.
/// </summary>
public static class SpaceMasterUnlocks
{
    public enum Kind
    {
        Tech,
        ComponentTemplate,
        CargoType,
        CargoGood,
        Armor,
        IndustryType,
        SolarCell,
    }

    /// <summary>The tab names, in <see cref="Kind"/> order.</summary>
    public static readonly IReadOnlyList<string> KindNames = new[] { "Techs", "Component templates", "Cargo types", "Cargo goods", "Armour", "Industry types", "Solar cells" };

    /// <summary>One thing the faction may have unlocked. <paramref name="Level"/> and <paramref name="MaxLevel"/> are a tech's (else 0).</summary>
    public sealed record Row(Kind Kind, string Id, string Name, bool Unlocked, int Level = 0, int MaxLevel = 0)
    {
        /// <summary>A tech that is unlocked and not yet at its top level.</summary>
        public bool CanResearch => Kind == Kind.Tech && Unlocked && Level < MaxLevel;
    }

    /// <summary>Which rows a filter shows.</summary>
    public enum Show
    {
        All,
        Locked,
        Unlocked,
    }

    /// <summary>
    /// The rows of <paramref name="kind"/> in <paramref name="data"/> whose name or id contains <paramref name="search"/> (any case;
    /// empty matches all), and that <paramref name="show"/> lets through, by name.
    /// </summary>
    public static List<Row> Rows(FactionDataStore data, Kind kind, string search = "", Show show = Show.All)
    {
        var rows = new List<Row>();
        switch (kind)
        {
            case Kind.Tech:
                foreach (var (id, tech) in data.LockedTechs)
                    rows.Add(new Row(kind, id, tech.Name, false, tech.Level, tech.MaxLevel));
                foreach (var (id, tech) in data.Techs)
                    rows.Add(new Row(kind, id, tech.Name, true, tech.Level, tech.MaxLevel));
                break;
            case Kind.ComponentTemplate:
                foreach (var (id, t) in data.LockedComponentTemplates)
                    rows.Add(new Row(kind, id, t.Name, false));
                foreach (var (id, t) in data.ComponentTemplates)
                    rows.Add(new Row(kind, id, t.Name, true));
                break;
            case Kind.CargoType:
                foreach (var (id, t) in data.LockedCargoTypes)
                    rows.Add(new Row(kind, id, t.Name, false));
                foreach (var (id, t) in data.CargoTypes)
                    rows.Add(new Row(kind, id, t.Name, true));
                break;
            case Kind.CargoGood:
                foreach (var good in data.LockedCargoGoods.GetAll().Values)
                    rows.Add(new Row(kind, good.UniqueID, good.Name, false));
                foreach (var good in data.CargoGoods.GetAll().Values)
                    rows.Add(new Row(kind, good.UniqueID, good.Name, true));
                break;
            case Kind.Armor:
                foreach (var (id, armor) in data.LockedArmor)
                    rows.Add(new Row(kind, id, ArmorName(data, armor), false));
                foreach (var (id, armor) in data.Armor)
                    rows.Add(new Row(kind, id, ArmorName(data, armor), true));
                break;
            case Kind.IndustryType:
                foreach (var (id, t) in data.LockedIndustryTypes)
                    rows.Add(new Row(kind, id, t.Name, false));
                foreach (var (id, t) in data.IndustryTypes)
                    rows.Add(new Row(kind, id, t.Name, true));
                break;
            case Kind.SolarCell:
                foreach (var (id, cell) in data.LockedSolarCells)
                    rows.Add(new Row(kind, id, cell.Name, false));
                foreach (var (id, cell) in data.SolarCells)
                    rows.Add(new Row(kind, id, cell.Name, true));
                break;
        }

        string text = (search ?? "").Trim();
        return rows
            .Where(r => show == Show.All || (show == Show.Unlocked) == r.Unlocked)
            .Where(r => text.Length == 0
                || (r.Name ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Id.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Name ?? r.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>An armour's own name, else its resource's (which may itself still be locked), else its resource id.</summary>
    static string ArmorName(FactionDataStore data, Pulsar4X.Blueprints.ArmorBlueprint armor)
    {
        if (!string.IsNullOrEmpty(armor.Name))
            return armor.Name;
        var resource = data.CargoGoods.GetAny(armor.ResourceID) ?? data.LockedCargoGoods.GetAny(armor.ResourceID);
        return resource?.Name ?? armor.ResourceID;
    }

    /// <summary>Unlocked and total of <paramref name="kind"/> in <paramref name="data"/>, for the tab's status line.</summary>
    public static (int Unlocked, int Total) Count(FactionDataStore data, Kind kind)
    {
        var rows = Rows(data, kind);
        return (rows.Count(r => r.Unlocked), rows.Count);
    }

    /// <summary>
    /// Unlocks <paramref name="row"/> for the faction. A tech also gets its research cost set, as research would (only adds; an
    /// unlocked row is left alone). Returns true when it was locked and now is not.
    /// </summary>
    public static bool Unlock(FactionDataStore data, Row row)
    {
        if (row.Unlocked || !data.Unlock(row.Id))
            return false;
        if (row.Kind == Kind.Tech && data.Techs.TryGetValue(row.Id, out var tech))
            tech.ResearchCost = tech.TechCostFormula();
        return true;
    }

    /// <summary>Unlocks every locked row in <paramref name="rows"/> (the filtered list). Returns how many were unlocked.</summary>
    public static int UnlockAll(FactionDataStore data, IEnumerable<Row> rows)
    {
        int unlocked = 0;
        foreach (var row in rows.ToList())
            if (Unlock(data, row))
                unlocked++;
        return unlocked;
    }

    /// <summary>
    /// Researches one level of an unlocked tech now (<see cref="FactionDataStore.IncrementTechLevel(string)"/>), which unlocks what that
    /// level unlocks. Returns false for anything else, or a tech at its top level.
    /// </summary>
    public static bool ResearchLevel(FactionDataStore data, Row row)
    {
        if (!row.CanResearch || !data.Techs.TryGetValue(row.Id, out var tech) || tech.Level >= tech.MaxLevel)
            return false;
        data.IncrementTechLevel(tech);
        return true;
    }
}
