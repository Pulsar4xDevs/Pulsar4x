using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>
/// Save files: streamed compact json in gzip, loaded by sniffing the gzip magic (older plain-json saves still load);
/// ship damage bitmaps saved deflate-compressed, and older saves' plain base64 bitmaps still read.
/// </summary>
[TestFixture]
public class SaveFormatTests
{
    string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "pulsar4x-saveformat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    static Game EarlyTechGame()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null);
        return created!.Value.game;
    }

    static (Entity Ship, EntityDamageProfileDB Damage) AShip(Game game)
    {
        foreach (var system in game.Systems)
            foreach (var entity in system.GetAllEntitiesWithDataBlob<EntityDamageProfileDB>())
                if (entity.HasDataBlob<Pulsar4X.Ships.ShipInfoDB>())
                {
                    if (!entity.TryGetDataBlob<EntityDamageProfileDB>(out var entityDamageProfileDB)) throw new KeyNotFoundException(nameof(EntityDamageProfileDB));
                    return (entity, entityDamageProfileDB);
                }
        Assert.Fail("the start has no ship with a damage profile");
        return default;
    }

    /// <summary>Damage: a hole punched through the ship's bitmap.</summary>
    static void Damage(EntityDamageProfileDB profile)
    {
        var bmp = profile.DamageProfile;
        Assert.That(bmp.ByteArray, Is.Not.Null.And.Not.Empty);
        for (int x = 0; x < Math.Min(bmp.Width, 7); x++)
            for (int y = 0; y < Math.Min(bmp.Height, 5); y++)
                bmp.SetPixel(x, y, 0, 0, 0, 0);
        bmp.SetPixel(bmp.Width / 2, bmp.Height / 2, 1, 2, 3, 4);
    }

    static void AssertSameDamage(EntityDamageProfileDB expected, EntityDamageProfileDB actual)
    {
        Assert.That(actual.DamageProfile.Width, Is.EqualTo(expected.DamageProfile.Width));
        Assert.That(actual.DamageProfile.Height, Is.EqualTo(expected.DamageProfile.Height));
        Assert.That(actual.DamageProfile.Depth, Is.EqualTo(expected.DamageProfile.Depth));
        Assert.That(actual.DamageProfile.Stride, Is.EqualTo(expected.DamageProfile.Stride));
        Assert.That(actual.DamageProfile.ByteArray, Is.EqualTo(expected.DamageProfile.ByteArray), "the damaged bitmap, byte for byte");
        Assert.That(actual.IndividualComponentBitmaps.Count, Is.EqualTo(expected.IndividualComponentBitmaps.Count));
        for (int i = 0; i < expected.IndividualComponentBitmaps.Count; i++)
        {
            Assert.That(actual.IndividualComponentBitmaps[i].id, Is.EqualTo(expected.IndividualComponentBitmaps[i].id));
            Assert.That(actual.IndividualComponentBitmaps[i].bmp.ByteArray, Is.EqualTo(expected.IndividualComponentBitmaps[i].bmp.ByteArray));
        }
    }

    /// <summary>
    /// The entity ids of each manager, as SaveRoundTripTests counts them. Each manager once (a loaded game also lists
    /// some systems under their system id, as it did before this format).
    /// </summary>
    static string[] EntityIds(Game game) => game.GlobalManagerDictionary.Values.Distinct()
        .OrderBy(m => m.ManagerID, StringComparer.Ordinal)
        .Select(m => m.ManagerID + ":" + string.Join(",", m.GetFilteredEntities(Pulsar4X.DataStructures.EntityFilter.Friendly, game.GameMasterFaction.Id).Select(e => e.Id).OrderBy(i => i)))
        .ToArray();

    static EntityDamageProfileDB Loaded(Game loaded, Entity ship)
        => loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<EntityDamageProfileDB>()).Single(e => e.Id == ship.Id).TryGetDataBlob<EntityDamageProfileDB>(out var entityDamageProfileDB) ? entityDamageProfileDB : throw new KeyNotFoundException(nameof(EntityDamageProfileDB));

    [Test]
    public void SaveToFile_WritesGzip_AndLoadFromFile_RoundTripsIt_WithTheDamageState()
    {
        var game = EarlyTechGame();
        var (ship, damage) = AShip(game);
        Damage(damage);
        var date = game.TimePulse.GameGlobalDateTime;
        var entities = EntityIds(game);
        string path = Path.Combine(_dir, "game.json");

        Game.SaveToFile(game, path);
        int ids = game.EntityIDCounter;
        int nextId = game.NextEntityID;
        var bytes = File.ReadAllBytes(path);
        Assert.That(Game.IsGzip(bytes), "gzip magic 1F 8B");
        Assert.That(File.Exists(path + ".tmp"), Is.False, "the temporary file was moved into place");

        var loaded = Game.LoadFromFile(path);
        Assert.That(loaded.EntityIDCounter, Is.EqualTo(ids), "the id counters come back as saved");
        Assert.That(loaded.NextEntityID, Is.EqualTo(nextId));
        Assert.That(loaded.TimePulse.GameGlobalDateTime, Is.EqualTo(date));
        Assert.That(EntityIds(loaded), Is.EqualTo(entities), "the same entities in each manager");

        AssertSameDamage(damage, Loaded(loaded, ship));
    }

    [Test]
    public void ACompressedSave_IsMuchSmallerThanThePlainJson()
    {
        var game = EarlyTechGame();
        using var gz = new MemoryStream();
        Game.Save(game, gz);
        using var plain = new MemoryStream();
        Game.Save(game, plain, compress: false);
        Assert.That(Game.IsGzip(gz.GetBuffer().AsSpan(0, 2)));
        Assert.That(Game.IsGzip(plain.GetBuffer().AsSpan(0, 2)), Is.False);
        Assert.That(gz.Length * 5, Is.LessThan(plain.Length), $"gzip {gz.Length} vs plain {plain.Length}");
        Assert.That(plain.Length, Is.EqualTo(System.Text.Encoding.UTF8.GetByteCount(Game.Save(game))), "the stream and the string are the same json");
        TestContext.WriteLine($"early-tech start: plain {plain.Length} bytes, gzip {gz.Length} bytes");
    }

    /// <summary>Resolves every type as the save does, except <see cref="RawBmp"/>: no converter, as before it had one.</summary>
    sealed class OldFormatResolver : NonPublicResolver
    {
        protected override JsonContract CreateContract(Type objectType)
        {
            var contract = base.CreateContract(objectType);
            if (objectType == typeof(RawBmp))
                contract.Converter = null;
            return contract;
        }
    }

    /// <summary>A save written the way older builds wrote it: indented plain json, bitmaps as plain base64 byte arrays.</summary>
    static string OldFormatSave(Game game) => JsonConvert.SerializeObject(game, new JsonSerializerSettings
    {
        Formatting = Formatting.Indented,
        PreserveReferencesHandling = PreserveReferencesHandling.Objects,
        TypeNameHandling = TypeNameHandling.Objects,
        ContractResolver = new OldFormatResolver(),
    });

    [Test]
    public void AnOldPlainJsonSave_StillLoads_FromAFileAndFromAString()
    {
        var game = EarlyTechGame();
        var (ship, damage) = AShip(game);
        Damage(damage);
        string old = OldFormatSave(game);
        Assert.That(old, Does.Contain("\"ByteArray\""), "the old form keeps the bytes as a plain base64 array");
        Assert.That(old, Does.Not.Contain("\"Deflate\""));
        Assert.That(old, Does.Contain("\n"), "indented");
        string path = Path.Combine(_dir, "old.json");
        File.WriteAllText(path, old);
        int ids = game.EntityIDCounter;

        var fromFile = Game.LoadFromFile(path);
        Assert.That(fromFile.EntityIDCounter, Is.EqualTo(ids));
        AssertSameDamage(damage, Loaded(fromFile, ship));

        var fromString = Game.Load(old);
        AssertSameDamage(damage, Loaded(fromString, ship));

        // Saved again, it is the new form.
        string again = Game.Save(fromFile);
        Assert.That(again, Does.Contain("\"Deflate\""));
        Assert.That(again, Does.Not.Contain("\"ByteArray\""));
    }

    [Test]
    public void ARawBmp_IsSavedDeflated_AndReadsBothForms()
    {
        var bmp = new RawBmp(64, 32);
        bmp.SetPixel(5, 6, 10, 20, 30, 40);
        string json = JsonConvert.SerializeObject(bmp);
        Assert.That(json, Does.Contain("Deflate"));
        Assert.That(json.Length, Is.LessThan(Convert.ToBase64String(bmp.ByteArray).Length / 4), "smaller than the old base64");
        var back = JsonConvert.DeserializeObject<RawBmp>(json);
        Assert.That(back.ByteArray, Is.EqualTo(bmp.ByteArray));
        Assert.That((back.Width, back.Height, back.Depth, back.Stride), Is.EqualTo((bmp.Width, bmp.Height, bmp.Depth, bmp.Stride)));

        string oldBare = $"{{\"ByteArray\":\"{Convert.ToBase64String(bmp.ByteArray)}\",\"Depth\":4,\"Stride\":256,\"Width\":64,\"Height\":32}}";
        Assert.That(JsonConvert.DeserializeObject<RawBmp>(oldBare).ByteArray, Is.EqualTo(bmp.ByteArray));
        string oldTyped = $"{{\"$type\":\"Pulsar4X.DataStructures.RawBmp, GameEngine\",\"ByteArray\":{{\"$type\":\"System.Byte[], System.Private.CoreLib\",\"$value\":\"{Convert.ToBase64String(bmp.ByteArray)}\"}},\"Depth\":4,\"Stride\":256,\"Width\":64,\"Height\":32}}";
        Assert.That(JsonConvert.DeserializeObject<RawBmp>(oldTyped).ByteArray, Is.EqualTo(bmp.ByteArray));
        Assert.That(JsonConvert.DeserializeObject<RawBmp>(JsonConvert.SerializeObject(default(RawBmp))).ByteArray, Is.Null);
    }

    [Test]
    public void AGzipSave_RunsTheUnlockRecheck_ThroughGameSetupLoadSave()
    {
        var game = EarlyTechGame();
        var faction = game.Factions[game.LocalHumanFactionId];
        if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var data = factionInfoDB.Data;
        data.IncrementTechLevel("tech-industry-basics");
        data.Techs["tech-construction-automation"].Unlocks = new() { [2] = new() { "tech-construction-bay" } };
        data.IncrementTechLevel("tech-construction-automation");
        Assert.That(data.IsResearchable("tech-construction-bay"), Is.False);
        string path = Path.Combine(_dir, "recheck.json");
        Game.SaveToFile(game, path);
        int ids = game.EntityIDCounter;

        var (loadedGame, loadedFaction) = GameSetup.LoadSave(path);
        if (!loadedFaction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var loadedFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        Assert.That(loadedFactionFactionInfoDB.Data.IsResearchable("tech-construction-bay"), Is.True);
        Assert.That(loadedGame.EntityIDCounter, Is.EqualTo(ids), "the re-check takes no ids");
        Assert.That(game.EntityIDCounter, Is.EqualTo(ids), "nor any from the first game");
    }
}
