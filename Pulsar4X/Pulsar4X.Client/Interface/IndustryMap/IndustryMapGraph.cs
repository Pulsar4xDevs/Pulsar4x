using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>Where a thing on the industry map comes from: a mine (or the air, or salvage), a refinery or farm, a factory, or a component template.</summary>
public enum IndustryMapKind { Raw, Refined, Made, Product }

/// <summary>The type of an input, which the recipe grid colours by.</summary>
public enum IndustryMapFamily { Metals, Carbon, Rock, Structure, Machinery, Electrical }

/// <summary>
/// One mineral, material or component template as the industry map sees it. No engine types.
/// Amounts are units; a product's are for one item at its default design.
/// </summary>
public sealed record IndustryMapItem(string Id, string Name, IndustryMapKind Kind)
{
    /// <summary>One line under the name: the sector, the tech it needs.</summary>
    public string Detail { get; init; } = "";
    public IndustryMapFamily Family { get; init; }
    /// <summary>The product group (engines, weapons, ...); empty for goods.</summary>
    public string Group { get; init; } = "";
    public IReadOnlyDictionary<string, double> Inputs { get; init; } = new Dictionary<string, double>();
    /// <summary>Inputs a design can take but does not by default (a tank's carbon fibre).</summary>
    public IReadOnlyList<string> OptionalInputs { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, double> ByProducts { get; init; } = new Dictionary<string, double>();
    /// <summary>Units a batch makes. 0 with inputs: a side process (<see cref="IsProcess"/>).</summary>
    public double Output { get; init; } = 1;
    public double Points { get; init; }
    /// <summary>kWh a batch (or one product) draws; for a good with no recipe, its embodied energy a unit.</summary>
    public double Energy { get; init; }
    /// <summary>The data sets no energy, so the game works it out from the points.</summary>
    public bool EnergyFollowsPoints { get; init; }
    /// <summary>kg a unit.</summary>
    public double Mass { get; init; } = 1;
    /// <summary>What a side process gives back, in words, when it is not in <see cref="ByProducts"/>.</summary>
    public string Returns { get; init; } = "";

    /// <summary>A mineral, dug up; false for a good with no recipe that comes from the air, salvage or waste.</summary>
    public bool Mined { get; init; }

    public bool IsProduct => Kind == IndustryMapKind.Product;
    /// <summary>A recipe that makes nothing of its own: electrolysis, sifting, recycling.</summary>
    public bool IsProcess => !IsProduct && Inputs.Count > 0 && Output <= 0;
    /// <summary>Nothing goes into it: the end of every breakdown.</summary>
    public bool IsLeaf => Inputs.Count == 0 || Output <= 0;
}

/// <summary>A use of goods that is in no recipe: a colony's needs, propellant, a ship's hull.</summary>
/// <param name="PickOne">The designer picks one of the goods; otherwise all are used.</param>
public sealed record IndustryMapUse(string Name, IReadOnlyList<string> Goods, string Note = "", bool Hull = false, bool PickOne = false);

/// <summary>An armour material, which ship supports are made of too.</summary>
public sealed record IndustryMapPlate(string Name, string GoodId, double DensityKgM3, double YieldMPa);

public sealed record IndustryMapInput(
    IReadOnlyList<IndustryMapItem> Items,
    IReadOnlyList<IndustryMapUse> Uses,
    IReadOnlyList<IndustryMapPlate> Plates,
    IReadOnlyList<string> Failed);

/// <summary>What one kg of an item takes, over its whole chain.</summary>
/// <param name="Reach">How many products need it, directly or through a part.</param>
public sealed record IndustryMapCost(double RawKg, double EnergyKWh, double Points, int Reach,
    IReadOnlyDictionary<string, double> Raw, IReadOnlyDictionary<string, double> EnergyBy, IReadOnlyDictionary<string, double> PointsBy);

/// <summary>A box on the flow map. <paramref name="Id"/> is an item's, or a group's or a use's (<see cref="IndustryMapGraph.EndId"/>).</summary>
public sealed record IndustryMapNode(string Id, string Name, int Column, float X, float Y);

/// <param name="Share">Of the recipe's mass, 0 to 1.</param>
/// <param name="Use">Not a recipe but a <see cref="IndustryMapUse"/>.</param>
public sealed record IndustryMapEdge(string From, string To, double Share, bool Use);

/// <summary>One row of the recipe grid: a group, an item (with the others whose recipe is the same) or a hull use.</summary>
public sealed record IndustryMapRow(string Label, string Id, bool Header, bool Open, bool PickOne, IReadOnlyList<string> Alike, IReadOnlyDictionary<string, double> Shares);

/// <summary>A block of the breakdown: how far in, and its top and height as shares of the whole.</summary>
public sealed record IndustryMapBlock(string Id, int Level, double Top, double Share);

public sealed record IndustryMapCheck(string Title, IReadOnlyList<(string Id, string Text)> Lines);

/// <summary>
/// The industry map behind the dev window: which goods go into what, what each costs over its whole chain, and how
/// they lay out. Holds what-if edits; the game's data is never touched.
/// </summary>
public sealed class IndustryMapGraph
{
    public const float NodeWidth = 148f;
    public const float NodeHeight = 26f;
    public const float ColumnStep = 196f;
    public const float RowStep = 42f;
    const string EndPrefix = "end:";

    readonly Dictionary<string, IndustryMapItem> _base;
    readonly Dictionary<string, IndustryMapItem> _items;
    readonly Dictionary<string, IndustryMapCost> _baseCosts;
    Dictionary<string, IndustryMapCost> _costs;
    readonly Dictionary<string, int> _depth = new(StringComparer.Ordinal);
    readonly Dictionary<string, IndustryMapNode> _nodes = new(StringComparer.Ordinal);

    public IReadOnlyList<IndustryMapUse> Uses { get; }
    public IReadOnlyList<IndustryMapPlate> Plates { get; }
    /// <summary>Templates whose costs could not be worked out, with why.</summary>
    public IReadOnlyList<string> Failed { get; }
    public IReadOnlyList<IndustryMapItem> Products { get; private set; } = Array.Empty<IndustryMapItem>();
    /// <summary>Product groups in the order the data first names them.</summary>
    public IReadOnlyList<string> Groups { get; }
    public IReadOnlyCollection<IndustryMapNode> Nodes => _nodes.Values;
    public IReadOnlyList<IndustryMapEdge> Edges { get; private set; } = Array.Empty<IndustryMapEdge>();
    public int Columns { get; private set; }
    public float Height { get; private set; }

    public IndustryMapGraph(IndustryMapInput input)
    {
        _base = new Dictionary<string, IndustryMapItem>(StringComparer.Ordinal);
        foreach (var item in input.Items)
            _base[item.Id] = item;
        _items = new Dictionary<string, IndustryMapItem>(_base, StringComparer.Ordinal);
        Plates = input.Plates;
        Failed = input.Failed;
        Uses = input.Uses.Select(u => u with { Goods = u.Goods.Where(_base.ContainsKey).Distinct().ToList() }).Where(u => u.Goods.Count > 0).ToList();
        Groups = _base.Values.Where(i => i.IsProduct).Select(i => i.Group).Distinct().ToList();
        _baseCosts = _costs = Analyse();
        RefreshEdges();
        LayOut();
    }

    public IEnumerable<IndustryMapItem> Items => _items.Values;
    public IEnumerable<IndustryMapItem> Goods => _items.Values.Where(i => !i.IsProduct && !i.IsProcess);
    public IEnumerable<IndustryMapItem> Processes => _items.Values.Where(i => i.IsProcess);
    public IndustryMapItem? Find(string? id) => id != null && _items.TryGetValue(id, out var item) ? item : null;
    public IndustryMapItem? Original(string id) => _base.GetValueOrDefault(id);
    public IndustryMapNode? Node(string? id) => id != null && _nodes.TryGetValue(id, out var node) ? node : null;
    public IndustryMapCost Cost(string id) => _costs[id];
    public IndustryMapCost OriginalCost(string id) => _baseCosts[id];

    /// <summary>The flow map's box for a product group or a use.</summary>
    public static string EndId(string name) => EndPrefix + name;
    public static string? EndName(string? id) => id != null && id.StartsWith(EndPrefix, StringComparison.Ordinal) ? id[EndPrefix.Length..] : null;
    public IndustryMapUse? Use(string? id) => EndName(id) is { } name && !Groups.Contains(name) ? Uses.FirstOrDefault(u => u.Name == name) : null;
    public IEnumerable<IndustryMapItem> InGroup(string group) => Products.Where(p => p.Group == group);
    public string NameOf(string id) => EndName(id) ?? Find(id)?.Name ?? id;

    /// <summary>The flow map's box that shows <paramref name="id"/>: its own, or its group's for a product.</summary>
    public string? NodeIdOf(string? id)
        => id == null ? null : _nodes.ContainsKey(id) ? id : Find(id) is { IsProduct: true } p ? EndId(p.Group) : null;

    /// <summary>Each input's share of the recipe's mass, largest first.</summary>
    public List<(string Id, double Share)> Shares(string id)
    {
        if (Find(id) is not { } item)
            return new List<(string, double)>();
        var kg = item.Inputs.Where(i => i.Value > 0).Select(i => (Id: i.Key, Kg: i.Value * MassOf(i.Key))).Where(i => i.Kg > 0).ToList();
        double total = kg.Sum(i => i.Kg);
        return kg.Select(i => (i.Id, i.Kg / total)).OrderByDescending(i => i.Item2).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Everything that takes <paramref name="id"/> directly.</summary>
    public IEnumerable<IndustryMapItem> Consumers(string id) => _items.Values.Where(i => i.Inputs.TryGetValue(id, out double n) && n > 0);

    double MassOf(string id) => _items.TryGetValue(id, out var item) ? item.Mass : 1;

    // ---- what-if edits ----

    public bool Edited => _items.Any(i => !ReferenceEquals(i.Value, _base[i.Key]));
    public IEnumerable<IndustryMapItem> EditedItems => _items.Values.Where(i => IsEdited(i.Id));
    public bool IsEdited(string id) => _items.TryGetValue(id, out var item) && !ReferenceEquals(item, _base[id]);

    public void SetInput(string id, string inputId, double amount)
        => Change(id, item => item with { Inputs = item.Inputs.ToDictionary(i => i.Key, i => i.Key == inputId ? amount : i.Value) }, amount);

    public void SetOutput(string id, double output)
    {
        if (output > 0)
            Change(id, item => item with { Output = output }, output);
    }

    /// <summary>Energy the data leaves to the points moves with them, unless it was typed over.</summary>
    public void SetPoints(string id, double points)
        => Change(id, item => item with { Points = points, Energy = item.Energy == PointEnergy(item) ? PointEnergy(item with { Points = points }) : item.Energy }, points);

    /// <summary>The energy that goes with the item's points when the data sets none.</summary>
    double PointEnergy(IndustryMapItem item)
        => item.EnergyFollowsPoints && _base[item.Id] is { Points: > 0 } was ? was.Energy * (item.Points / was.Points) : _base[item.Id].Energy;

    public void SetEnergy(string id, double energy) => Change(id, item => item with { Energy = energy }, energy);

    public void Reset(string id)
    {
        _items[id] = _base[id];
        Refresh();
    }

    public void ResetAll()
    {
        foreach (var (id, item) in _base)
            _items[id] = item;
        Refresh();
    }

    void Change(string id, Func<IndustryMapItem, IndustryMapItem> change, double value)
    {
        if (!_items.TryGetValue(id, out var item) || !double.IsFinite(value) || value < 0)
            return;
        var next = change(item);
        var was = _base[id];
        // Typed back to what it was: no longer an edit.
        bool same = next.Output == was.Output && next.Points == was.Points && next.Energy == was.Energy
                    && next.Inputs.All(i => i.Value == was.Inputs[i.Key]);
        _items[id] = same ? was : next;
        Refresh();
    }

    void Refresh()
    {
        _costs = Analyse();
        RefreshEdges();
    }

    /// <summary>The edited values as JSON, keyed as in the mod files. A product's inputs are shares of its mass, its build points those of its default design.</summary>
    public string EditsJson()
    {
        static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var parts = new List<string>();
        foreach (var item in EditedItems)
        {
            var was = _base[item.Id];
            var lines = new List<string>();
            var inputs = item.Inputs.Where(i => i.Value != was.Inputs[i.Key])
                .Select(i => "      " + Quote(i.Key) + ": " + (item.IsProduct ? Quote("[Mass] * " + Num(i.Value * MassOf(i.Key) / item.Mass)) : Num(i.Value))).ToList();
            if (inputs.Count > 0)
                lines.Add("    " + Quote(item.IsProduct ? "ResourceCost" : "ResourceCosts") + ": {\n" + string.Join(",\n", inputs) + "\n    }");
            if (item.Output != was.Output)
                lines.Add("    \"OutputAmount\": " + Num(item.Output));
            if (item.Points != was.Points)
                lines.Add("    " + (item.IsProduct ? "\"BuildPointCost\": " : "\"IndustryPointCosts\": ") + Num(item.Points));
            if (item.Energy != PointEnergy(item))
                lines.Add("    " + (item.IsLeaf ? "\"ExtractionEnergy\": " : "\"EnergyCost\": ") + Num(item.Energy));
            parts.Add("  " + Quote(item.Id) + ": {\n" + string.Join(",\n", lines) + "\n  }");
        }
        return "{\n" + string.Join(",\n", parts) + "\n}";
    }

    // ---- costs ----

    /// <summary>Per unit: how much of every good is needed, itself included. A recipe cycle counts the repeat as nothing, as EmbodiedEnergy does.</summary>
    Dictionary<string, double> Need(string id, Dictionary<string, Dictionary<string, double>> memo, HashSet<string> path)
    {
        if (memo.TryGetValue(id, out var known))
            return known;
        if (!path.Add(id))
            return new Dictionary<string, double>();
        var need = new Dictionary<string, double>(StringComparer.Ordinal) { [id] = 1 };
        var item = _items[id];
        if (!item.IsLeaf)
            foreach (var (inputId, amount) in item.Inputs)
            {
                if (amount <= 0 || !_items.ContainsKey(inputId))
                    continue;
                foreach (var (deep, n) in Need(inputId, memo, path))
                    need[deep] = need.GetValueOrDefault(deep) + n * amount / item.Output;
            }
        path.Remove(id);
        return memo[id] = need;
    }

    Dictionary<string, IndustryMapCost> Analyse()
    {
        Products = _items.Values.Where(i => i.IsProduct).ToList();
        var memo = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var id in _items.Keys)
            Need(id, memo, new HashSet<string>(StringComparer.Ordinal));
        var reach = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var product in Products)
            foreach (var id in memo[product.Id].Keys)
                if (id != product.Id)
                    reach[id] = reach.GetValueOrDefault(id) + 1;

        var costs = new Dictionary<string, IndustryMapCost>(StringComparer.Ordinal);
        foreach (var item in _items.Values)
        {
            double mass = item.Mass > 0 ? item.Mass : 1;
            var raw = new Dictionary<string, double>(StringComparer.Ordinal);
            var energy = new Dictionary<string, double>(StringComparer.Ordinal);
            var points = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (id, n) in memo[item.Id])
            {
                var part = _items[id];
                if (part.IsLeaf)
                {
                    raw[id] = n * part.Mass / mass;
                    // A side process has inputs and no output, so nothing to spread its energy over.
                    energy[id] = part.IsProcess ? 0 : n * part.Energy / mass;
                    continue;
                }
                energy[id] = n * part.Energy / part.Output / mass;
                points[id] = n * part.Points / part.Output / mass;
            }
            costs[item.Id] = new IndustryMapCost(raw.Values.Sum(), energy.Values.Sum(), points.Values.Sum(), reach.GetValueOrDefault(item.Id), raw, energy, points);
        }
        return costs;
    }

    // ---- flow map ----

    void RefreshEdges()
    {
        var edges = new List<IndustryMapEdge>();
        foreach (var good in Goods)
            edges.AddRange(Shares(good.Id).Where(s => _items.ContainsKey(s.Id)).Select(s => new IndustryMapEdge(s.Id, good.Id, s.Share, false)));
        foreach (var group in Groups)
            edges.AddRange(GroupShares(group, false).Where(s => _items.ContainsKey(s.Key)).Select(s => new IndustryMapEdge(s.Key, EndId(group), s.Value, false)));
        foreach (var use in Uses)
            edges.AddRange(use.Goods.Select(g => new IndustryMapEdge(g, EndId(use.Name), 0.12, true)));
        Edges = edges;
    }

    int Depth(string id, HashSet<string> path)
    {
        if (_depth.TryGetValue(id, out int known))
            return known;
        if (!path.Add(id))
            return 0;
        int depth = 0;
        if (Find(id) is { IsLeaf: false } item)
            foreach (var input in item.Inputs.Keys)
                depth = Math.Max(depth, Depth(input, path) + 1);
        path.Remove(id);
        return _depth[id] = depth;
    }

    /// <summary>Goods in a column by how many stages made them, the ends in the last; rows sorted toward what they join to.</summary>
    void LayOut()
    {
        var joined = Edges.SelectMany(e => new[] { e.From, e.To }).ToHashSet(StringComparer.Ordinal);
        foreach (var good in Goods)
            Depth(good.Id, new HashSet<string>(StringComparer.Ordinal));
        var linked = Goods.Where(g => joined.Contains(g.Id)).ToList();
        int last = linked.Count == 0 ? 0 : linked.Max(g => _depth[g.Id]) + 1;
        Columns = last + 1;
        var columns = Enumerable.Range(0, Columns).Select(_ => new List<string>()).ToList();
        foreach (var good in linked)
            columns[_depth[good.Id]].Add(good.Id);
        columns[last].AddRange(Groups.Concat(Uses.Select(u => u.Name)).Select(EndId));

        Height = columns.Max(c => c.Count) * RowStep;
        var y = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var column in columns)
            for (int i = 0; i < column.Count; i++)
                y[column[i]] = (i + 0.5f) * Height / column.Count;
        var links = new Dictionary<string, List<(string Other, float Weight)>>(StringComparer.Ordinal);
        foreach (var edge in Edges)
        {
            float weight = 0.15f + (float)edge.Share;
            foreach (var (one, other) in new[] { (edge.From, edge.To), (edge.To, edge.From) })
            {
                if (!links.TryGetValue(one, out var list))
                    links[one] = list = new List<(string, float)>();
                list.Add((other, weight));
            }
        }
        for (int pass = 0; pass < 14; pass++)
            foreach (var column in pass % 2 == 0 ? Enumerable.Reverse(columns) : columns)
            {
                foreach (var id in column)
                    if (links.TryGetValue(id, out var list))
                        y[id] = list.Sum(l => y[l.Other] * l.Weight) / list.Sum(l => l.Weight);
                column.Sort((a, b) => y[a] != y[b] ? y[a].CompareTo(y[b]) : string.CompareOrdinal(a, b));
                float edge = -RowStep * 0.5f;
                foreach (var id in column)
                    edge = y[id] = Math.Max(y[id], edge + RowStep);
                edge = Height + RowStep * 0.5f;
                for (int i = column.Count - 1; i >= 0; i--)
                    edge = y[column[i]] = Math.Min(y[column[i]], edge - RowStep);
            }
        for (int c = 0; c < columns.Count; c++)
            foreach (var id in columns[c])
                _nodes[id] = new IndustryMapNode(id, NameOf(id), c, c * ColumnStep, y[id] - NodeHeight * 0.5f);
    }

    /// <summary>The boxes that <paramref name="id"/> is made from (<paramref name="up"/>) or ends up in, itself included.</summary>
    public HashSet<string> Trace(string id, bool up)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        var next = new Stack<string>(seen);
        while (next.Count > 0)
        {
            var at = next.Pop();
            foreach (var edge in Edges)
                if ((up ? edge.To : edge.From) == at && seen.Add(up ? edge.From : edge.To))
                    next.Push(up ? edge.From : edge.To);
        }
        return seen;
    }

    // ---- recipe grid ----

    static Dictionary<string, double> Normalised(IEnumerable<KeyValuePair<string, double>> shares)
    {
        var kept = shares.Where(s => s.Value > 0).ToList();
        double total = kept.Sum(s => s.Value);
        return kept.ToDictionary(s => s.Key, s => s.Value / total);
    }

    Dictionary<string, double> RowShares(string id, bool raw)
        => raw ? Normalised(Cost(id).Raw) : Shares(id).ToDictionary(s => s.Id, s => s.Share);

    /// <summary>The average recipe of a product group: every product counts the same, whatever its size.</summary>
    Dictionary<string, double> GroupShares(string group, bool raw)
        => Normalised(InGroup(group).SelectMany(p => RowShares(p.Id, raw)).GroupBy(s => s.Key).Select(g => new KeyValuePair<string, double>(g.Key, g.Sum(s => s.Value))));

    /// <summary>Products by group, with the items of the <paramref name="open"/> groups, then the ship hull's uses.</summary>
    public List<IndustryMapRow> ProductRows(bool raw, IReadOnlySet<string> open)
    {
        var rows = new List<IndustryMapRow>();
        foreach (var group in Groups)
        {
            rows.Add(new IndustryMapRow(group, EndId(group), true, open.Contains(group), false, Array.Empty<string>(), GroupShares(group, raw)));
            if (!open.Contains(group))
                continue;
            foreach (var same in InGroup(group).GroupBy(p => RecipeKey(RowShares(p.Id, raw))))
            {
                var first = same.First();
                var alike = same.Skip(1).Select(p => p.Name).ToList();
                rows.Add(new IndustryMapRow(alike.Count == 0 ? first.Name : $"{first.Name} and {alike.Count} alike", first.Id, false, false, false, alike, RowShares(first.Id, raw)));
            }
        }
        if (!raw)
            foreach (var use in Uses.Where(u => u.Hull))
                rows.Add(new IndustryMapRow(use.Name, EndId(use.Name), true, false, use.PickOne, Array.Empty<string>(), use.Goods.ToDictionary(g => g, _ => 1.0 / use.Goods.Count)));
        return rows;
    }

    public List<IndustryMapRow> GoodRows(bool raw)
        => Goods.Where(g => !g.IsLeaf).OrderBy(g => _depth[g.Id]).ThenBy(g => g.Family).ThenBy(g => g.Name, StringComparer.Ordinal)
            .Select(g => new IndustryMapRow(g.Name, g.Id, false, false, false, Array.Empty<string>(), RowShares(g.Id, raw))).ToList();

    /// <summary>The inputs the rows use, families together, and within one the most used first.</summary>
    public List<string> ColumnsOf(IEnumerable<IndustryMapRow> rows)
        => rows.SelectMany(r => r.Shares).GroupBy(s => s.Key).OrderBy(g => FamilyOf(g.Key)).ThenByDescending(g => g.Sum(s => s.Value))
            .ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();

    public IndustryMapFamily FamilyOf(string id) => Find(id)?.Family ?? IndustryMapFamily.Metals;

    static string RecipeKey(IEnumerable<KeyValuePair<string, double>> shares)
        => string.Join(',', shares.Select(s => s.Key + Math.Round(s.Value * 100).ToString(CultureInfo.InvariantCulture)).OrderBy(s => s, StringComparer.Ordinal));

    // ---- breakdown ----

    /// <summary>What <paramref name="id"/> is made of, stage by stage, as blocks sized by mass.</summary>
    public List<IndustryMapBlock> Breakdown(string id)
    {
        var blocks = new List<IndustryMapBlock>();
        var path = new HashSet<string>(StringComparer.Ordinal);
        void Add(string at, int level, double top, double share)
        {
            blocks.Add(new IndustryMapBlock(at, level, top, share));
            if (Find(at) is not { IsLeaf: false } || !path.Add(at))
                return;
            foreach (var (input, part) in Shares(at))
            {
                Add(input, level + 1, top, share * part);
                top += share * part;
            }
            path.Remove(at);
        }
        Add(id, 0, 0, 1);
        return blocks;
    }

    // ---- checks ----

    /// <summary>Oddities found by rule. Some will be deliberate.</summary>
    public List<IndustryMapCheck> Checks()
    {
        static string Percent(double v) => (v * 100).ToString(v >= 0.1 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%";
        var checks = new List<IndustryMapCheck>();
        var used = Uses.SelectMany(u => u.Goods).ToHashSet(StringComparer.Ordinal);
        // Goods with neither a recipe nor a use are by-products and salvage (scrap, waste water): nothing to report.
        var takers = Goods.ToDictionary(g => g.Id, g => _items.Values.Where(i => !i.IsProcess && (i.Inputs.ContainsKey(g.Id) || i.OptionalInputs.Contains(g.Id))).ToList());
        checks.Add(new IndustryMapCheck("Goods nothing uses", Goods
            .Where(g => takers[g.Id].Count == 0 && !used.Contains(g.Id) && (!g.IsLeaf || g.Mined))
            .Select(g => (g.Id, g.Name + ": no recipe or product takes it")).ToList()));
        checks.Add(new IndustryMapCheck("Goods with a single use", Goods.Where(g => takers[g.Id].Count == 1 && !used.Contains(g.Id))
            .Select(g => (g.Id, g.Name + ": only in " + takers[g.Id][0].Name + (takers[g.Id][0].OptionalInputs.Contains(g.Id) ? ", an option that is off by default" : ""))).ToList()));
        checks.Add(new IndustryMapCheck("Products whose inputs don't match their mass", Products
            .Select(p => (p, Ratio: p.Inputs.Sum(i => i.Value * MassOf(i.Key)) / Math.Max(p.Mass, 1e-9)))
            .Where(p => Math.Abs(p.Ratio - 1) > 0.05).OrderBy(p => p.Ratio)
            .Select(p => (p.p.Id, p.p.Name + ": takes " + Percent(p.Ratio) + " of its own mass")).ToList()));
        checks.Add(new IndustryMapCheck("Products with the same recipe", Products.GroupBy(p => RecipeKey(RowShares(p.Id, false))).Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Count()).Select(g => (g.First().Id, string.Join(", ", g.Select(p => p.Name)))).ToList()));
        checks.Add(new IndustryMapCheck("Goods most products need", Goods.Where(g => !g.IsLeaf).OrderByDescending(g => Cost(g.Id).Reach).Take(6)
            .Select(g => (g.Id, $"{g.Name}: {Cost(g.Id).Reach} of {Products.Count} products")).ToList()));
        checks.Add(new IndustryMapCheck("Recipes that lose or gain a lot of mass", Goods.Where(g => !g.IsLeaf)
            .Select(g => (g, Ratio: (g.Output * g.Mass + g.ByProducts.Sum(b => b.Value * MassOf(b.Key))) / Math.Max(g.Inputs.Sum(i => i.Value * MassOf(i.Key)), 1e-9)))
            .Where(g => g.Ratio < 0.9 || g.Ratio > 1.02).OrderBy(g => g.Ratio)
            .Select(g => (g.g.Id, g.g.Name + ": " + Percent(g.Ratio) + " of the input comes out")).ToList()));
        if (Failed.Count > 0)
            checks.Add(new IndustryMapCheck("Templates that could not be worked out", Failed.Select(f => ("", f)).ToList()));
        return checks;
    }
}
