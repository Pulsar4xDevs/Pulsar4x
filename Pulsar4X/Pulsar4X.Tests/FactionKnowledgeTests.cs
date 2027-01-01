using System.Collections.Generic;
using System;
using Pulsar4X.Api;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>Overlap audit M1: one rule for which factions we know (FactionKnowledge), shared by the diplomacy list and foreign hiring.</summary>
[TestFixture]
public class FactionKnowledgeTests : ApiTestBase
{
    FactionInfoDB Info(int factionId) => _game.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    int OtherFactionId(int viewerId)
        => _game.Factions.Keys.First(id => id != viewerId && id != _game.GameMasterFaction.Id);

    Entity BodyOwnedBy(int factionId)
    {
        var body = _game.Systems[0].GetAllEntites().First(e => e.FactionOwnerID != factionId);
        body.FactionOwnerID = factionId;
        return body;
    }

    int[] Rows(int viewerId) => _projector.ProjectStances(viewerId).Select(r => r.FactionId).ToArray();

    void AssertBoth(int viewerId, int otherId, bool known, string why)
    {
        Assert.That(FactionKnowledge.KnowsFaction(_game.Factions[viewerId], otherId), Is.EqualTo(known), "helper: " + why);
        Assert.That(Recruitment.Knows(_game.Factions[viewerId], otherId), Is.EqualTo(known), "recruitment: " + why);
        Assert.That(Rows(viewerId).Contains(otherId), Is.EqualTo(known), "diplomacy list: " + why);
    }

    [Test]
    public void OurStance_MakesThemKnown()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        AssertBoth(session.FactionId, otherId, false, "nothing between them");
        Info(session.FactionId).Stances[otherId] = FactionStance.Neutral;
        AssertBoth(session.FactionId, otherId, true, "our stance toward them");
    }

    [Test]
    public void TheirStanceTowardUs_MakesThemKnown()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        Info(otherId).Stances[session.FactionId] = FactionStance.Hostile;
        AssertBoth(session.FactionId, otherId, true, "their stance toward us");
        Assert.That(FactionKnowledge.KnowsFaction(_game.Factions[otherId], session.FactionId), Is.True, "and the other way");
    }

    [Test]
    public void GrantsEitherWay_MakeThemKnown()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        FactionStanceRules.SetGrant(Info(otherId), session.FactionId, FactionGrants.Trade, true);
        AssertBoth(session.FactionId, otherId, true, "their grant toward us");

        FactionStanceRules.SetGrant(Info(otherId), session.FactionId, FactionGrants.Trade, false);
        Info(otherId).Grants.Remove(session.FactionId);
        AssertBoth(session.FactionId, otherId, false, "grant withdrawn");

        FactionStanceRules.SetGrant(Info(session.FactionId), otherId, FactionGrants.Trade, true);
        AssertBoth(session.FactionId, otherId, true, "our grant toward them");
    }

    [Test]
    public void SensorContactOnly_MakesThemKnown_OneWay()
    {
        var session = Connect();
        int otherId = OtherFactionId(session.FactionId);
        var viewer = _game.Factions[session.FactionId];
        _ = new SensorContact(viewer, BodyOwnedBy(otherId), _game.TimePulse.GameGlobalDateTime);

        AssertBoth(session.FactionId, otherId, true, "sensor contact only");
        Assert.That(FactionKnowledge.KnowsFaction(_game.Factions[otherId], session.FactionId), Is.False, "seeing is one way");
        Assert.That(Recruitment.Knows(_game.Factions[otherId], session.FactionId), Is.False, "seeing is one way");
    }
}
