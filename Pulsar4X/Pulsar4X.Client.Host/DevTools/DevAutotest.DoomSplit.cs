using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the splitting doom asteroid, Ellie before and after a 10 Mt contact burst (<see cref="DoomSplitScript"/>).</summary>
        public const string DoomSplitFlag = "--dev-autotest-doom-split";

        static bool DoomSplitFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DoomSplitFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The asteroid-1218 job's shots. The Doom Asteroid Impact start, a day of tracking, then Ellie's card and map (before);
        /// a 10 Mt contact burst splits her through the fracture interface; then the map at a few zooms with every piece and its
        /// chance on its label, the largest piece's card with the piece list, the debris cloud's card and disc, and the same a few
        /// days later as the chances firm up (after). Each piece's chance is logged.
        /// </summary>
        IEnumerable<int> DoomSplitScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log("Starting the doom asteroid impact test start (Warp Tech Start, Ellie 3 days out)");
            var activation = lifecycle.QuickstartDoomImpactStart(12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            var ellie = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<DoomsdayAsteroidDB>()).Single();
            var system = (StarSystem)ellie.Manager!;
            if (!ellie.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
            var earth = system.TryGetEntityById(doom.TargetBodyId, out var e) ? e : throw new InvalidOperationException("no target");
            int rootId = ellie.Id;

            yield return SettleFrames;
            StepTo(game, game.TimePulse.GameGlobalDateTime.AddDays(1));
            yield return SettleFrames;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false); // the approach briefing would cover the card
            void LogClient(string when)
            {
                var snap = _state.GameClient?.Galaxy.GetSystem(activation.SystemId);
                Log($"{when}: client snapshot has {snap?.Entities.Count() ?? -1} entities, {snap?.Entities.Count(x => x.HasView<DoomBodyView>()) ?? -1} doom bodies, "
                    + $"{snap?.Entities.Count(x => x.HasView<DebrisCloudView>()) ?? -1} clouds; Ellie there {snap?.GetEntity(ellie.Id) != null}; "
                    + $"faction {lifecycle.Faction?.Id}, Ellie detected by [{string.Join(",", doom.DetectedBy.Keys)}], neutral-visible {system.IsEntityVisibleToFaction(ellie, lifecycle.Faction?.Id ?? -1)}");
            }
            // Ellie's sensor contact is not pushed to the client by the scan (agent-notes); push it as the split pushes its pieces.
            if (lifecycle.Faction != null)
                DoomTracking.Track(ellie, lifecycle.Faction.Id, game.TimePulse.GameGlobalDateTime);
            yield return 10;
            LogClient("A day in");
            if (!ellie.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!earth.TryGetDataBlob<PositionDB>(out var earthPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double distAU = Distance.MToAU((positionDB.AbsolutePosition - earthPositionDB.AbsolutePosition).Length());
            float wide = (float)(350 / distAU);
            Log(FormattableString.Invariant($"Ellie {2 * doom.RadiusM:0} m, {distAU * 1.495978707e8:N0} km from {doom.TargetName}, due {doom.PredictedImpactDate:yyyy-MM-dd HH:mm}; chance {DoomTracking.ChanceOf(ellie, ellie.StarSysDateTime).Chance:P2}"));

            _state.Camera.PinToEntity(ellie.Id, activation.SystemId, _state);
            _state.Camera.SetZoomLevel(wide);
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(ellie.Id, activation.SystemId));
            yield return 90;
            Shot("before-01-ellie-map-and-card");
            yield return 2;
            _state.Camera.SetZoomLevel(3e6f);
            yield return 90;
            Shot("before-02-ellie-close");
            yield return 2;

            // Ever larger contact bursts until Ellie splits (a 5.5 km rock needs far more than one warhead).
            foreach (double megatons in new[] { 100.0, 1_000, 10_000, 100_000 })
            {
                var facing = ShipFacing.GetFacing(ellie, ellie.StarSysDateTime);
                DoomAsteroidDamage.Apply(ellie, new DamageEvent[] { new BlastHit(facing.ImpactFrom(new Vector3(1, 0, 0)), megatons * 4.184e15, 0, "nuke") });
                Log(FormattableString.Invariant($"Ellie after a {megatons:N0} Mt contact burst: {(ellie.IsValid ? doom.LastHitOutcome : "split")}"));
                if (!ellie.IsValid)
                    break;
            }
            StepTo(game, game.TimePulse.GameGlobalDateTime.AddHours(1));
            yield return 10;

            List<Entity> Pieces() => system.GetAllEntitiesWithDataBlob<DoomFragmentDB>().Where(e => e.IsValid && (e.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB) ? doomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).RootId == rootId)
                .OrderByDescending(e => (e.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).MassKg).ToList();
            void LogPieces()
            {
                foreach (var p in Pieces())
                {
                    if (!p.TryGetDataBlob<DoomsdayAsteroidDB>(out var d)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
                    var c = DoomTracking.ChanceOf(p, p.StarSysDateTime);
                    Log(FormattableString.Invariant($"   {NameOf(p)}: {(p.TryGetDataBlob<DoomFragmentDB>(out var pDoomFragmentDB) ? pDoomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).Material}, {2 * d.RadiusM:0} m, chance {c.Chance:P2} (sigma {c.SigmaM / 1000:N0} km, miss {c.MissM / 1000:N0} km), {d.State}"));
                }
                foreach (var cl in system.GetAllEntitiesWithDataBlob<DebrisCloudDB>().Where(e => e.IsValid))
                {
                    if (!cl.TryGetDataBlob<DebrisCloudDB>(out var c)) throw new KeyNotFoundException(nameof(DebrisCloudDB));
                    Log(FormattableString.Invariant($"   {NameOf(cl)}: {c.TotalMassKg / 1000:N0} t, {c.DispersalMs:0.##} m/s, share {c.EarthShare:P2}, passes {c.PassageDate:yyyy-MM-dd}"));
                }
            }
            yield return SettleFrames;
            LogClient("An hour after the split");
            var pieces = Pieces();
            Log($"{pieces.Count} pieces an hour after the split:");
            LogPieces();
            if (pieces.Count == 0)
                yield break;
            var largest = pieces[0];
            var cloud = system.GetAllEntitiesWithDataBlob<DebrisCloudDB>().FirstOrDefault(e => e.IsValid);

            _state.Camera.PinToEntity(largest.Id, activation.SystemId, _state);
            _state.Camera.SetZoomLevel(wide);
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(largest.Id, activation.SystemId));
            yield return 90;
            Shot("after-01-split-map-wide-and-piece-card");
            yield return 2;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var splitComms))
                splitComms.SetActive(false); // the split briefing is in after-01; it would cover the map from here on

            // Half a day on the pieces have drifted apart; zoom so the farthest fills about a third of the screen.
            StepTo(game, game.TimePulse.GameGlobalDateTime.AddHours(12));
            yield return 10;
            LogClient("Split + 1 h + frames");
            pieces = Pieces();
            Log("Half a day later:");
            LogPieces();
            if (pieces.Count == 0)
                yield break;
            largest = pieces[0];
            if (!largest.TryGetDataBlob<PositionDB>(out var largestPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var centre = largestPositionDB.AbsolutePosition;
            double spreadAU = Distance.MToAU(pieces.Max(p => ((p.TryGetDataBlob<PositionDB>(out var pPositionDB) ? pPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition - centre).Length()));
            _state.Camera.PinToEntity(largest.Id, activation.SystemId, _state);
            _state.WindowManager.ActivateEntityCard(new EntityCardEntity(largest.Id, activation.SystemId));
            foreach (var (tag, zoom) in new[] { ("02", (float)(300 / Math.Max(spreadAU, 1e-9))), ("03", (float)(1200 / Math.Max(spreadAU, 1e-9))) })
            {
                _state.Camera.SetZoomLevel(zoom);
                yield return 90;
                Shot($"after-{tag}-pieces-close-zoom-{zoom:0e0}");
                yield return 2;
                Log(FormattableString.Invariant($"Shot after-{tag}: spread {spreadAU * 1.495978707e8:N0} km, zoom {zoom:0.###e0} px/AU"));
            }
            if (cloud != null && cloud.IsValid)
            {
                _state.Camera.PinToEntity(cloud.Id, activation.SystemId, _state);
                if (!cloud.TryGetDataBlob<DebrisCloudDB>(out var debrisCloudDB)) throw new KeyNotFoundException(nameof(DebrisCloudDB));
                _state.Camera.SetZoomLevel((float)(250 / Math.Max(Distance.MToAU(debrisCloudDB.RadiusAt(game.TimePulse.GameGlobalDateTime)), 1e-9)));
                _state.WindowManager.ActivateEntityCard(new EntityCardEntity(cloud.Id, activation.SystemId));
                yield return 90;
                Shot("after-04-debris-cloud-disc-and-card");
                yield return 2;
            }
            _state.Camera.PinToEntity(largest.Id, activation.SystemId, _state);
            _state.Camera.SetZoomLevel(wide);
            yield return 90;
            Shot("after-05-pieces-heading-for-earth-wide");
            yield return 2;
        }
    }
}
