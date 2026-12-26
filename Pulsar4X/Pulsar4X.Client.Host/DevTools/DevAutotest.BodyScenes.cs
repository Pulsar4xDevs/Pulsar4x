using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: DamageSim3D's body scenes in the Hit Replay viewer (<see cref="BodyScenesScript"/>).</summary>
        public const string BodyScenesFlag = "--dev-autotest-body-scenes";

        public static bool BodyScenesFrom(string[] args) => args.Any(a => string.Equals(a, BodyScenesFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// DamageSim3D's body scenes (<see cref="BodyScenesFlag"/>), on the Doom Asteroid Impact start: a 50 kg railgun slug at 15 km/s on
        /// Ellie (the site's Hit Replay with the whole rock's AsteroidHit line), a 200 m rock at 17 km/s on Earth's largest colony (its
        /// Cross-section tab), then Ellie's impact now (the doom replay's Section tab: the Earth slice's GroundImpact cut).
        /// </summary>
        IEnumerable<int> BodyScenesScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log("Starting the doom asteroid impact test start (Warp Tech Start, Ellie 3 days out)");
            var activation = lifecycle.QuickstartDoomImpactStart(12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            game.Damage.Replays.CaptureAll = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            var doom = game.Systems.SelectMany(s => s.GetAllDataBlobsOfType<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>()).Single();
            var rock = doom.OwningEntity!;
            yield return 30;

            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            yield return SettleFrames;
            Pulsar4X.Damage.DamageReplayRecord Newest() => game.Damage.Replays.Snapshot().Last();

            // 1. A railgun slug on Ellie.
            var impact = Pulsar4X.Damage.ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Pulsar4X.Orbital.Vector3(1, 0, 0));
            var slug = new KineticHit(impact, 50, new Vec3d(-15000, 0, 0), SourceId: "railgun");
            game.Damage.ResolveAndApply(rock, new DamageEvent[] { slug }, null, "Railgun");
            var hit = Newest();
            Log($"Asteroid hit: {hit.Summary}");
            Log(FormattableString.Invariant($"   Ellie: {doom.State}, last {doom.LastHitOutcome}, mass {doom.MassKg:G4} kg, integrity {doom.Integrity:P4}, delta-v {doom.DeflectionDeltaVMs * 1000:G3} mm/s"));
            viewer.AutotestShowRecord(hit);
            yield return SettleFrames;
            viewer.AutotestSetStep(-1);
            yield return SettleFrames;
            Shot("b01-asteroid-hit");
            yield return 2;

            // 2. A 200 m rock on Earth's largest colony: its cross-section.
            var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
                .Where(c => (c.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).PlanetEntity?.Id == doom.TargetBodyId)
                .OrderByDescending(c => c.TryGetDataBlob<ComponentInstancesDB>(out var ci) ? ci.BySlot.Count : 0).First();
            var o = Pulsar4X.Colonies.Impact.ColonyImpact.Run(colony, new Pulsar4X.Colonies.Impact.ColonyImpactSpec("200 m rock on the colony centre", 200, 17000, 0, 0),
                new Pulsar4X.Colonies.Impact.ColonyImpactOptions { Apply = false });
            var colonyRecord = game.Damage.Replays.Snapshot().Single(r => r.Sequence == o.ReplaySequence);
            var s = colonyRecord.Cinematic?.Section;
            Log(FormattableString.Invariant($"Colony impact on {NameOf(colony)}: crater {o.Crater}; section ")
                + (s == null ? "none" : FormattableString.Invariant($"{s.FinalDiameterM:0} m x {s.FinalDepthM:0} m, regolith {s.RegolithM:0.0} m, {s.Columns}x{s.Rows}")));
            viewer.AutotestShowRecord(colonyRecord);
            viewer.AutotestShowTab("Cross-section");
            yield return SettleFrames;
            Shot("b02-colony-cross-section");
            yield return 2;
            viewer.AutotestShowTab("Impact");
            yield return SettleFrames;
            viewer.AutotestCinematicAt(colonyRecord.Cinematic!.TotalS);
            yield return SettleFrames;
            Shot("b03-colony-cinematic-end");
            yield return 2;

            // 3. Ellie hits Earth now: the Earth slice.
            bool struck = Pulsar4X.DoomAsteroid.DoomAsteroidProcessor.Impact(rock);
            var slice = Newest();
            var e = slice.Cinematic?.Section;
            Log($"Impact {(struck ? "made" : "refused")}: {slice.Summary}");
            if (e != null)
                Log(FormattableString.Invariant($"   section: {e.EnergyMt:N0} Mt, sea {e.WaterDepthM:0} m, rock at the floor {e.RockImpactSpeedMs:0} m/s, crater {e.FinalDiameterM:0} m x {e.FinalDepthM:0} m, regolith {e.RegolithM:0.0} m; water cavity {e.WaterTransientDiameterM:0} m x {e.WaterTransientDepthM:0} m{(e.WaterCavityReachesSeaFloor ? " (to the floor)" : "")}, rim wave {e.RimWaveAmplitudeM:0} m at {e.RimWavePeakRadiusM:0} m, collapse wave {e.CollapseWaveAmplitudeM:0} m; {e.Invalid}"));
            viewer.AutotestShowRecord(slice);
            viewer.AutotestShowTab("Section");
            yield return SettleFrames;
            Shot("b04-earth-slice");
            yield return 2;

            // 4. The same rock into the sea: the scenario's impact point is on land, so the cut is worked out again for the deepest
            // sea point found on a grid of the target's generated surface (EarthImpactSlice.Section, the doom strike's own call), and
            // put on the impact replay's cinematic for the Section tab. Dev autotest only: the game's outcome is unchanged.
            var targetBody = game.Systems.SelectMany(sy => sy.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()).First(b => b.Id == doom.TargetBodyId);
            var surf = Pulsar4X.Colonies.Impact.ColonyImpact.SurfaceOf(targetBody);
            double bestDepth = 0, bestLat = 0, bestLon = 0;
            if (surf != null)
                for (double lat = -80; lat <= 80; lat += 2)
                    for (double lon = -180; lon < 180; lon += 2)
                    {
                        var u = Pulsar4X.Colonies.ColonySites.Up(lat, lon);
                        double d = surf.SampleAt(u.X, u.Y, u.Z).WaterDepthM;
                        if (d > bestDepth) { bestDepth = d; bestLat = lat; bestLon = lon; }
                    }
            if (!targetBody.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
            double radius = massVolumeDB.RadiusInM;
            if (!targetBody.TryGetDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.SystemBodyInfoDB));
            double gravity = systemBodyInfoDB.Gravity;
            var approach = Pulsar4X.DoomAsteroid.DoomAsteroidStrike.Approach(rock, targetBody, doom);
            double density = doom.MassKg / (4.0 / 3.0 * Math.PI * doom.RadiusM * doom.RadiusM * doom.RadiusM);
            var rockSpec = new Pulsar4X.Colonies.Impact.ColonyImpactSpec(NameOf(rock), 2 * doom.RadiusM, doom.ImpactSpeedMs, 0, 0, approach.AngleDeg, density);
            var seaUp = Pulsar4X.Colonies.ColonySites.Up(bestLat, bestLon);
            double seaRegolith = surf == null ? 0 : Math.Clamp(surf.SampleAt(seaUp.X, seaUp.Y, seaUp.Z).RegolithDepthM, 0, 1000);
            var sea = Pulsar4X.DoomAsteroid.EarthImpactSlice.Section(rockSpec, approach.FromBearingDeg, radius, gravity, bestDepth, seaRegolith);
            Log(FormattableString.Invariant($"Sea cut: {2 * doom.RadiusM / 1000:0.##} km rock at {doom.ImpactSpeedMs / 1000:0.#} km/s, {approach.AngleDeg:0} degrees, sea point lat {bestLat} lon {bestLon}, {bestDepth:0} m of sea; {sea.EnergyMt:N0} Mt, rock at the floor {sea.RockImpactSpeedMs:0} m/s, crater {sea.FinalDiameterM:0} m x {sea.FinalDepthM:0} m; water cavity {sea.WaterTransientDiameterM:0} m x {sea.WaterTransientDepthM:0} m{(sea.WaterCavityReachesSeaFloor ? " (to the floor)" : "")}, rim wave {sea.RimWaveAmplitudeM:0} m at {sea.RimWavePeakRadiusM:0} m, collapse wave {sea.CollapseWaveAmplitudeM:0} m"));
            if (slice.Cinematic is { } cine)
                typeof(Pulsar4X.Colonies.Impact.ImpactCinematic).GetProperty(nameof(Pulsar4X.Colonies.Impact.ImpactCinematic.Section))!.SetValue(cine, sea);
            viewer.AutotestShowRecord(slice);
            viewer.AutotestShowTab("Section");
            yield return SettleFrames;
            Shot("b05-earth-sea-slice");
            yield return 2;
        }
    }
}
