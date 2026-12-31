using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Visual docking geometry for towing: the tug sits docked behind the towed hull's stern and pushes it along
    /// the tug's heading, with thruster plumes firing aft of the tug during burns.
    /// </summary>
    public static class TowPushLayout
    {
        /// <summary>Visual coupler clearance between the tug's nose and the towed hull's stern, metres.</summary>
        public const double DockGapM = 1.5;

        /// <summary>Distance from a ship's origin to its nose (+X) in metres, from its outline or fallback radius.</summary>
        public static double NoseExtentM(IReadOnlyList<double>? hullOutlineM, double fallbackRadiusM)
        {
            if (hullOutlineM == null || hullOutlineM.Count < 2)
                return Math.Max(0, fallbackRadiusM);
            double maxX = double.NegativeInfinity;
            for (int i = 0; i + 1 < hullOutlineM.Count; i += 2)
                if (hullOutlineM[i] > maxX) maxX = hullOutlineM[i];
            return maxX > 0 ? maxX : Math.Max(0, fallbackRadiusM);
        }

        /// <summary>Distance from a ship's origin to its stern (-X) in metres, from its outline or fallback radius.</summary>
        public static double SternExtentM(IReadOnlyList<double>? hullOutlineM, double fallbackRadiusM)
        {
            if (hullOutlineM == null || hullOutlineM.Count < 2)
                return Math.Max(0, fallbackRadiusM);
            double minX = double.PositiveInfinity;
            for (int i = 0; i + 1 < hullOutlineM.Count; i += 2)
                if (hullOutlineM[i] < minX) minX = hullOutlineM[i];
            return minX < 0 ? -minX : Math.Max(0, fallbackRadiusM);
        }

        /// <summary>Centre-to-centre separation between the pushing tug and the towed hull ahead of its nose.</summary>
        public static double SeparationM(
            IReadOnlyList<double>? tugOutlineM, double tugRadiusM,
            IReadOnlyList<double>? towedOutlineM, double towedRadiusM,
            double gapM = DockGapM)
            => NoseExtentM(tugOutlineM, tugRadiusM) + SternExtentM(towedOutlineM, towedRadiusM) + Math.Max(0, gapM);

        /// <summary>World position of a towed hull docked ahead of the pushing tug along <paramref name="tugHeadingRad"/>.</summary>
        public static Vector3 DockedPositionM(
            Vector3 tugPosM,
            double tugHeadingRad,
            IReadOnlyList<double>? tugOutlineM, double tugRadiusM,
            IReadOnlyList<double>? towedOutlineM, double towedRadiusM,
            double gapM = DockGapM)
        {
            double sep = SeparationM(tugOutlineM, tugRadiusM, towedOutlineM, towedRadiusM, gapM);
            return new Vector3(
                tugPosM.X + Math.Cos(tugHeadingRad) * sep,
                tugPosM.Y + Math.Sin(tugHeadingRad) * sep,
                tugPosM.Z);
        }
    }

    /// <summary>
    /// <see cref="IPosition"/> for a hull being pushed by a tug: reads the tug's live position and drawn heading
    /// so the towed hull stays docked directly ahead of the tug's nose as the tug turns and burns.
    /// </summary>
    internal sealed class TowDockedPosition : IPosition
    {
        readonly GlobalUIState _state;
        readonly string _systemId;
        readonly int _towedId;
        readonly int _tugId;
        readonly Func<double?> _tugHeading;
        readonly IPosition _fallback;

        public TowDockedPosition(GlobalUIState state, string systemId, int towedId, int tugId, Func<double?> tugHeading, IPosition fallback)
        {
            _state = state;
            _systemId = systemId;
            _towedId = towedId;
            _tugId = tugId;
            _tugHeading = tugHeading;
            _fallback = fallback;
        }

        public Vector3 AbsolutePosition
        {
            get
            {
                if (_state.GameClient?.Galaxy is not { } galaxy || galaxy.GetSystem(_systemId) is not { } system
                    || system.GetEntity(_tugId) is not { } tug || system.GetEntity(_towedId) is not { } towed)
                    return _fallback.AbsolutePosition;
                var now = MapDisplayClock.Shared.Now(galaxy.Time);
                var tugPos = tug.AbsolutePositionM(system, now);
                double heading = _tugHeading() ?? MapHeading.Of(tug, now) ?? 0;
                return TowPushLayout.DockedPositionM(
                    tugPos,
                    heading,
                    tug.GetView<ShipView>()?.HullOutlineM,
                    tug.GetView<MassVolumeView>()?.RadiusMetres ?? 0,
                    towed.GetView<ShipView>()?.HullOutlineM,
                    towed.GetView<MassVolumeView>()?.RadiusMetres ?? 0);
            }
        }

        public Vector3 RelativePosition => AbsolutePosition;
    }
}
