using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Modding;

namespace Pulsar4X.Server.Web;

// The browser's Codex (js/modules/codex-tour.js): a read-only reference of the game's mod data (minerals, the tech tree, component
// templates and cargo types) and a short glossary of the rules and formulas the engine plays by. Only the static mod data is
// read, never a faction's state, so it tells a visitor nothing about anyone's game; it is built once and kept.

/// <summary>One codex entry. <see cref="Facts"/> are label and value rows; <see cref="Links"/> are the titles of related entries
/// (a tech's prerequisites, what it unlocks); <see cref="Formula"/> is a rule's equation, plain text.</summary>
public sealed record CodexEntry(
    string Id, string Category, string Title, string Subtitle, string Description,
    IReadOnlyList<string> Tags, IReadOnlyList<CodexFact> Facts, IReadOnlyList<string> Links, string? Formula = null);

public sealed record CodexFact(string Label, string Value);

public sealed record CodexPayload(IReadOnlyList<CodexEntry> Minerals, IReadOnlyList<CodexEntry> Technologies,
    IReadOnlyList<CodexEntry> Components, IReadOnlyList<CodexEntry> Rules);

public static class CodexView
{
    public const string Minerals = "Minerals", Technologies = "Technologies", Components = "Components & Hulls", Rules = "Rules & Formulas";

    public static CodexPayload Build(ModDataStore data) => new(MineralEntries(data), TechEntries(data), ComponentEntries(data), RuleEntries);

    private static IReadOnlyList<CodexEntry> MineralEntries(ModDataStore data) => data.Minerals.Values
        .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
        .Select(m =>
        {
            var facts = new List<CodexFact>
            {
                new("Mass per unit", $"{m.MassPerUnit:N0} kg"),
                new("Volume per unit", $"{m.VolumePerUnit:G4} m³"),
            };
            if (m.ExtractionEnergy is { } energy) facts.Add(new("Extraction energy", $"{energy:G4}"));
            foreach (var (body, share) in (m.Abundance ?? new()).OrderByDescending(a => a.Value))
                facts.Add(new($"Abundance: {body}", $"{share:P1}"));
            foreach (var (product, share) in m.ByProducts ?? new())
                facts.Add(new($"By-product: {NameOf(data, product)}", $"{share:G3}"));
            var tags = (m.Roles ?? new()).ToList();
            if (!string.IsNullOrEmpty(m.CargoTypeID)) tags.Add(NameOf(data, m.CargoTypeID));
            return new CodexEntry("mineral:" + m.UniqueID, Minerals, m.Name ?? m.UniqueID, "Mineral", m.Description ?? "", tags, facts, Array.Empty<string>());
        }).ToList();

    private static IReadOnlyList<CodexEntry> TechEntries(ModDataStore data)
    {
        // A tech's prerequisites are the techs whose levels unlock it.
        var requiredBy = new Dictionary<string, List<string>>();
        foreach (var tech in data.Techs.Values)
            foreach (var (level, ids) in tech.Unlocks ?? new())
                foreach (var id in ids ?? new())
                {
                    if (!requiredBy.TryGetValue(id, out var list)) requiredBy[id] = list = new();
                    list.Add(level > 1 ? $"{tech.Name} {level}" : tech.Name);
                }
        return data.Techs.Values
            .OrderBy(t => CategoryName(data, t.Category)).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t =>
            {
                var category = CategoryName(data, t.Category);
                var facts = new List<CodexFact> { new("Category", category), new("Levels", t.MaxLevel.ToString()) };
                if (!string.IsNullOrEmpty(t.CostFormula)) facts.Add(new("Cost formula", t.CostFormula));
                if (!string.IsNullOrEmpty(t.DataFormula)) facts.Add(new("Data formula", t.DataFormula));
                var prerequisites = requiredBy.GetValueOrDefault(t.UniqueID) ?? new();
                facts.Add(new("Prerequisites", prerequisites.Count == 0 ? "None" : string.Join(", ", prerequisites.Distinct())));
                var unlocks = (t.Unlocks ?? new()).OrderBy(u => u.Key)
                    .SelectMany(u => (u.Value ?? new()).Select(id => $"Level {u.Key}: {NameOf(data, id)}")).ToList();
                return new CodexEntry("tech:" + t.UniqueID, Technologies, t.Name ?? t.UniqueID, category, t.Description ?? "",
                    new[] { category }, facts, prerequisites.Distinct().Concat(unlocks).ToList());
            }).ToList();
    }

    private static IReadOnlyList<CodexEntry> ComponentEntries(ModDataStore data)
    {
        var templates = data.ComponentTemplates.Values
            .OrderBy(c => c.ComponentType).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var facts = new List<CodexFact> { new("Type", c.ComponentType ?? "-"), new("Mounts", c.MountType.ToString()) };
                if (!string.IsNullOrEmpty(c.CargoTypeID)) facts.Add(new("Stored as", NameOf(data, c.CargoTypeID)));
                if (!string.IsNullOrEmpty(c.IndustryTypeID)) facts.Add(new("Built by", NameOf(data, c.IndustryTypeID)));
                foreach (var key in new[] { "Mass", "Volume", "HTK", "CrewReq", "ResearchCost", "CreditCost", "BuildPointCost" })
                    if (c.Formulas?.GetValueOrDefault(key) is { Length: > 0 } formula) facts.Add(new(key, formula));
                foreach (var (resource, amount) in c.ResourceCost ?? new())
                    facts.Add(new($"Cost: {NameOf(data, resource)}", amount));
                var properties = (c.Properties ?? new()).Select(p => string.IsNullOrEmpty(p.Units) ? p.Name : $"{p.Name} ({p.Units})").ToList();
                var description = c.Formulas?.GetValueOrDefault("Description") ?? "";
                return new CodexEntry("component:" + c.UniqueID, Components, c.Name ?? c.UniqueID, $"Component · {c.ComponentType}",
                    description.Trim('\''), new[] { c.ComponentType ?? "Component", c.MountType.ToString() }, facts, properties);
            });
        var cargo = data.CargoTypes.Values.OrderBy(c => c.Name)
            .Select(c => new CodexEntry("cargo:" + c.UniqueID, Components, c.Name ?? c.UniqueID, "Cargo / storage type", c.Description ?? "",
                (c.Roles ?? new()).Prepend("Cargo").ToList(), Array.Empty<CodexFact>(), Array.Empty<string>()));
        return templates.Concat(cargo).ToList();
    }

    private static string CategoryName(ModDataStore data, string? id)
        => id != null && data.TechCategories.TryGetValue(id, out var c) ? c.Name : id ?? "Uncategorised";

    /// <summary>The display name of a mod id, or the id itself.</summary>
    private static string NameOf(ModDataStore data, string id)
    {
        if (data.Techs.TryGetValue(id, out var t)) return t.Name;
        if (data.Minerals.TryGetValue(id, out var m)) return m.Name;
        if (data.ProcessedMaterials.TryGetValue(id, out var p)) return p.Name;
        if (data.ComponentTemplates.TryGetValue(id, out var c)) return c.Name;
        if (data.CargoTypes.TryGetValue(id, out var cargo)) return cargo.Name;
        if (data.IndustryTypes.TryGetValue(id, out var i)) return i.Name;
        return id;
    }

    private static CodexEntry Rule(string id, string title, string subtitle, string description, string formula, params string[] tags)
        => new("rule:" + id, Rules, title, subtitle, description, tags, Array.Empty<CodexFact>(), Array.Empty<string>(), formula);

    /// <summary>The rules glossary: short, plain statements of how the engine plays.</summary>
    public static readonly IReadOnlyList<CodexEntry> RuleEntries = new[]
    {
        Rule("delta-v", "Δv and the rocket equation", "Propulsion",
            "A ship's Δv budget is how much it can change its velocity before its fuel runs out. It follows from the exhaust velocity of its engines and the ratio of its wet (fuelled) to dry mass, so more fuel gives less and less extra Δv.",
            "Δv = vₑ · ln(m_wet / m_dry)    vₑ = Isp · g₀", "delta-v", "fuel", "engine", "Tsiolkovsky"),
        Rule("newton-thrust", "Newtonian thrust", "Propulsion",
            "Ships under Newtonian thrust accelerate by their engines' thrust over their present mass; burning fuel makes them lighter, so they accelerate harder as the burn goes on.",
            "a = F / m    ṁ = F / vₑ", "thrust", "acceleration", "newton"),
        Rule("hohmann", "Orbital transfers (Hohmann)", "Navigation",
            "The cheapest move between two circular orbits around one body is a Hohmann transfer: one burn to raise the far side of the orbit, a coast of half an ellipse, and a second burn to circularise. Phasing waits for the target to be in the right place.",
            "Δv₁ = √(μ/r₁)·(√(2r₂/(r₁+r₂)) − 1)    Δv₂ = √(μ/r₂)·(1 − √(2r₁/(r₁+r₂)))    t = π·√((r₁+r₂)³ / 8μ)", "orbit", "transfer", "hohmann", "navigation"),
        Rule("warp", "Warp movement", "Navigation",
            "Warp drives move a ship along a straight line at its warp speed, using power from its reactors while it warps; on arrival it takes up the destination's orbital velocity.",
            "t ≈ distance / warp speed", "warp", "travel"),
        Rule("thermal-power", "Power and heat balance", "Ship systems",
            "Reactors produce power, components draw it, and batteries cover the difference. Every watt used ends up as heat that radiators must shed; heat over capacity builds up and harms components and the crew.",
            "net power = Σ generation − Σ draw    heat shed ∝ ε·σ·A·T⁴", "power", "heat", "thermal", "reactor", "radiator"),
        Rule("mining", "Mining and depletion", "Economy",
            "Mines extract each surveyed mineral of a body at a rate set by the colony's mining installations and the deposit's accessibility. As a deposit is mined its accessibility falls, so the rate drops before it runs out.",
            "annual output = mining rate × accessibility    years left ≈ remaining / annual output", "mining", "minerals", "depletion", "accessibility"),
        Rule("jump", "Jump points", "Navigation",
            "Star systems are joined by jump points. A ship that reaches a jump point with a jump-capable drive (or with a gate) transits into the linked system; unexplored jump points must be found by a gravitational survey first.",
            "transit: reach the jump point → jump → arrive at the linked point", "jump", "survey", "transit", "gravitational"),
        Rule("sensors", "Sensors and detection", "Sensors",
            "Every object gives off a signature across the spectrum: thermal from its heat, EM from its active systems, and a reflected cross-section when painted by radar. A sensor detects it when the signal, falling off with the square of distance, is above the sensor's sensitivity within its band.",
            "received = signature / (4π·d²)    detected when received ≥ sensor sensitivity", "sensor", "detection", "cross-section", "signature", "emcon"),
        Rule("habitability", "Colony habitability", "Colonies",
            "A species lives unprotected only where gravity, temperature, pressure and atmosphere suit it. Elsewhere each deviation adds to the colony cost, which scales the infrastructure needed to support each person.",
            "colony cost = worst of (temperature, atmosphere, pressure, gravity) factors    capacity = infrastructure / colony cost", "colony", "habitability", "population", "infrastructure"),
        Rule("logistics", "Logistics and cargo", "Economy",
            "Goods move between colonies in cargo holds sized by cargo type (general, fuel, minerals, troops). Freighters load and unload at a rate set by their cargo handling and the colony's spaceport, and haul contracts repeat routes automatically.",
            "trip time = load + travel + unload    throughput = capacity / round-trip time", "logistics", "cargo", "freight", "supply"),
        Rule("research", "Research", "Technology",
            "Research labs produce research points each day that go into the faction's current techs. A tech's cost at each level comes from its cost formula; its levels unlock components, installations and further techs.",
            "days to finish = (cost − progress) / research points per day", "research", "tech", "labs"),
    };
}
