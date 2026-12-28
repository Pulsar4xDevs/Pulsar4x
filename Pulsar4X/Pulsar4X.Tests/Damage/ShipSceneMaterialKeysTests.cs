using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>The material keys of a real ship scene read the way <see cref="MaterialKeys"/> documents them (the contract an engine adapter maps from).</summary>
[TestFixture]
[NonParallelizable]
public class ShipSceneMaterialKeysTests
{
    ShipScene _scene = null!;

    [OneTimeSetUp]
    public void BuildAScene()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        game.Settings.EnforceSingleThread = true;
        Assert.That(faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        var planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        var design = info!.ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).ThenBy(d => d.UniqueID, StringComparer.Ordinal).First();
        _scene = ShipSceneBuilder.Build(ShipFactory.CreateShip(design, faction, planet, "Material Keys"));
    }

    [Test]
    public void EverySceneMaterial_HasAUniqueKey_InOrdinalOrder_AndEveryBlockKeyIsInTheScene()
    {
        var keys = _scene.Materials.Select(m => m.Key).ToList();
        Assert.That(keys, Is.Unique);
        Assert.That(keys, Is.EqualTo(keys.OrderBy(k => k, StringComparer.Ordinal).ToList()));
        var index = MaterialKeys.Index(_scene);
        foreach (var block in _scene.Slices.SelectMany(s => s.Blocks))
            Assert.That(index.ContainsKey(block.MaterialKey), Is.True, block.MaterialKey);
    }

    [Test]
    public void KeysParseAsDocumented()
    {
        foreach (var material in _scene.Materials)
        {
            var info = MaterialKeys.Parse(material.Key);
            switch (info.Kind)
            {
                case MaterialKeyKind.Composite:
                    Assert.That(info.Parts.Count, Is.GreaterThan(1), material.Key);
                    Assert.That(info.Parts.Sum(p => p.MassFraction), Is.EqualTo(1).Within(1e-9), material.Key);
                    break;
                case MaterialKeyKind.Component:
                    Assert.That(info.Parts, Is.Empty, material.Key);
                    break;
                default:
                    Assert.That(info.Parts.Single().Id, Is.EqualTo(info.Id), material.Key);
                    break;
            }
            Assert.That(material.DensityKgM3, Is.GreaterThan(0), material.Key);
        }
    }

    [Test]
    public void ArmourPlates_UseAnArmorKey_AndOnlyArmourPlatesDo()
    {
        foreach (var block in _scene.Slices[0].Blocks)
        {
            bool armorKey = MaterialKeys.Parse(block.MaterialKey).Kind == MaterialKeyKind.Armor;
            Assert.That(armorKey, Is.EqualTo(block.Contents == BlockContents.Armor), $"{block.SlotId} {block.MaterialKey}");
            Assert.That(block.SlotId.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal), Is.EqualTo(block.Contents == BlockContents.Armor), block.SlotId);
        }
    }
}

