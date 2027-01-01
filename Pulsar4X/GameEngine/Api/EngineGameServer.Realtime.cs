using System;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Engine.Api
{
    /// <summary>The persistent clock (<see cref="TimePolicy.RealtimeRate"/>) and what a returning player is told they missed.</summary>
    public sealed partial class EngineGameServer
    {
        /// <summary>The admin channel or the space master, not a player's faction.</summary>
        private bool IsOperator(PlayerSession session)
            => _sessions.TryGetValue(session.SessionId, out var rec) && (rec.IsSpaceMaster || rec.IsAdmin);

        // While the persistent clock runs the game, no player has a hand on it. It asks the clock and not the policy, so a
        // persistent game opened outside its server (nobody called StartScheduler) can still be played.
        private bool RealtimeRefuses(PlayerSession session) => _game.TimePulse.RealtimeRate > 0 && !IsOperator(session);

        private void ApplyRealtimeRate(double? rate)
        {
            var tp = _game.TimePulse;
            EndSlowdown(clearReasons: true);
            ClearPauseTracking();
            tp.RealtimeSource = Clock;
            tp.RealtimeRate = rate ?? 0;
            if (rate != null)
            {
                if (tp.TickFrequency > MasterTimePulse.RealtimeStep) tp.TickFrequency = MasterTimePulse.RealtimeStep;
                tp.StartTime();
            }
            else tp.PauseTime();   // the ordinary clock is much faster: it waits for the host's Start
            BroadcastTimeChanged();
            BroadcastPauseStatus();
        }

        private void NoteWhoPlays()
        {
            if (_game.TimePulse.RealtimeRate <= 0) return;
            foreach (int id in SnapshotSubscriptions().Select(s => s.FactionId).Where(_game.IsHumanFaction))
                _game.LastPlayed[id] = _game.TimePulse.GameGlobalDateTime;
        }

        /// <summary>An absence shorter than this (real time) is a reload, not worth a summary. The summary also reaches back this much
        /// further than the last time they were seen: a connection that died silently still counted as playing for up to that long.</summary>
        public static readonly TimeSpan CatchUpMargin = TimeSpan.FromMinutes(1);

        private CatchUpSummary? BuildCatchUp(int factionId)
        {
            var tp = _game.TimePulse;
            if (tp.RealtimeRate <= 0 || !_game.LastPlayed.TryGetValue(factionId, out var last)) return null;
            var now = tp.GameGlobalDateTime;
            var margin = CatchUpMargin * tp.RealtimeRate;
            if (now - last < margin) return null;
            var from = last - margin;
            var counts = _game.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var info) && info.EventLog != null
                ? info.EventLog.GetEvents().Where(e => e.StarDate > from).GroupBy(e => e.EventType.ToString()).ToDictionary(g => g.Key, g => g.Count())
                : new();
            var start = _game.Settings.StartDateTime;
            return new CatchUpSummary(from < start ? start : from, now, counts);
        }
    }
}
