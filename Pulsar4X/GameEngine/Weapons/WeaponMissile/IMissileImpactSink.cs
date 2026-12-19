using System.Runtime.CompilerServices;
using Pulsar4X.Engine;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Receives every missile detonation. Missile code never applies damage itself: the default sink,
    /// <see cref="DamageMissileImpactSink"/>, hands the hits to <see cref="Game.Damage"/>. Another sink can be plugged
    /// in per game through <see cref="MissileImpactSinks.Register"/>.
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

    /// <summary>The sink each game sends missile detonations to. Unregistered games use <see cref="DamageMissileImpactSink"/>.</summary>
    public static class MissileImpactSinks
    {
        static readonly ConditionalWeakTable<Game, IMissileImpactSink> Sinks = new();

        public static void Register(Game game, IMissileImpactSink sink)
        {
            Sinks.AddOrUpdate(game, sink);
        }

        public static IMissileImpactSink For(Game game)
        {
            return Sinks.GetValue(game, g => new DamageMissileImpactSink(g));
        }
    }
}
