using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// Cargo planes 1222: a colony's goods flown to other colonies on its body (<see cref="CargoPlaneFlightsView"/>), drawn as cargo
/// plane silhouettes on the great circle between the two sites, with a fading contrail and a faint line of the route
/// (<see cref="CargoPlane"/>, timed by <see cref="CargoPlaneSchedule"/>). Nothing is drawn once every plane is home, or while the
/// body is too small on screen.
/// </summary>
public class CargoPlaneIcon : Icon
{
    static readonly SDL.Color PlaneColour = new() { R = 235, G = 235, B = 225, A = 255 };
    static readonly SDL.Color RouteColour = new() { R = 200, G = 200, B = 210, A = 50 };
    const int RouteSegments = 24;

    readonly CargoPlaneFlightsView _view;
    readonly Func<int, IPosition?> _positionOf;
    readonly Func<DateTime?> _clock;

    /// <param name="position">The sending colony.</param>
    /// <param name="view">Its flights.</param>
    /// <param name="positionOf">Where an entity on this map is (the other colony, the body), or null.</param>
    /// <param name="clock">The map's game time now.</param>
    public CargoPlaneIcon(IPosition position, CargoPlaneFlightsView view, Func<int, IPosition?> positionOf, Func<DateTime?> clock) : base(position)
    {
        _view = view;
        _positionOf = positionOf;
        _clock = clock;
        DrawShapes = Array.Empty<Shape>();
        OnPhysicsUpdate();
    }

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {
        var here = camera.ViewCoordinateV2_m(WorldPosition_m);
        ViewScreenPos = new SDL.Point { X = Camera.SaturateToInt(here.X), Y = Camera.SaturateToInt(here.Y) };
        var shapes = new List<Shape>();
        if (_clock() is { } now)
        {
            foreach (var flight in _view.Flights)
                AddFlight(shapes, flight, now, camera);
        }
        DrawShapes = shapes.ToArray();
    }

    void AddFlight(List<Shape> shapes, CargoPlaneFlightView flight, DateTime now, Camera camera)
    {
        if (_positionOf(flight.ToColonyId) is not { } to || _positionOf(flight.PlanetId) is not { } planet)
            return;
        var centre = planet.AbsolutePosition;
        var a = WorldPosition_m;
        var b = to.AbsolutePosition;
        double radius = flight.PlanetRadiusM > 0 ? flight.PlanetRadiusM : (a - centre).Length();
        double pxPerM = camera.ViewDistanceAt(Distance.MToAU(1), centre);
        if (radius * pxPerM < CargoPlane.MinBodyRadiusPx)
            return;

        bool anyUp = false;
        int up = 0;
        double sumX = 0, sumY = 0;
        double lengthPx = CargoPlane.DrawnLengthPx(pxPerM);
        for (int i = 0; i < flight.Planes; i++)
        {
            if (CargoPlaneSchedule.Phase(flight.StartedAt, flight.LegS, flight.Planes, flight.RoundTrips, i, now) is not { } phase)
                continue;
            anyUp = true;
            Vector2 Screen(double along) => camera.ViewCoordinateV2_m(CargoPlane.ArcPoint(centre, a, b, along, radius));
            var at = Screen(phase.Along);
            up++;
            sumX += at.X;
            sumY += at.Y;

            // Contrail: fading out behind the plane.
            var trail = CargoPlane.ContrailAlongs(phase.Along, phase.Returning);
            for (int s = 0; s < trail.Length - 1; s++)
            {
                byte alpha = (byte)(140 * (1 - (double)s / (trail.Length - 1)));
                shapes.Add(new Shape { Points = new[] { Screen(trail[s]), Screen(trail[s + 1]) }, Color = new SDL.Color { R = 230, G = 230, B = 235, A = alpha } });
            }

            // The plane, nose the way it is flying.
            double step = phase.Returning ? -0.01 : 0.01;
            var behind = Screen(Math.Clamp(phase.Along - step, 0, 1));
            var ahead = Screen(Math.Clamp(phase.Along + step, 0, 1));
            var heading = new Vector2(ahead.X - behind.X, ahead.Y - behind.Y);
            shapes.Add(new Shape { Points = CargoPlane.Silhouette(Screen(phase.Along), heading, lengthPx), Color = PlaneColour });
        }

        if (!anyUp)
            return;
        // Map animation sounds 1222: the flight's drone, heard from where its planes are.
        Audio.MapSoundScene.Shared.Report(new Audio.MapSoundEmitter(Audio.MapSoundKind.CargoPlanes,
            ((long)flight.FromColonyId << 32) ^ flight.ToColonyId ^ flight.StartedAt.Ticks, sumX / up, sumY / up, radius * pxPerM) { Count = up });
        // The route, faint, while any of the move's planes is up.
        var route = new Vector2[RouteSegments + 1];
        for (int s = 0; s <= RouteSegments; s++)
            route[s] = camera.ViewCoordinateV2_m(CargoPlane.ArcPoint(centre, a, b, (double)s / RouteSegments, radius));
        shapes.Insert(0, new Shape { Points = route, Color = RouteColour });
    }
}
