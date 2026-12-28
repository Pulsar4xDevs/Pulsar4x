using Pulsar4X.Modding;
using NUnit.Framework;
using System;
using System.Data;
using System.IO;

namespace Pulsar4X.Tests
{
    [TestFixture]
    [Description("Tests the ModLoader class")]
    [Category("FastCheck")]
    internal class ModLoaderTests
    {
        ModLoader _modLoader = null!;
        ModDataStore _modDataStore = null!;

        [SetUp]
        public void Setup()
        {
            _modLoader = new ModLoader();
            _modDataStore = new ModDataStore();
        }

        [Test]
        [Description("Tests loading a mod")]
        public void TestModLoader()
        {
            _modLoader.LoadModManifest("Data/basemod/modInfo.json", _modDataStore);

            Assert.AreEqual(1, _modLoader.LoadedMods.Count);

            // Cargo mass is kg and volume is m³. Density outside this band is a unit slip
            // (g/cm³ written as m³/kg, or the reverse). The floor is 50: liquid hydrogen (ntp) is 70.85 kg/m³.
            foreach (var mineral in _modDataStore.Minerals.Values)
            {
                Assert.AreEqual(1L, mineral.MassPerUnit, mineral.UniqueID);
                double density = mineral.MassPerUnit / mineral.VolumePerUnit;
                Assert.GreaterOrEqual(density, 100d, mineral.UniqueID);
                Assert.LessOrEqual(density, 25000d, mineral.UniqueID);
            }

            var electricity = _modDataStore.ProcessedMaterials["electricity"];
            Assert.AreEqual(0L, electricity.MassPerUnit);
            Assert.AreEqual(0d, electricity.VolumePerUnit);

            foreach (var material in _modDataStore.ProcessedMaterials.Values)
            {
                if (material.UniqueID == "electricity")
                    continue;

                Assert.AreEqual(1L, material.MassPerUnit, material.UniqueID);
                double density = material.MassPerUnit / material.VolumePerUnit;
                Assert.GreaterOrEqual(density, 50d, material.UniqueID);
                Assert.LessOrEqual(density, 25000d, material.UniqueID);
            }
        }

        [Test]
        public void TestDuplicateMods()
        {
            _modLoader.LoadModManifest("Data/basemod/modInfo.json", _modDataStore);

            var ex = Assert.Throws<DuplicateNameException>(() => {
                // Load the same mod again
                _modLoader.LoadModManifest("Data/basemod/modInfo.json", _modDataStore);
            });
        }

        [Test]
        public void AModThatDefinesOneIdTwiceInOneType_FailsToLoad_NamingBothFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "duplicate-id-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "modInfo.json"),
                    "{ \"ModName\": \"Dup\", \"Namespace\": \"Dup\", \"DataFiles\": [ \"a.json\", \"b.json\" ] }");
                File.WriteAllText(Path.Combine(dir, "a.json"),
                    "[ { \"Type\": \"Gas\", \"Payload\": { \"UniqueID\": \"argon\", \"Name\": \"Argon\", \"ChemicalSymbol\": \"Ar\" } } ]");
                File.WriteAllText(Path.Combine(dir, "b.json"),
                    "[ { \"Type\": \"Gas\", \"Payload\": { \"UniqueID\": \"argon\", \"Name\": \"Iodine\", \"ChemicalSymbol\": \"I2\" } } ]");

                var ex = Assert.Throws<InvalidDataException>(() => _modLoader.LoadModManifest(Path.Combine(dir, "modInfo.json"), _modDataStore));
                Assert.That(ex!.Message, Does.Contain("Dup").And.Contain("Gas 'argon'").And.Contain("a.json").And.Contain("b.json"));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void AModThatEditsAnotherModsId_OrRemovesAndRedefinesItsOwn_Loads()
        {
            _modLoader.LoadModManifest("Data/basemod/modInfo.json", _modDataStore);
            string dir = Path.Combine(Path.GetTempPath(), "duplicate-id-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "modInfo.json"),
                    "{ \"ModName\": \"Edit\", \"Namespace\": \"Edit\", \"DataFiles\": [ \"a.json\" ] }");
                File.WriteAllText(Path.Combine(dir, "a.json"), "[ "
                    + "{ \"Type\": \"Gas\", \"Payload\": { \"UniqueID\": \"argon\", \"Weight\": 3.0 } }, "
                    + "{ \"Type\": \"Gas\", \"Operation\": \"Remove\", \"Payload\": { \"UniqueID\": \"argon\" } }, "
                    + "{ \"Type\": \"Gas\", \"Payload\": { \"UniqueID\": \"argon\", \"Name\": \"Argon\", \"ChemicalSymbol\": \"Ar\" } } ]");

                Assert.DoesNotThrow(() => _modLoader.LoadModManifest(Path.Combine(dir, "modInfo.json"), _modDataStore));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}