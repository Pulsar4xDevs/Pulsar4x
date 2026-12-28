using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>The stance list hides factions the viewer has never seen or dealt with; the space master sees all.</summary>
[TestFixture]
public class FactionStanceSeenTests : ApiTestBase
{
    FactionInfoDB Info(int factionId) => _game.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    int OtherFactionId(int viewerId)
        => _game.Factions.Keys.First(id => id != viewerId && id != _game.GameMasterFaction.Id);

    Entity BodyOwnedBy(int factionId)
    {
        var body = _game.Systems[0].GetAllEntites().First(e => e.FactionOwnerID != factionId);
        body.FactionOwnerID = factionId;
        return body;
    }

    int[] Rows(int viewerId) => _projector.ProjectStances(viewerId).Select(r => r.FactionId).ToArray();

    [Test]
    public void UnseenFaction_IsHidden()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);

        Assert.That(Rows(session.FactionId), Does.Not.Contain(otherId));
        Assert.That(Rows(otherId), Does.Not.Contain(session.FactionId));
    }

    [Test]
    public void SensorContactOnTheirEntity_ShowsTheFaction()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        var viewer = _game.Factions[session.FactionId];
        var theirs = BodyOwnedBy(otherId);

        _ = new SensorContact(viewer, theirs, _game.TimePulse.GameGlobalDateTime);

        Assert.That(Rows(session.FactionId), Does.Contain(otherId));
        Assert.That(Rows(otherId), Does.Not.Contain(session.FactionId), "seeing is one way");
    }

    [Test]
    public void TheirGrantTowardViewer_ShowsTheFaction()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);

        FactionStanceRules.SetGrant(Info(otherId), session.FactionId, FactionGrants.Trade, true);

        Assert.That(Rows(session.FactionId), Does.Contain(otherId));
    }

    [Test]
    public void StoredStanceEitherWay_ShowsTheFaction()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);

        Info(otherId).Stances[session.FactionId] = FactionStance.Hostile;
        Assert.That(Rows(session.FactionId), Does.Contain(otherId));

        Info(otherId).Stances.Remove(session.FactionId);
        Info(session.FactionId).Stances[otherId] = FactionStance.Neutral;
        Assert.That(Rows(session.FactionId), Does.Contain(otherId));
    }

    [Test]
    public void SpaceMaster_SeesUnseenFactions()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        int smId = _game.GameMasterFaction.Id;

        var rows = Rows(smId);
        Assert.That(rows, Does.Contain(session.FactionId));
        Assert.That(rows, Does.Contain(otherId));
        Assert.That(rows, Does.Not.Contain(smId));
        Assert.That(rows, Does.Not.Contain(Game.NeutralFactionId));
    }
}
