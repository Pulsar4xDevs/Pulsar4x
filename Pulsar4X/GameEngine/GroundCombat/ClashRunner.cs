using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Fights clashes (<see cref="Run"/>): one window of a battle, a few hours in beats of some minutes, between groups on a
/// <see cref="BattleTerrain"/>. Pulsar decides who sees, moves, fires and hits; what a hit does is drawn from the duel tables.
/// <para>A runner reads the mod data once, when it first meets a design, and keeps it: make a new one when the data changes. Any thread
/// may run a clash, several at a time.</para>
/// </summary>
public sealed class ClashRunner
{
    /// <summary>Key in <see cref="GroupState.Ammo"/> of what a truck carries for others, in kilograms.</summary>
    public const string Supplies = "supplies";

    /// <summary>One ground design as the clash needs it.</summary>
    /// <param name="Index">Its place among the designs this runner has met.</param>
    internal sealed record Piece(int Index, string Id, bool IsPerson, double TallM, double FrontM2, double SideM2, double SpeedMs, GroundRoundBlueprint? Round,
        GroundComponentBlueprint? Gun, int Rounds, double SuppliesKg);

    /// <summary>One duel table by view (front, front hull-down, side, rear) and speed band.</summary>
    /// <param name="Worth">What a hit is worth to the shooter: 1 for one that takes the target out, half for one that only hurts or damages it.</param>
    internal sealed record Duel(DuelRow[,] Rows, double[,] Worth, bool Coarse);

    readonly ModDataStore _data;
    readonly DuelTables _tables;
    readonly DuelTableSampler _sampler;
    readonly Dictionary<string, Piece> _pieces = new();
    readonly Dictionary<(string Round, string Design), Duel> _duels = new();

    internal GroundCombatRulesBlueprint Rules { get; }
    internal GroundClashRulesBlueprint Clash { get; }

    /// <summary>Goes through the groups from last to first in every step, for the test that the order cannot matter.</summary>
    internal bool Backwards { get; init; }

    public ClashRunner(ModDataStore data, DuelTables tables, DuelTableSampler sampler)
    {
        _data = data;
        _tables = tables;
        _sampler = sampler;
        Rules = data.GroundCombatRules[CoreIds.GroundCombatRules];
        Clash = Rules.Clash ?? throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' has no {nameof(GroundCombatRulesBlueprint.Clash)}, so there are no clashes");
        if (Clash.DugInExposure.Count != 4 || Clash.DugInSuppression.Count != 4)
            throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' needs a value for each dug-in level, 0 to 3");
    }

    public ClashReport Run(ClashSetup setup) => new ClashState(this, setup).Run();

    /// <summary>What members carry when fresh: rounds by round id, and a truck's <see cref="Supplies"/>.</summary>
    public IReadOnlyDictionary<string, int> FullAmmo(IReadOnlyDictionary<string, int> members)
    {
        var ammo = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (design, count) in members)
        {
            var piece = PieceOf(design);
            if (piece.Round != null)
                ammo[piece.Round.UniqueID] = ammo.GetValueOrDefault(piece.Round.UniqueID) + count * piece.Rounds;
            else
                ammo[Supplies] = ammo.GetValueOrDefault(Supplies) + (int)(count * piece.SuppliesKg);
        }
        return ammo;
    }

    internal Piece PieceOf(string designId)
    {
        lock (_pieces)
        {
            if (_pieces.TryGetValue(designId, out var known))
                return known;
            var design = _data.GroundDesigns[designId];
            var target = GroundSceneBuilder.Build(design, _data);
            var parts = design.Components.Select(id => _data.GroundComponents[id]).ToList();
            var gun = parts.FirstOrDefault(c => c.Kind == GroundComponentKind.Gun);
            var ammunition = parts.Where(c => c.Kind == GroundComponentKind.Ammunition).ToList();

            var stations = target.Scene.Hull!.Stations;
            // The outline from abeam, or of a person from the front: along the stations.
            double Along(Func<HullStation, double> half)
                => Enumerable.Range(1, stations.Count - 1).Sum(i => (stations[i].XM - stations[i - 1].XM) * (half(stations[i]) + half(stations[i - 1])));
            double speed = target.IsPerson ? Clash.PersonSpeedMs : parts.Any(c => c.Kind == GroundComponentKind.Engine) ? Clash.VehicleSpeedMs : Clash.PushedSpeedMs;
            return _pieces[designId] = new Piece(_pieces.Count, designId, target.IsPerson,
                target.IsPerson ? stations[^1].XM : 2 * stations.Max(s => s.HalfHeightM),
                target.IsPerson ? Along(s => s.HalfWidthM) : stations.Max(s => 4 * s.HalfWidthM * s.HalfHeightM),
                Along(s => s.HalfHeightM), speed, GroundSceneBuilder.RoundOf(design, _data), gun, ammunition.Sum(c => c.Rounds),
                gun == null ? ammunition.Sum(c => c.MassKg) : 0);
        }
    }

    internal Duel DuelOf(Piece attacker, Piece defender)
    {
        var key = (attacker.Round!.UniqueID, defender.Id);
        lock (_duels)
        {
            if (_duels.TryGetValue(key, out var known))
                return known;
            var table = _tables.Get(_data.GroundDesigns[attacker.Id], _data.GroundDesigns[defender.Id], _data, _sampler)!;
            var rows = new DuelRow[4, Rules.SpeedBands.Count];
            var worth = new double[4, Rules.SpeedBands.Count];
            foreach (var row in table.Rows)
            {
                int view = row.Aspect switch { GroundAspect.Side => 2, GroundAspect.Rear => 3, _ => row.Exposure == GroundExposure.Open ? 0 : 1 };
                rows[view, row.SpeedBand] = row;
                worth[view, row.SpeedBand] = (row.ShareWithAny(GroundCondition.Out)
                    + row.ShareWithAny(GroundCondition.Out | GroundCondition.CrewHurt | GroundCondition.WeaponOut | GroundCondition.MobilityOut)) / 2;
            }
            return _duels[key] = new Duel(rows, worth, table.Coarse);
        }
    }
}
