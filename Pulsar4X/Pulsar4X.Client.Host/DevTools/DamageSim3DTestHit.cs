using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    /// <summary>
    /// "DamageSim3D test hit (dev)" in the Hit Replay viewer: three made-up hits on a real ship of the loaded game, resolved by the
    /// packaged DamageSim3D engine with a full replay, so the 3D X-ray can be seen without a fight. A fresh engine, no prior
    /// state, nothing applied: the ship, its saved damage state and the replay store are not touched. Viewer only.
    /// </summary>
    public static class DamageSim3DTestHit
    {
        public const string EngineId = "damagesim3d";

        /// <summary>The last <see cref="Run"/>'s result and its wall time (scene preparation and resolve), for the dev autotest's log.</summary>
        public static DamageResult? LastResult { get; private set; }

        public static TimeSpan LastWallTime { get; private set; }

        /// <summary>
        /// The ship it shoots at: the local player's ship with the most component slots, else any ship's; null when there is none.
        /// </summary>
        public static Entity? PickShip(Game game)
        {
            var ships = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Where(s => s.TryGetDataBlob<ComponentInstancesDB>(out var c) && c.BySlot.Count > 0)
                .ToList();
            return ships.Where(s => s.FactionOwnerID == game.LocalHumanFactionId).Concat(ships)
                .OrderByDescending(s => s.FactionOwnerID == game.LocalHumanFactionId)
                .ThenByDescending(s => s.GetDataBlob<ComponentInstancesDB>().BySlot.Count)
                .ThenBy(s => s.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// The hits (ship frame, aimed at points along the hull's length): a 0.5 kg slug at 15 km/s from port, a 0.7 kg slug at
        /// 6 km/s from fore, port and above, and a 3 kg armour-piercing shell with a 1 kg TNT burst at 2 km/s from aft and starboard.
        /// </summary>
        public static IReadOnlyList<DamageEvent> Hits(double lengthM)
        {
            static ImpactGeometry at(double x, Vec3d dir) => new(null, new Vec3d(x, 0, 0) - dir * 1000, dir);
            var port = new Vec3d(0, -1, 0);
            var oblique = new Vec3d(-0.6, -0.75, -0.3).Normalized();
            var aft = new Vec3d(0.5, 0.85, 0.15).Normalized();
            return new DamageEvent[]
            {
                new KineticHit(at(lengthM * 0.15, port), 0.5, port * 15000, SourceId: "dev-test-railgun"),
                new KineticHit(at(-lengthM * 0.1, oblique), 0.71, oblique * 6000, SourceId: "dev-test-railgun"),
                new KineticHit(at(-lengthM * 0.3, aft), 3, aft * 2000, SourceId: "dev-test-aphe") { InternalBurst = new InternalBurstSpec(4.184e6, 0.0002, 120) },
            };
        }

        /// <summary>
        /// Resolves <see cref="Hits"/> on <paramref name="ship"/> with the DamageSim3D engine and returns the replay record, or
        /// null and why not (the plugin is missing, the engine declined the scene).
        /// </summary>
        /// <param name="hits">The hits, ship frame; null for <see cref="Hits"/>.</param>
        public static DamageReplayRecord? Run(Game game, Entity ship, long sequence, out string? problem, IReadOnlyList<DamageEvent>? hits = null)
        {
            problem = null;
            if (!game.Damage.Registry.TryGet(EngineId, out _))
            {
                problem = "The DamageSim3D plugin is not loaded (damage-engines/damagesim3d beside the game).";
                return null;
            }
            var scene = ShipSceneBuilder.Build(ship);
            var plan = DamageReplayRecord.SnapshotOf(scene);
            hits ??= Hits(plan.WidthM);
            var engine = game.Damage.Registry.Create(EngineId, new DamageEngineContext(new Dictionary<string, string>(), 1, null));
            DamageResult result;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var prepared = engine.PrepareScene(scene, null))
                result = engine.Resolve(prepared, new DamageBatch(ship.Id.ToString(), 1, hits, ship.StarSysDateTime),
                    new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)));
            LastWallTime = watch.Elapsed;
            LastResult = result;
            if (result.Status == DamageStatus.Failed || result.Replay == null)
            {
                problem = $"DamageSim3D gave no replay: {result.Status} {result.Message}";
                return null;
            }
            var after = result.Components.ToDictionary(c => c.SlotId, c => c, StringComparer.Ordinal);
            var slots = (scene.Modules ?? Array.Empty<SceneModule>())
                .Select(m => after.TryGetValue(m.SlotId, out var c)
                    ? new DamageReplaySlot(m.SlotId, m.Name, 1f, c.NewHealth, c.Destroyed)
                    : new DamageReplaySlot(m.SlotId, m.Name, 1f, 1f, false))
                .ToList();
            string name = ship.TryGetDataBlob<NameDB>(out var n) ? n.OwnersName : ship.Id.ToString();
            return new DamageReplayRecord(sequence, ship.StarSysDateTime, ship.Id, $"[DEV TEST] {name}", ship.FactionOwnerID, result.EngineId,
                result.Status, result.Message, plan, hits.Select(DamageReplayRecord.ImpactOf).ToList(), result.Replay, slots,
                slots.Count(s => s.HealthAfter < 1f && !s.Destroyed), slots.Count(s => s.Destroyed), false,
                "Three made-up hits resolved by DamageSim3D, as if the ship were undamaged. Nothing was applied to the ship.");
        }
    }
}
