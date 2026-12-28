using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Storage;

/// <summary>
/// Prefab drop pods exit 1219: what the system map needs to draw drop pods leaving a ship and falling to the colony below
/// (<see cref="DropPodExitView"/>). Visual only: the transfer processor notes each pass of a drop (<see cref="Note"/>) on the ship that
/// drops (<see cref="DropPodDropsDB"/>), and nothing reads that back but the view.
/// <para>
/// The stream: <see cref="DropPodStreamView.Drawn"/> pods (one per pod, at most <see cref="MaxDrawn"/>) leave one every
/// <see cref="DropPodStreamView.GapS"/> of game time from the drop's start, each falling for <see cref="DropPodStreamView.FlightS"/>
/// (<see cref="Timing"/>; the client draws each pod by DropPodCapsule.Fall). The gap is the drop's time over the pods, so pods keep leaving while it runs; each falls for two gaps, so
/// two are usually in the air, and the last is still falling for a while after the drop has landed.
/// </para>
/// </summary>
public static class DropPodExits
{
    /// <summary>The most pods drawn for one drop (a 12-pod facility, or several smaller ones).</summary>
    public const int MaxDrawn = 12;

    /// <summary>Shortest game time between two pods leaving, seconds.</summary>
    public const double MinGapS = 20;

    /// <summary>Longest game time between two pods leaving, seconds.</summary>
    public const double MaxGapS = 3600;

    /// <summary>Shortest fall from the ship to the air or the ground, game seconds.</summary>
    public const double MinFlightS = 600;

    /// <summary>Longest fall, game seconds.</summary>
    public const double MaxFlightS = 2 * MaxGapS;

    /// <summary>
    /// The gap between pods leaving and each pod's fall (game seconds) for <paramref name="drawn"/> pods dropped over
    /// <paramref name="durationS"/>: the gap the drop's time over the pods (<see cref="MinGapS"/> to <see cref="MaxGapS"/>), the fall
    /// two gaps (<see cref="MinFlightS"/> to <see cref="MaxFlightS"/>).
    /// </summary>
    public static (double GapS, double FlightS) Timing(int drawn, double durationS)
    {
        double gap = Math.Clamp(double.IsFinite(durationS) && durationS > 0 ? durationS / Math.Max(1, drawn) : MinGapS, MinGapS, MaxGapS);
        return (gap, Math.Clamp(2 * gap, MinFlightS, MaxFlightS));
    }

    /// <summary>When the last of a stream's pods is down: its start, the gaps before the last pod leaves, and its fall.</summary>
    public static DateTime EndOf(DateTime startedAt, int drawn, double gapS, double flightS)
        => startedAt + TimeSpan.FromSeconds(Math.Max(0, drawn - 1) * gapS + flightS);

    /// <summary>
    /// The transfer processor's note of one pass of a drop (pods going down on the drop pod way from <paramref name="from"/>): the
    /// drop's start, its latest pass, its pods and how far it has got, on <paramref name="from"/>'s <see cref="DropPodDropsDB"/>. Done
    /// when no drop pod is left to go. <paramref name="podRateKgS"/> is the drop pod rate, for a first guess at the drop's time.
    /// </summary>
    internal static void Note(Entity from, Entity to, CargoTransferLine transfer, SurfaceLaunch.Leg leg, double podRateKgS)
    {
        var data = transfer.TransferData;
        var held = from == data.PrimaryEntity ? data.EscroHeldInPrimary : data.EscroHeldInSecondary;
        double totalKg = 0, leftKg = 0;
        int pods = 0;
        var manifest = new List<CargoManifestLine>();
        foreach (var (item, amount) in data.OrderedToTransfer)
        {
            if (!DropPods.IsDropPod(item))
                continue;
            totalKg += Math.Abs(amount) * item.MassPerUnit;
            pods += (int)Math.Min(int.MaxValue / 2, DropPods.PodsFor(item, Math.Abs(amount)));
            manifest.Add(new CargoManifestLine(item.Name, Math.Abs(amount), Math.Abs(amount) * (double)item.MassPerUnit, false));
        }
        for (int i = 0; i < held.Count; i++)
            if (DropPods.IsDropPod(held[i].item))
                leftKg += Math.Max(0, held[i].mass);
        if (pods <= 0 || !(totalKg > 0))
            return;
        double progress = leftKg <= 0 ? 1 : Math.Clamp((totalKg - leftKg + transfer.CarriedWork_kg) / totalKg, 0, 0.999);

        if (!from.TryGetDataBlob<DropPodDropsDB>(out var drops))
        {
            drops = new DropPodDropsDB();
            from.SetDataBlob(drops);
        }
        var now = from.StarSysDateTime;
        drops.Note(to.Id, now, pods, progress, leg.Atmosphere, podRateKgS > 0 ? totalKg / podRateKgS : double.NaN, manifest);
    }

    /// <summary>
    /// True when <paramref name="ship"/>'s running transfer drops only drop pods down on the drop pod way (better than its shuttles):
    /// the pods fly themselves (<see cref="ViewOf"/>), so the map draws no cargo shuttles for it.
    /// </summary>
    internal static bool DropsPodsOnly(Entity ship, CargoTransferDataDB data, SurfaceLaunch.Leg leg)
    {
        var partner = data.PrimaryEntity == ship ? data.SecondaryEntity : data.PrimaryEntity;
        if (partner == null || data.OrderedToTransfer.Count == 0 || !ship.TryGetDataBlob<CargoStorageDB>(out var store))
            return false;
        // A positive amount goes into the primary end. Anything coming up to the ship is flown by shuttles, drop pods or not.
        foreach (var (item, amount) in data.OrderedToTransfer)
            if (!DropPods.IsDropPod(item) || (amount != 0 && amount > 0 == (data.PrimaryEntity == ship)))
                return false;
        return DropPods.EndRate(ship, store, ship, partner, leg) > SurfaceLaunch.EndRate(ship, store, ship, partner, leg);
    }

    /// <summary>
    /// <paramref name="ship"/>'s drop pod streams still in the air now, or null when none: each noted drop (<see cref="Note"/>) that is
    /// running (its transfer still on, to that colony) or done, until its last pod is down (<see cref="EndOf"/>). A drop given up
    /// half way is not shown.
    /// </summary>
    internal static DropPodExitView? ViewOf(Entity ship)
    {
        if (!ship.TryGetDataBlob<DropPodDropsDB>(out var drops) || drops.Drops.Count == 0)
            return null;
        var now = ship.StarSysDateTime;
        // Concurrent transfers 1222: every partner this ship is running a transfer with.
        var runningTo = new HashSet<int>();
        if (ship.TryGetDataBlob<CargoTransferDB>(out var transfer))
            foreach (var line in transfer.Lines)
                if (line.TransferData is { PrimaryEntity: { } p, SecondaryEntity: { } s })
                    runningTo.Add((p == ship ? s : p).Id);
        List<DropPodStreamView>? streams = null;
        foreach (var drop in drops.Drops)
        {
            if (!drop.Done && !runningTo.Contains(drop.ColonyId))
                continue;
            int drawn = Math.Clamp(drop.Pods, 1, MaxDrawn);
            var (gap, flight) = Timing(drawn, drop.DurationS());
            if (now >= EndOf(drop.StartedAt, drawn, gap, flight))
                continue;
            if (ship.Manager?.Game?.GlobalManager.TryGetGlobalEntityById(drop.ColonyId, out var colony) != true || colony == null || !colony.IsValid)
                continue;
            int positionId = colony.Id;
            double radius = 0;
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity is { IsValid: true } planet)
            {
                positionId = planet.Id;
                radius = planet.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
            }
            (streams ??= new()).Add(new DropPodStreamView(drop.ColonyId, positionId, radius, drop.Atmosphere, drop.Pods, drawn,
                drop.StartedAt, gap, flight, !drop.Done)
            {
                Manifest = drop.Manifest,
            });
        }
        return streams == null ? null : new DropPodExitView(streams);
    }
}

/// <summary>
/// Prefab drop pods exit 1219: the last few drops of drop pods made by a ship (or other store in orbit), newest last, for the system
/// map's drop pods leaving it (<see cref="DropPodExits"/>). Visual only: nothing in the game reads it.
/// </summary>
public class DropPodDropsDB : BaseDataBlob
{
    /// <summary>
    /// One drop onto <paramref name="ColonyId"/>: started at <paramref name="StartedAt"/>, its latest pass at <paramref name="LastAt"/>,
    /// <paramref name="Pods"/> pods, <paramref name="Progress"/> of their mass gone (1: done), onto a world with air when
    /// <paramref name="Atmosphere"/>; <paramref name="EstimateS"/> the drop's time at its rate when it started (NaN: unknown).
    /// </summary>
    public sealed record Drop(int ColonyId, DateTime StartedAt, DateTime LastAt, int Pods, double Progress, bool Atmosphere, double EstimateS)
    {
        public bool Done => Progress >= 1;

        /// <summary>What its pods carry.</summary>
        public List<CargoManifestLine> Manifest { get; init; } = new();

        /// <summary>
        /// The drop's time, seconds: start to finish once done; while it runs the first guess at its rate, or longer when the time so
        /// far over the progress (past 2 %) says so.
        /// </summary>
        public double DurationS()
        {
            double sofar = Math.Max(0, (LastAt - StartedAt).TotalSeconds);
            if (Done)
                return sofar;
            double estimate = double.IsFinite(EstimateS) ? EstimateS : 0;
            return Math.Max(estimate, Progress >= 0.02 ? sofar / Progress : sofar);
        }
    }

    /// <summary>Drops kept.</summary>
    public const int Kept = 4;

    [Newtonsoft.Json.JsonProperty]
    public List<Drop> Drops { get; private set; } = new();

    /// <summary>
    /// A pass of the drop onto <paramref name="colonyId"/>: the drop still going there (not done, not gone backwards: a new transfer
    /// starts at less) gets the pass; else a new drop starts now, unless there is nothing left to drop.
    /// </summary>
    internal void Note(int colonyId, DateTime now, int pods, double progress, bool atmosphere, double estimateS,
        List<CargoManifestLine> manifest)
    {
        for (int i = Drops.Count - 1; i >= 0; i--)
        {
            var d = Drops[i];
            if (d.ColonyId != colonyId || d.Done || progress + 1e-9 < d.Progress)
                continue;
            Drops[i] = d with { LastAt = now, Pods = pods, Progress = progress, Manifest = manifest };
            return;
        }
        // Passes after a drop is done (its transfer not yet closed) start nothing.
        if (progress >= 1)
            return;
        Drops.Add(new Drop(colonyId, now, now, pods, progress, atmosphere, estimateS) { Manifest = manifest });
        while (Drops.Count > Kept)
            Drops.RemoveAt(0);
    }

    public override object Clone()
    {
        var clone = new DropPodDropsDB();
        clone.Drops.AddRange(Drops);
        return clone;
    }
}
