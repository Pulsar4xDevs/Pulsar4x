using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>When the entity card and the System window offer "Colonize". No ImGui and no game.</summary>
[TestFixture]
public class ColoniseButtonEligibilityTests
{
    static GeoSurveyView Geo(int level) => new(level > 0, level > 0, 0, 0, 0, level, 1);

    static EntitySnapshot Body(int id, BodyKind kind, int surveyLevel, bool colonizable)
    {
        var views = colonizable
            ? new IComponentView[] { new NameView("Body " + id), Geo(surveyLevel), new ColonizableView() }
            : new IComponentView[] { new NameView("Body " + id), Geo(surveyLevel) };
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    static EntitySnapshot Colony(int id, OwnerRelation relation, int bodyId) => new EntitySnapshot
    {
        Id = id,
        Kind = BodyKind.Colony,
        Relation = relation,
        Views = new IComponentView[] { new NameView("Colony " + id), new ColonyView(1000, bodyId) },
    };

    static bool PlayerHasColony(int bodyId, params EntitySnapshot[] entities)
        => ForeignEntities.OwnedColoniesOn(entities, bodyId).Count > 0;

    [Test]
    public void UnsurveyedBody_IsHidden()
    {
        Assert.That(ColonizeAction.CanColonize(Body(1, BodyKind.Planet, 0, colonizable: true), false), Is.False);
    }

    [Test]
    public void SurveyedColonisableBodyWithoutPlayerColony_IsShown()
    {
        Assert.That(ColonizeAction.CanColonize(Body(1, BodyKind.Planet, 1, colonizable: true), false), Is.True);
        Assert.That(ColonizeAction.CanColonize(Body(2, BodyKind.Moon, 2, colonizable: true), false), Is.True);
    }

    [Test]
    public void BodyWithThePlayersColony_IsHidden()
    {
        var mars = Body(10, BodyKind.Planet, 1, colonizable: true);
        bool owned = PlayerHasColony(10, mars, Colony(20, OwnerRelation.Owned, 10));
        Assert.That(owned, Is.True);
        Assert.That(ColonizeAction.CanColonize(mars, owned), Is.False);
    }

    [Test]
    public void AnotherFactionsColony_DoesNotBlock()
    {
        var mars = Body(10, BodyKind.Planet, 1, colonizable: true);
        bool owned = PlayerHasColony(10, mars, Colony(21, OwnerRelation.Neutral, 10), Colony(22, OwnerRelation.Owned, 11));
        Assert.That(owned, Is.False);
        Assert.That(ColonizeAction.CanColonize(mars, owned), Is.True);
    }

    [Test]
    public void NonColonisableBody_IsHidden()
    {
        // Jupiter, comets and trans-Neptunian asteroids carry no ColonizableView.
        Assert.That(ColonizeAction.CanColonize(Body(5, BodyKind.Planet, 2, colonizable: false), false), Is.False);
        Assert.That(ColonizeAction.CanColonize(Body(6, BodyKind.Comet, 1, colonizable: false), false), Is.False);
    }

    [Test]
    public void StarAndNull_AreHidden()
    {
        Assert.That(ColonizeAction.CanColonize(Body(7, BodyKind.Star, 1, colonizable: false), false), Is.False);
        Assert.That(ColonizeAction.CanColonize(null, false), Is.False);
    }
}
