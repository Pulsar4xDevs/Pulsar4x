using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// The game the Thrumbrood combat slice tests share (docs/plans/thrumbrood-combat-plan.md): Early Tech with a Thrumbrood faction,
/// as ThrumbroodSlice2Tests.Build. The creatures are made in test code.
/// </summary>
sealed record ThrumbroodScene(Game Game, Entity Brood, Entity Body, DateTime Start, Entity Player)
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    public EntityManager System => Body.Manager!;
    public ThrumbroodSettings Settings => (Brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB) ? thrumbroodFactionDB : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB))).Settings;
    public ThrumbroodFactionDB BroodDB => Brood.TryGetDataBlob<ThrumbroodFactionDB>(out var broodThrumbroodFactionDB) ? broodThrumbroodFactionDB : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
    public DateTime Day(double days) => Start + TimeSpan.FromDays(days);

    public static ThrumbroodScene Build(int seed = 1811, ThrumbroodSettings? settings = null)
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, seed);
        var brood = ThrumbroodFactory.CreateFaction(created.Game, settings);
        return new ThrumbroodScene(created.Game, brood, created.Body, created.Body.StarSysDateTime, created.Faction);
    }

    /// <summary>A creature grown to the start of <paramref name="stage"/> (every organ up to that stage's).</summary>
    public Entity Creature(int stage)
    {
        var creature = ThrumbroodFactory.SpawnLarva(Brood, Body);
        if (stage > 1)
            ThrumbroodGrowth.Grow(creature, Settings.StageThresholds_kg[stage - 1]);
        return creature;
    }

    public static ThrumbroodDB Db(Entity e) => e.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB));

    public static ThrumbroodOrgan Organ(Entity e, string id) => Db(e).Organs.Single(o => o.Id == id);

    public static ComponentInstance? Part(Entity e, string id) => ThrumbroodOrgans.ComponentOf(e, Organ(e, id));

    /// <summary>A completed damage result that destroys the given organs' parts.</summary>
    public static DamageResult Destroying(Entity e, params string[] organs)
        => new(DamageStatus.Completed, "test",
            organs.Select(id => new ComponentDamage(Part(e, id)!.SlotId!, 1f, 0f, true)).ToArray(),
            Array.Empty<Breach>(), Array.Empty<DebrisBody>());

    public static double Mass(Entity e) => (e.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry;
}
