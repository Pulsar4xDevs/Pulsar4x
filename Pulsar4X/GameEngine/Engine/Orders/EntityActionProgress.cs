using System;
using Pulsar4X.Api;
using Pulsar4X.GeoSurveys;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Storage;
using Pulsar4X.Towing;

namespace GameEngine.Engine.Orders;

/// <summary>
/// Read-only progress for a queued or running <see cref="EntityAction"/>.
/// Returns a 0..1 fraction, or null when that action type has no measurable progress.
/// </summary>
public static class EntityActionProgress
{
    public static double? TryGet(EntityAction action, DateTime now)
    {
        if (action == null)
            return null;

        return action switch
        {
            LoadGoodsAction load => load.TryGetProgress(),
            UnloadGoodsAction unload => unload.TryGetProgress(),
            WaitOrder wait => wait.TryGetProgress(now),
            CargoTransferOrder transfer => transfer.TryGetProgress(),
            WarpMoveAction warp => warp.TryGetProgress(now),
            GeoSurveyOrder geo => geo.TryGetProgress(),
            JPSurveyOrder jp => jp.TryGetProgress(),
            LowThrustTransferAction low => low.TryGetProgress(now),
            SoiTransferAction soi => soi.TryGetProgress(now),
            NewtonSimpleAction simple => simple.TryGetProgress(),
            NewtonThrustAction thrust => BurnTimeProgress(thrust, now),
            CirculariseAction circularise => circularise.TryGetProgress(),
            AerobrakeCampaignAction aerobrake => aerobrake.TryGetProgress(),
            MatchOrbitAction match => match.TryGetProgress(),
            ChangeOrbitalAltitudeAction altitude => altitude.TryGetProgress(),
            TowShipAction { Leg: { } leg } => TryGet(leg, now),
            _ => null,
        };
    }

    /// <summary>
    /// A burn starts at <see cref="EntityAction.ActionOnDate"/> and is centred on
    /// <see cref="NewtonThrustAction.NodeDateTime"/>, so it ends as far after the
    /// node as it started before it.
    /// </summary>
    static double? BurnTimeProgress(NewtonThrustAction burn, DateTime now)
    {
        DateTime start = burn.ActionOnDate;
        DateTime mid = burn.NodeDateTime;
        if (mid <= start)
            return null;
        return OrderProgress.Elapsed(start, now, mid + (mid - start));
    }
}
