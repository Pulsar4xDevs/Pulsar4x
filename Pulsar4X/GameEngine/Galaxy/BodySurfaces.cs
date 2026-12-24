using System;
using System.Collections.Generic;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Names;

namespace Pulsar4X.Galaxy
{
    /// <summary>
    /// A body's generated surface (<see cref="BodySurface"/>, in Pulsar4X.Api so the client runs the same generator) from its
    /// data: the params the projector sends to the client, and a cached surface for the engine's own readers.
    /// </summary>
    public static class BodySurfaces
    {
        /// <summary>The body's surface inputs. A blueprint body (Sol's) is seeded by its name; a generated one by the game's master
        /// seed and its id.</summary>
        public static BodySurfaceParams ParamsFor(Entity body)
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            double radius = body.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
            body.TryGetDataBlob<AtmosphereDB>(out var air);
            string name = body.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : body.Id.ToString();
            int masterSeed = body.Manager?.Game?.Settings.MasterSeed ?? 0;
            int seed = info.FromBlueprint ? BodySurfaceSeeds.ByName(name) : BodySurfaceSeeds.ByGame(masterSeed, body.Id);

            var style = info.BodyType switch
            {
                BodyType.GasGiant or BodyType.GasDwarf => SurfaceStyle.GasGiant,
                BodyType.IceGiant => SurfaceStyle.IceGiant,
                BodyType.Asteroid or BodyType.Comet => SurfaceStyle.Small,
                _ => SurfaceStyle.Rocky,
            };
            double tectonics = info.Tectonics switch
            {
                TectonicActivity.Dead => 0,
                TectonicActivity.Minor => 0.33,
                TectonicActivity.EarthLike => 0.66,
                TectonicActivity.Major => 1,
                _ => 0.3,
            };
            double hydro = air != null && air.Hydrosphere ? (double)air.HydrosphereExtent : 0;
            return new BodySurfaceParams(seed, style, radius, info.Albedo.Percent,
                air?.SurfaceTemperature ?? info.BaseTemperature, air?.Pressure ?? 0, hydro, tectonics, info.AtmosphericDust,
                IronShare(body));
        }

        // Iron's share of the crust minerals by amount, 0 when the body has none or the game has no iron.
        static double IronShare(Entity body)
        {
            if (!body.TryGetDataBlob<MineralsDB>(out var minerals) || minerals.Minerals == null || minerals.Minerals.Count == 0)
                return 0;
            var game = body.Manager?.Game;
            if (game?.StartingGameData == null || !game.StartingGameData.Minerals.TryGetValue("iron", out var iron))
                return 0;
            double total = 0, ironAmount = 0;
            foreach (var (id, deposit) in minerals.Minerals)
            {
                double amount = deposit.HalfOriginalAmount; // the original amount: mining must not change the look
                total += amount;
                if (id == iron.ID)
                    ironAmount += amount;
            }
            return total > 0 ? ironAmount / total : 0;
        }

        static readonly object s_lock = new();
        static readonly Dictionary<(BodySurfaceParams, string?), BodySurface> s_cache = new();
        static readonly Dictionary<string, SurfaceMask?> s_masks = new();
        const int CacheCap = 64;

        /// <summary>The body's surface, built once per distinct params and mask and cached (a handful of milliseconds to build).
        /// A blueprint mask (Earth's) decides land and sea; a missing or unreadable one is logged once and left out.</summary>
        public static BodySurface SurfaceFor(Entity body)
        {
            string? mask = body.TryGetDataBlob<SystemBodyInfoDB>(out var info) ? info.SurfaceMask : null;
            return SurfaceFor(ParamsFor(body), mask);
        }

        public static BodySurface SurfaceFor(BodySurfaceParams p, string? maskPath = null)
        {
            lock (s_lock)
            {
                if (s_cache.TryGetValue((p, maskPath), out var cached))
                    return cached;
            }
            var surface = new BodySurface(p, MaskAt(maskPath));
            lock (s_lock)
            {
                if (s_cache.Count >= CacheCap)
                    s_cache.Clear();
                s_cache[(p, maskPath)] = surface;
            }
            return surface;
        }

        /// <summary>The mask at <paramref name="path"/>, read once; null (with one log line) when it is missing or unreadable.</summary>
        public static SurfaceMask? MaskAt(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            lock (s_lock)
            {
                if (s_masks.TryGetValue(path, out var known))
                    return known;
            }
            var mask = SurfaceMask.Load(path, out var problem);
            if (mask == null)
                Console.WriteLine($"Body surface mask {path}: {problem}; land and sea come from the generated surface instead.");
            lock (s_lock)
                s_masks[path] = mask;
            return mask;
        }
    }
}
