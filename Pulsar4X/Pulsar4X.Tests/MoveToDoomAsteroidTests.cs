using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Move To's target tree folds a star's asteroids into one branch per gap between its planets
/// (<see cref="FleetWindow.FoldAsteroidBands"/>). A detected doom asteroid is not folded: it stays a row under its star, beside the
/// planets, so the player finds it. No GUI.
/// </summary>
[TestFixture]
public class MoveToDoomAsteroidTests
{
    const int Sol = 1, Earth = 2, RockA = 3, RockB = 4, Doom = 5;

    static EntitySnapshot Body(int id, BodyKind kind, double smaKm, params IComponentView[] more)
        => new()
        {
            Id = id,
            Kind = kind,
            Views = new IComponentView[]
            {
                new PositionView(new Vec3(smaKm * 1000, 0, 0), new Vec3(smaKm * 1000, 0, 0), Sol),
                new OrbitView(smaKm, 0.1, 1e7, Sol),
            }.Concat(more).ToArray(),
        };

    static DoomBodyView DoomView()
        => new("Earth", "Inbound", 0.6, "rough", 5000, new DateTime(2060, 1, 2), "", 0, Doom, "Doom", 400, 1e11);

    [Test]
    public void ADetectedDoomAsteroid_StaysUnderItsStar_WhileOtherAsteroidsFoldIntoABand()
    {
        var sun = new EntitySnapshot { Id = Sol, Kind = BodyKind.Star, Views = new IComponentView[] { new PositionView(default, default, null) } };
        var kids = new[]
        {
            Body(Earth, BodyKind.Planet, 150e6),
            Body(RockA, BodyKind.Asteroid, 400e6),
            Body(RockB, BodyKind.Asteroid, 410e6),
            Body(Doom, BodyKind.Asteroid, 405e6, DoomView()),
        };
        var children = new Dictionary<int, List<FleetWindow.OrderTreeNode>>
        {
            [Sol] = kids.Select(e => new FleetWindow.OrderTreeNode { Entity = e, Id = e.Id }).ToList(),
        };
        var parentOf = kids.ToDictionary(e => e.Id, _ => Sol);

        FleetWindow.FoldAsteroidBands(children, parentOf, new List<EntitySnapshot> { sun });

        var underSol = children[Sol];
        Assert.That(underSol.Where(n => !n.IsBand).Select(n => n.Id), Is.EquivalentTo(new[] { Earth, Doom }));
        Assert.That(parentOf[Doom], Is.EqualTo(Sol));
        var band = underSol.Single(n => n.IsBand);
        Assert.That(children[band.Id].Select(n => n.Id), Is.EquivalentTo(new[] { RockA, RockB }));
    }

    /// <summary>
    /// In a start where the player has detected the rock, the player's view of it passes Move To's filters: a doom body (let into
    /// the candidates although the projector calls it Hostile: it has no owner faction) and a body with a position (the target). It
    /// is an asteroid, so without the doom check it would also fold into a band.
    /// </summary>
    [Test]
    public void ADetectedDoomAsteroid_PassesMoveTosFilters()
    {
        var created = DoomImpactStart.Create();
        var rock = created.System.GetAllEntitiesWithDataBlob<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>().Single();
        var system = new Pulsar4X.Engine.Api.GameProjector(created.Game).ProjectSystem(created.System, created.Faction.Id);
        var doom = system.Entities.Single(e => e.Id == rock.Id);

        Assert.That(doom.HasView<DoomBodyView>(), Is.True);
        Assert.That(doom.Kind, Is.EqualTo(BodyKind.Asteroid));
        // FleetWindow's order candidates.
        Assert.That(doom.Relation != OwnerRelation.Hostile || doom.HasView<DoomBodyView>(), Is.True);
        Assert.That(doom.HasView<BodyView>() && doom.HasView<PositionView>(), Is.True);
    }
}
