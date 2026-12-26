using System;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>The tow line on the system map, from a tug to the hull behind it, while either is selected (docs/design/towing.md).
    /// At its true length of a hundred metres or so: it shows once the map is zoomed in to the ships.</summary>
    internal static class TowLineOverlay
    {
        internal static void Draw(IntPtr renderer, Camera camera, GlobalUIState state, string systemId)
        {
            var primary = state.PrimaryEntity;
            if (primary == null || primary.StarSystemId != systemId || state.GameClient?.Galaxy is not { } galaxy
                || galaxy.GetSystem(systemId) is not { } system || system.GetEntity(primary.Id) is not { } selected
                || selected.GetView<TowView>() is not { } tow || (tow.TowingEntityId ?? tow.TowedByEntityId) is not { } otherId
                || system.GetEntity(otherId) is not { } other)
                return;
            var now = MapDisplayClock.Shared.Now(galaxy.Time);
            var a = camera.ViewCoordinate_m(selected.AbsolutePositionM(system, now));
            var b = camera.ViewCoordinate_m(other.AbsolutePositionM(system, now));
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            SDL.SetRenderDrawColor(renderer, 255, 200, 110, 200);
            DrawPrimitive.RenderLineClipped(renderer, camera, a.X, a.Y, b.X, b.Y);
        }
    }
}
