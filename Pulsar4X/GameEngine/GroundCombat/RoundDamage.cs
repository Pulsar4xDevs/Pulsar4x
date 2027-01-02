using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What the rounds of a weapon on the sliders of the kit designer do to some units of the game data, from the duel tables that battles draw
/// from. New tables take a while, so they are made on another thread once the sliders rest, and a round is not ready until then.
/// </summary>
internal sealed class RoundDamage
{
    /// <summary>The designs shot at, with a name short enough for the head of a column. One that a mod has taken out is left out.</summary>
    static readonly (string Design, string Label)[] _targets =
    {
        ("rifle-soldier", "Soldier"), ("supply-truck", "Truck"), ("troop-carrier", "Carrier"), ("tank", "Tank"),
    };

    /// <summary>How long the sliders have to rest before new tables are made.</summary>
    const int RestMs = 150;

    const GroundCondition AnyHarm = GroundCondition.WeaponOut | GroundCondition.MobilityOut | GroundCondition.TrackOut | GroundCondition.HarvesterOut | GroundCondition.ProcessorOut | GroundCondition.CrewHurt | GroundCondition.Out | GroundCondition.Catastrophic;

    /// <param name="On">By target, then by speed band.</param>
    sealed record Measured(GroundDamageShareView[][] On, bool Coarse, string Problem);

    sealed record Job(HashSet<string> Keys, CancellationTokenSource Cancel, Task Task);

    readonly GroundCombatService _service;
    readonly object _lock = new();
    readonly Dictionary<string, Measured> _measured = new();
    /// <summary>By faction: what each is waiting for.</summary>
    readonly Dictionary<int, Job> _jobs = new();
    /// <summary>What has been measured is of this runner's data and damage engine.</summary>
    ClashRunner? _runner;

    public RoundDamage(GroundCombatService service) => _service = service;

    /// <summary>For tests: new tables wait for this before they are made, so a test can look while they are not ready.</summary>
    internal Task? HoldForTest { get; set; }

    internal static List<GroundDamageTargetView> Targets(ClashRunner runner)
        => _targets.Where(t => runner.Data.GroundDesigns.ContainsKey(t.Design)).Select(t => new GroundDamageTargetView(t.Label, runner.Data.GroundDesigns[t.Design].Name)).ToList();

    /// <summary>What decides a round's tables. The rest of it may change without new ones.</summary>
    internal static string KeyOf(GroundRoundBlueprint round) => JsonConvert.SerializeObject(new { round.UniqueID, round.CalibreMm, round.MassKg, round.MuzzleSpeedMs, round.Material, round.Beam, round.ArmourShare, round.WoundShare });

    /// <summary>What is known now of each round, in the same order. It never waits: ask again until all are ready.</summary>
    public List<GroundRoundDamageView> Of(int factionId, GroundComponentBlueprint gun, IReadOnlyList<GroundRoundBlueprint> rounds)
    {
        var runner = _service.Runner;
        GroundRoundBlueprint? FragmentOf(GroundRoundBlueprint round) => round.Burst is { } burst ? runner.Data.GroundRounds.GetValueOrDefault(burst.Fragment) : null;
        var harmful = rounds.Where(r => r.Smoke <= 0).ToList();
        lock (_lock)
        {
            if (_runner != runner)
            {
                foreach (var old in _jobs.Values)
                    old.Cancel.Cancel();
                _jobs.Clear();
                _measured.Clear();
                _runner = runner;
            }
            var missing = harmful.Concat(harmful.Select(FragmentOf).OfType<GroundRoundBlueprint>()).DistinctBy(KeyOf).Where(r => !_measured.ContainsKey(KeyOf(r))).ToList();
            var job = _jobs.GetValueOrDefault(factionId);
            if (missing.Count > 0 && (job == null || job.Task.IsCompleted || missing.Any(r => !job.Keys.Contains(KeyOf(r)))))
            {
                job?.Cancel.Cancel();
                var cancel = new CancellationTokenSource();
                _jobs[factionId] = new Job(missing.Select(KeyOf).ToHashSet(), cancel, Task.Run(() => Work(runner, missing, cancel.Token)));
            }
            return rounds.Select(r => ViewOf(runner, gun, r, FragmentOf(r))).ToList();
        }
    }

    async Task Work(ClashRunner runner, List<GroundRoundBlueprint> rounds, CancellationToken cancel)
    {
        try
        {
            await Task.Delay(RestMs, cancel);
            if (HoldForTest is { } hold)
                await hold.WaitAsync(cancel);
            // As many at a time as keep all the sampler's workers busy: each waits on a thread for its cells, one for each speed band.
            using var turns = new SemaphoreSlim(1 + runner.Sampler.Threads / runner.Rules.SpeedBands.Count);
            await Task.WhenAll(rounds.Select(round => Measure(runner, round, turns, cancel)));
        }
        catch (OperationCanceledException)
        {
            // The sliders have moved on.
        }
    }

    /// <summary>Hits from ahead on targets in the open, in every speed band. Each round is shown as soon as it is ready.</summary>
    async Task Measure(ClashRunner runner, GroundRoundBlueprint round, SemaphoreSlim turns, CancellationToken cancel)
    {
        async Task<DuelFront> On(GroundDesignBlueprint design)
        {
            await turns.WaitAsync(cancel);
            try
            {
                return await Task.Run(() => _service.TestFront(round, design, cancel), cancel);
            }
            finally
            {
                turns.Release();
            }
        }

        Measured measured;
        try
        {
            var fronts = await Task.WhenAll(_targets.Select(t => runner.Data.GroundDesigns.GetValueOrDefault(t.Design)).OfType<GroundDesignBlueprint>().Select(On));
            measured = new Measured(fronts.Select(f => f.Rows.Select(row => new GroundDamageShareView(row.ShareWithAny(GroundCondition.Out),
                row.ShareWithAny(AnyHarm) - row.ShareWithAny(GroundCondition.Out))).ToArray()).ToArray(), fronts.Any(f => f.Coarse), "");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Kept, or it would be tried again for ever.
            measured = new Measured(Array.Empty<GroundDamageShareView[]>(), false, e.Message);
        }
        cancel.ThrowIfCancellationRequested();
        lock (_lock)
            if (_runner == runner)
                _measured[KeyOf(round)] = measured;
    }

    /// <summary>How far a burst reaches when this gun fires it: lobbed from a howitzer, straight from any other.</summary>
    internal static GroundBurstView? BurstOf(GroundComponentBlueprint gun, GroundRoundBlueprint round, GroundClashRulesBlueprint rules)
        => round.Burst is not { } burst ? null : new GroundBurstView(
            gun.Indirect ? GroundBursts.LobbedRadiusM(burst, rules) : GroundBursts.DirectRadiusM(burst, rules),
            gun.Indirect ? GroundBursts.LobbedRadiusM(burst, rules) * Math.Sqrt(GroundBursts.LobbedExposure(burst, rules, 3)) : GroundBursts.DirectRadiusM(burst, rules, 3),
            GroundBursts.BlastRadiusM(burst, rules), GroundBursts.FragmentRadiusM(burst, rules));

    GroundRoundDamageView ViewOf(ClashRunner runner, GroundComponentBlueprint gun, GroundRoundBlueprint round, GroundRoundBlueprint? fragment)
        => DamageOf(runner, gun, round, fragment) with { Burst = BurstOf(gun, round, runner.Clash) };

    GroundRoundDamageView DamageOf(ClashRunner runner, GroundComponentBlueprint gun, GroundRoundBlueprint round, GroundRoundBlueprint? fragment)
    {
        var clash = runner.Rules.Clash!;
        if (round.Smoke > 0)
            return new GroundRoundDamageView(round.UniqueID, true, Invariant($"Lays smoke and does no damage: one shell adds {round.Smoke:0} to the smoke, of 100 at most, within {clash.Smoke.ShellRadiusM:0} m of where it lands."), Array.Empty<GroundDamageRowView>());

        var notes = new List<string>();
        double reach = gun.Indirect ? gun.DirectRangeM : gun.RangeM;
        if (round.Burst is { } burst)
        {
            var burstM = BurstOf(gun, round, clash)!;
            notes.Add($"Bursts: blast radius {GroundBurstView.Metres(burstM.BlastM)}, fragment radius {GroundBurstView.Metres(burstM.FragmentsM)}.");
            if (gun.Indirect && burst.BlastKg > 0)
                notes.Add(Invariant($"Lobbed, it kills people in the open within {burstM.OpenM:0.0} m, stops vehicles within {burstM.BlastM * clash.Strike.VehicleRadiusShare:0.0} m, and wrecks a vehicle it falls on."));
            else if (burst.BlastKg > 0 && runner.Rules.Interior is { } inside)
                notes.Add(Invariant($"In a small room its blast does {inside.EnclosedBlast:0.#} times as much."));
        }
        if (round.Pellets > 1)
            notes.Add(Invariant($"A cartridge throws {round.Pellets} pellets, and the table is for one of them. Of those on a man in full view, ")
                + string.Join(", ", new[] { 10, 25, 50, 100 }.Where(m => m <= reach).Select(m => Invariant($"{ClashState.PelletsOn(round, clash.SpotAreaM2, m):0.#} hit at {m} m"))) + ".");
        if (gun.Indirect)
            notes.Add(reach > 0 ? "The table is for when it is fired straight." : "It is never fired straight.");

        var hit = _measured.GetValueOrDefault(KeyOf(round));
        var fragments = fragment == null ? null : _measured.GetValueOrDefault(KeyOf(fragment));
        if (hit == null || (fragment != null && fragments == null))
            return new GroundRoundDamageView(round.UniqueID, false, string.Join(" ", notes), Array.Empty<GroundDamageRowView>());
        if ((hit.Problem.Length > 0 ? hit.Problem : fragments?.Problem ?? "") is { Length: > 0 } problem)
            return new GroundRoundDamageView(round.UniqueID, true, string.Join(" ", notes.Append("Its damage could not be worked out: " + problem)), Array.Empty<GroundDamageRowView>());

        var rows = reach <= 0 ? new List<GroundDamageRowView>() : round.Beam != null ? BeamRows(runner, round.Beam, reach, hit) : ShotRows(runner, round, reach, hit);
        if (fragments != null && reach > 0)
            rows.Add(new GroundDamageRowView("a fragment", fragments.On.Select(t => t[0]).ToList()));
        return new GroundRoundDamageView(round.UniqueID, true, string.Join(" ", notes), rows, hit.Coarse || fragments is { Coarse: true });
    }

    /// <summary>
    /// A row for each speed band that the round is in on its way, with the distances in air as dense as Earth's, as
    /// <see cref="ClashState"/> slows it.
    /// </summary>
    static List<GroundDamageRowView> ShotRows(ClashRunner runner, GroundRoundBlueprint round, double reach, Measured hit)
    {
        var bands = runner.Rules.SpeedBands;
        double perM = ClashState.SlowingOf(round, ClashState.EarthAirKgM3, 1), from = 0;
        var rows = new List<GroundDamageRowView>();
        for (int band = 0; band < bands.Count && from < reach; band++)
        {
            double to = Math.Min(reach, -Math.Log(bands[band].FromShare) / perM);
            string upTo = to < 1000 ? Invariant($"{Metres(to)} m") : Invariant($"{to / 1000:0.0} km");
            rows.Add(new GroundDamageRowView(from == 0 ? "to " + upTo : (to < 1000 ? Invariant($"{Metres(from)}") : Invariant($"{from / 1000:0.0}")) + "-" + upTo, hit.On.Select(t => t[band]).ToList()));
            from = to;
        }
        return rows;

        static double Metres(double m) => m < 20 ? Math.Round(m) : Math.Round(m / 10) * 10;
    }

    /// <summary>
    /// A laser weakens evenly: its hits are drawn from the energy bands on both sides of what arrives (<see cref="GroundBeams.Band"/>). So a row
    /// for the muzzle and one for its range, or one for both when no less than the first band's energy gets there.
    /// </summary>
    static List<GroundDamageRowView> BeamRows(ClashRunner runner, GroundBeamBlueprint beam, double reach, Measured hit)
    {
        var bands = runner.Rules.SpeedBands;
        double arrives = Math.Exp(-beam.ExtinctionPerKm * reach / 1000);
        if (arrives >= bands[0].SampledShare)
            return new() { Row(Invariant($"to {reach:0} m"), 1) };
        return new() { Row("at 0 m", 1), Row(Invariant($"at {reach:0} m"), arrives) };

        GroundDamageRowView Row(string when, double share)
        {
            int upper = GroundBeams.Band(share, bands, 0), lower = GroundBeams.Band(share, bands, 1);
            double ofUpper = upper == lower ? 1 : (share - bands[lower].SampledShare) / (bands[upper].SampledShare - bands[lower].SampledShare), works = GroundBeams.HitShare(share, bands);
            double Mixed(double a, double b) => works * (ofUpper * a + (1 - ofUpper) * b);
            return new GroundDamageRowView(when, hit.On.Select(t => new GroundDamageShareView(Mixed(t[upper].Out, t[lower].Out), Mixed(t[upper].Hurt, t[lower].Hurt))).ToList());
        }
    }

    static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
