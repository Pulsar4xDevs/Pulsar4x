using System;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class WireJsonTests : MultiplayerTestBase
    {
        [Test]
        public void EveryEventOfAnInitialState_SurvivesAWireRoundTrip()
        {
            var human = Join(_human);
            Assert.That(human.Events, Is.Not.Empty);
            foreach (var e in human.Events.ToArray())
            {
                string json = WireJson.Serialize(e);
                var back = WireJson.Deserialize<GameEventEnvelope>(json)!;
                Assert.That(WireJson.Serialize(back), Is.EqualTo(json), $"{e.Type} did not round-trip");
            }
            // Views are polymorphic: make sure some actually came through.
            Assert.That(Entities(human.Events).SelectMany(x => x.Views).Any(), Is.True);
        }

        [Test]
        public void Commands_RoundTrip_AsTheirConcreteType()
        {
            GameCommand[] cmds =
            {
                new RenameCommand(5, "x"),
                new SetFactionStanceCommand(1, 2, FactionStance.Friendly),
                new WaitUntilCommand(9, new DateTime(2050, 1, 1)),
            };
            foreach (var c in cmds)
            {
                var back = WireJson.Deserialize<GameCommand>(WireJson.Serialize(c));
                Assert.That(back, Is.EqualTo(c));
            }
        }

        [Test]
        public void UnknownOrForeignCommandTypes_AreRefused()
        {
            Assert.Throws<JsonException>(() => WireJson.Deserialize<GameCommand>("{\"$type\":\"NoSuchCommand\",\"TargetEntityId\":1}"));
            Assert.Throws<JsonException>(() => WireJson.Deserialize<GameCommand>("{\"$type\":\"System.Diagnostics.Process\",\"TargetEntityId\":1}"));
            Assert.Throws<JsonException>(() => WireJson.Deserialize<GameCommand>("{\"TargetEntityId\":1}"));
            Assert.Throws<JsonException>(() => WireJson.Deserialize<GameCommand>("[1,2]"));
        }

        [Test]
        public void ModManifestHash_IsStable_AndSeesContentChanges()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "p4x-mod-" + Guid.NewGuid().ToString("N"), "modA");
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "a.json"), "{}");
                string h1 = ModManifestHasher.Compute(new[] { dir });
                Assert.That(ModManifestHasher.Compute(new[] { dir }), Is.EqualTo(h1));
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "a.json"), "{ }");
                Assert.That(ModManifestHasher.Compute(new[] { dir }), Is.Not.EqualTo(h1));
            }
            finally { System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(dir)!, true); }
        }

        [Test]
        public void ModManifestHash_IgnoresLineEndings()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "p4x-mod-" + Guid.NewGuid().ToString("N"));
            var a = System.IO.Path.Combine(root, "a", "modA"); var b = System.IO.Path.Combine(root, "b", "modA");
            System.IO.Directory.CreateDirectory(a); System.IO.Directory.CreateDirectory(b);
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(a, "x.json"), "{\n  \"a\": 1\n}\n");
                System.IO.File.WriteAllText(System.IO.Path.Combine(b, "x.json"), "{\r\n  \"a\": 1\r\n}\r\n");
                Assert.That(ModManifestHasher.ComputeForModsDirectory(System.IO.Path.GetDirectoryName(a)!),
                    Is.EqualTo(ModManifestHasher.ComputeForModsDirectory(System.IO.Path.GetDirectoryName(b)!)));
            }
            finally { System.IO.Directory.Delete(root, true); }
        }

        [Test]
        public void TokenStore_PersistsOutsideTheSave_AndComparesExactly()
        {
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "p4x-tok-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var a = new Pulsar4X.Engine.Api.FactionTokenStore(file);
                string t = a.GetOrCreate(7);
                var b = new Pulsar4X.Engine.Api.FactionTokenStore(file);
                Assert.That(b.Validate(7, t), Is.True);
                Assert.That(b.Validate(7, t + "x"), Is.False);
                Assert.That(b.Validate(8, t), Is.False);
                Assert.That(b.Validate(7, null), Is.False);
                Assert.That(b.GetOrCreate(7), Is.EqualTo(t));
            }
            finally { System.IO.File.Delete(file); }
        }
    }
}
