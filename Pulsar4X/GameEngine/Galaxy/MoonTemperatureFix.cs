using Pulsar4X.Engine;
using Pulsar4X.Orbits;

namespace Pulsar4X.Galaxy
{
    /// <summary>
    /// A save made before 20 Dec 2026 gave every moon from the system files a base temperature from its orbit around its
    /// planet as if that were its distance from the sun (Luna 5,481 C, Phobos 36,599 C), so its colony cost and housing
    /// room were wrong. <see cref="AfterLoad"/> recomputes the base temperature of every body that does not orbit a star
    /// from its planet's orbit (<see cref="SystemBodyFactory.RecalculateBaseTemperature"/>). Planets are left alone.
    /// Colony cost and room are worked out from the temperature when asked, so nothing else needs redoing.
    /// </summary>
    public static class MoonTemperatureFix
    {
        internal static void AfterLoad(Game game)
        {
            foreach (var system in game.Systems)
            {
                foreach (var body in system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
                {
                    if (!body.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent == null
                        || orbit.Parent.HasDataBlob<StarInfoDB>())
                        continue;
                    SystemBodyFactory.RecalculateBaseTemperature(body);
                }
            }
        }
    }
}
