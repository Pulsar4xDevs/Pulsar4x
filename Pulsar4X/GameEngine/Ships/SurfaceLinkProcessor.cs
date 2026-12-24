using System;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Ships;

/// <summary>Runs each station's surface link (<see cref="SurfaceLink.Run"/>) every hour.</summary>
public class SurfaceLinkProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromHours(1);

    public TimeSpan FirstRunOffset => TimeSpan.FromMinutes(30);

    public Type GetParameterType => typeof(SurfaceLinkDB);

    public void Init(Game game)
    {
    }

    public void ProcessEntity(Entity entity, int deltaSeconds) => SurfaceLink.Run(entity, deltaSeconds);

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var links = manager.GetAllDataBlobsOfType<SurfaceLinkDB>();
        // As CargoTransferProcessor: deltaSeconds is only the last sub-step, so each link is paid for the time since its own last pass.
        DateTime now = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
        foreach (var link in links)
        {
            double seconds = link.PaidUpTo == default ? 0 : (now - link.PaidUpTo).TotalSeconds;
            link.PaidUpTo = now;
            SurfaceLink.Run(link.OwningEntity!, seconds);
        }
        return links.Count;
    }
}
