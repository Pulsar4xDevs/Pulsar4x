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
            Log($"Starting {DoomScenario}");
            var activation = lifecycle.QuickstartScenario(DoomScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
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
                .Where(c => c.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity?.Id == doom.TargetBodyId)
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
                Log(FormattableString.Invariant($"   section: {e.EnergyMt:N0} Mt, sea {e.WaterDepthM:0} m, rock at the floor {e.RockImpactSpeedMs:0} m/s, crater {e.FinalDiameterM:0} m x {e.FinalDepthM:0} m, regolith {e.RegolithM:0.0} m; {e.Invalid}"));
            viewer.AutotestShowRecord(slice);
            viewer.AutotestShowTab("Section");
            yield return SettleFrames;
            Shot("b04-earth-slice");
            yield return 2;
        }
    }
}
