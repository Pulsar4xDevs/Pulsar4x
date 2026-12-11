using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Pulsar4X.Engine;
using Pulsar4X.Events;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Receives every missile detonation. The damage model plugs in here with a small adapter registered through
    /// <see cref="MissileImpactSinks.Register"/>; missile code never applies damage itself.
    /// </summary>
    public interface IMissileImpactSink
    {
        void OnMissileDetonation(MissileDetonationResult result);
    }

    /// <summary>Ignores detonations.</summary>
    public sealed class NullMissileImpactSink : IMissileImpactSink
    {
        public void OnMissileDetonation(MissileDetonationResult result) { }
    }

    /// <summary>The default sink: publishes a game event for each detonation and applies no damage.</summary>
    public sealed class LoggingMissileImpactSink : IMissileImpactSink
    {
        readonly Game _game;

        public LoggingMissileImpactSink(Game game)
        {
            _game = game;
        }

        public void OnMissileDetonation(MissileDetonationResult result)
        {
            bool atTarget = result.Trigger == MissileDetonationTrigger.Contact || result.Trigger == MissileDetonationTrigger.Proximity;
            string message = $"Missile detonated ({result.Trigger}) {result.MissDistance_m:0.#} m from target";
            _game.Events.Publish(
                Event.Create(
                    atTarget ? EventType.TargetHit : EventType.TargetMissed,
                    result.DetonationTime,
                    message,
                    result.FactionId,
                    result.SystemId,
                    result.TargetEntityId,
                    new List<int> { result.FactionId, result.TargetFactionId }));
        }
    }

    /// <summary>The sink each game sends missile detonations to. Unregistered games use <see cref="LoggingMissileImpactSink"/>.</summary>
    public static class MissileImpactSinks
    {
        static readonly ConditionalWeakTable<Game, IMissileImpactSink> Sinks = new();

        public static void Register(Game game, IMissileImpactSink sink)
        {
            Sinks.AddOrUpdate(game, sink);
        }

        public static IMissileImpactSink For(Game game)
        {
            return Sinks.GetValue(game, g => new LoggingMissileImpactSink(g));
        }
    }
}
