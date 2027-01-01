using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

[TestFixture]
public class FactionProfileLibraryTests
{
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "p4x-profile-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup issues on temp files.
        }
    }

    private static FactionInfoDB InfoOf(Entity faction)
        => faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    private static FactionTechDB TechOf(Entity faction)
        => faction.TryGetDataBlob<FactionTechDB>(out var tech) ? tech : throw new KeyNotFoundException(nameof(FactionTechDB));

    [Test]
    public void ProfileStore_RoundTrips_LiveryRulesAndAllDesignTypes()
    {
        Assert.That(FactionProfileStore.HasAnyProfiles(_tempDir), Is.False);

        var profile = new FactionProfileData
        {
            Name = "Sol Vanguard / Test",
            Abbreviation = "SV",
            LibraryEnabled = true,
            ShipLivery = new ShipLiverySpec("#AABBCC", "#112233", "#DDEEFF", LiveryPattern.Chevrons, 3, "SV"),
            DefaultShipLayoutRules = new ShipLayoutRules(
                TargetAspect: 3.5,
                SpacedArmor: true,
                Symmetric: true,
                NoseShape: "Taper",
                SternShape: "Blunt",
                SideSlopeDeg: 50,
                EnginesSideBySide: true,
                CrossSection: "Chamfered"),
            LayoutStyles =
            {
                new SavedLayoutStyle("house-wedge", "Wedge", new ShipLayoutRules(NoseShape: "Taper", CrossSection: "Blocky")),
            },
            NamingRules = new SavedNamingRules
            {
                ComponentDefault = "{Template} {Roman}",
                Ship = "SVS {Role} {Roman}",
                ComponentTemplates = { ["cargo-hold"] = "Hold {Attr1}" },
            },
            ComponentDesigns =
            {
                new SavedComponentDesign
                {
                    Name = "Standard Fuel Tank",
                    TemplateId = "fuel-tank",
                    Inputs = { new DesignerInput("Tank Volume", 50.0) },
                },
            },
            OrdnanceDesigns =
            {
                new SavedOrdnanceDesign
                {
                    Name = "Vanguard Torpedo",
                    FuelAmountKg = 120,
                    Components = { new SavedNamedComponentCount("HE Warhead", 1) },
                    ArmorId = "armor-iron",
                    ArmorThickness = 2f,
                },
            },
            ShipDesigns =
            {
                new SavedShipDesign
                {
                    Name = "Pathfinder",
                    ArmorId = "armor-iron",
                    ArmorThickness = 5f,
                    Components = { new SavedNamedComponentCount("Standard Fuel Tank", 2) },
                    Tanker = true,
                },
            },
            GroundKitDesigns =
            {
                new SavedGroundKitDesign
                {
                    Name = "SV Carbine",
                    Template = "slugthrower",
                    Values = { ["calibre_mm"] = 6.5 },
                },
            },
            GroundDesigns =
            {
                new SavedGroundDesign
                {
                    Name = "SV Trooper",
                    Species = "human",
                    Components = { "name:SV Carbine" },
                    Members = 10,
                },
            },
            GroundGroups =
            {
                new SavedGroundGroup
                {
                    Name = "SV Rifle Squad",
                    Members = { ["name:SV Trooper"] = 10 },
                },
            },
            GroundFormations =
            {
                new SavedGroundFormation
                {
                    Name = "SV Platoon",
                    Groups = { ["name:SV Rifle Squad"] = 3 },
                },
            },
        };

        string folder = FactionProfileStore.CreateNew(_tempDir, profile);
        Assert.That(folder, Does.Not.Contain("/"));
        Assert.That(FactionProfileStore.HasAnyProfiles(_tempDir), Is.True);

        var summaries = FactionProfileStore.ListProfiles(_tempDir);
        Assert.That(summaries, Has.Count.EqualTo(1));
        Assert.That(summaries[0].Name, Is.EqualTo("Sol Vanguard / Test"));
        Assert.That(summaries[0].DesignCount, Is.EqualTo(7));

        var loaded = FactionProfileStore.Load(_tempDir, folder);
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.ShipLivery, Is.EqualTo(profile.ShipLivery));
        Assert.That(loaded.DefaultShipLayoutRules?.CrossSection, Is.EqualTo("Chamfered"));
        Assert.That(loaded.LayoutStyles, Has.Count.EqualTo(1));
        Assert.That(loaded.NamingRules?.Ship, Is.EqualTo("SVS {Role} {Roman}"));
        Assert.That(loaded.ComponentDesigns[0].Name, Is.EqualTo("Standard Fuel Tank"));
        Assert.That(loaded.OrdnanceDesigns[0].Name, Is.EqualTo("Vanguard Torpedo"));
        Assert.That(loaded.ShipDesigns[0].Name, Is.EqualTo("Pathfinder"));
        Assert.That(loaded.GroundKitDesigns[0].Name, Is.EqualTo("SV Carbine"));
        Assert.That(loaded.GroundDesigns[0].Name, Is.EqualTo("SV Trooper"));
        Assert.That(loaded.GroundGroups[0].Name, Is.EqualTo("SV Rifle Squad"));
        Assert.That(loaded.GroundFormations[0].Name, Is.EqualTo("SV Platoon"));

        // Creating another profile with the same name allocates a unique folder.
        string folder2 = FactionProfileStore.CreateNew(_tempDir, profile);
        Assert.That(folder2, Is.Not.EqualTo(folder));
        Assert.That(FactionProfileStore.ListProfiles(_tempDir), Has.Count.EqualTo(2));
    }

    [Test]
    public void AttachAndApply_SetsLiveryLayoutRulesAndNamingRules()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var info = InfoOf(kit.Faction);

        var livery = new ShipLiverySpec("#B0B4B8", "#2050A0", "#E0B030", LiveryPattern.Flanks, 4, "AR");
        var profile = new FactionProfileData
        {
            Name = "Ares Shipping",
            Abbreviation = "AR",
            LibraryEnabled = true,
            ShipLivery = livery,
            DefaultShipLayoutRules = new ShipLayoutRules(CrossSection: "Blocky", NoseShape: "Taper", SideSlopeDeg: 55),
            LayoutStyles = { new SavedLayoutStyle("house-ares", "Ares Hull", new ShipLayoutRules(SternShape: "Rounded")) },
            NamingRules = new SavedNamingRules
            {
                ComponentDefault = "AR {Template} {Roman}",
                Ship = "ARS {Role} {Roman}",
            },
        };
        string folder = FactionProfileStore.CreateNew(_tempDir, profile);

        Assert.That(FactionProfileLibrary.AttachAndApply(kit.Game, kit.Faction, _tempDir, folder), Is.True);
        Assert.That(info.ShipLivery, Is.EqualTo(livery));
        Assert.That(info.LayoutStyles.Any(s => s.Id == FactionProfileState.ProfileDefaultLayoutStyleId), Is.True);
        Assert.That(info.LayoutStyles.Any(s => s.Id == "house-ares"), Is.True);
        Assert.That(info.NamingRules.ComponentRule, Is.EqualTo("AR {Template} {Roman}"));
        Assert.That(info.NamingRules.ShipRule, Is.EqualTo("ARS {Role} {Roman}"));
    }

    [Test]
    public void AutoSave_UpsertsByName_AndInGameDeleteKeepsProfileEntry()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        var info = InfoOf(faction);
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "AutoSave Co", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);

        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;

        // 1. Component design auto-save & same-name update
        var template = info.Data.ComponentTemplates.Values.First();
        var create1 = server.SubmitCommand(session, new CreateComponentDesignCommand(faction.Id, template.UniqueID, "Profile Part Alpha", Array.Empty<DesignerInput>()));
        Assert.That(create1.Accepted, Is.True, create1.RejectionReason);

        var disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.ComponentDesigns.Count(c => c.Name == "Profile Part Alpha"), Is.EqualTo(1));

        // Saving again under the same name updates in place rather than duplicating.
        var create2 = server.SubmitCommand(session, new CreateComponentDesignCommand(faction.Id, template.UniqueID, "Profile Part Alpha", Array.Empty<DesignerInput>()));
        Assert.That(create2.Accepted, Is.True, create2.RejectionReason);
        disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.ComponentDesigns.Count(c => c.Name == "Profile Part Alpha"), Is.EqualTo(1));

        // 2. Ship design auto-save, same-name edit update, and delete preservation
        var existingShip = info.ShipDesigns.Values.First();
        var compCounts = existingShip.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList();
        string armorId = existingShip.Armor.type.UniqueID;

        var saveShip1 = server.SubmitCommand(session, new SaveShipDesignCommand(faction.Id, null, "Profile Hauler", compCounts, armorId, 4f, false));
        Assert.That(saveShip1.Accepted, Is.True, saveShip1.RejectionReason);

        var createdShip = info.ShipDesigns.Values.First(s => s.Name == "Profile Hauler");
        var saveShip2 = server.SubmitCommand(session, new SaveShipDesignCommand(faction.Id, createdShip.UniqueID, "Profile Hauler", compCounts, armorId, 8f, false, ArmorTopBottom: 3f));
        Assert.That(saveShip2.Accepted, Is.True, saveShip2.RejectionReason);

        disk = FactionProfileStore.Load(_tempDir, folder)!;
        var savedShips = disk.ShipDesigns.Where(s => s.Name == "Profile Hauler").ToList();
        Assert.That(savedShips, Has.Count.EqualTo(1), "editing under the same name updates the saved profile entry");
        Assert.That(savedShips[0].ArmorThickness, Is.EqualTo(8f));
        Assert.That(savedShips[0].ArmorTopBottom, Is.EqualTo(3f));

        // Deleting the ship design in-game must NOT remove it from the user-space profile.
        var delShip = server.SubmitCommand(session, new DeleteShipDesignCommand(faction.Id, createdShip.UniqueID));
        Assert.That(delShip.Accepted, Is.True, delShip.RejectionReason);
        disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.ShipDesigns.Any(s => s.Name == "Profile Hauler"), Is.True);

        // 3. Livery & naming rules auto-save
        var newLivery = new ShipLiverySpec(Accent: "#33AA55", Pattern: LiveryPattern.Nose);
        Assert.That(server.SubmitCommand(session, new SetFactionLiveryCommand(faction.Id, newLivery)).Accepted, Is.True);
        Assert.That(server.SubmitCommand(session, new SaveNamingRuleCommand(faction.Id, NamingRuleScope.Ship, null, "AS {Role} {Roman}")).Accepted, Is.True);
        disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.ShipLivery, Is.EqualTo(newLivery));
        Assert.That(disk.NamingRules?.Ship, Is.EqualTo("AS {Role} {Roman}"));
    }

    [Test]
    public void TechGatedUnlock_ComponentRequiresResearch_ThenShipAndOrdnanceUnlockAutomatically()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        var info = InfoOf(faction);

        // Pick a template currently unlocked on the faction, lock it to simulate an unresearched tech start,
        // and verify the full progression: locked template -> unlocked ready-to-research -> researched -> ship & ordnance unlock.
        var template = info.Data.ComponentTemplates.Values.First(t => t.Formulas != null && t.Formulas.TryGetValue("ResearchCost", out var rc) && rc != "0");
        string templateId = template.UniqueID;

        // Also find an existing ship's armor and a missile-mountable component if available.
        var sampleShip = info.ShipDesigns.Values.First();
        string armorId = sampleShip.Armor.type.UniqueID;
        var baseComponents = sampleShip.Components.ToList();

        // Lock the template to simulate a game start before its prerequisite tech is researched.
        info.Data.ComponentTemplates.Remove(templateId);
        info.Data.LockedComponentTemplates[templateId] = template;

        const string savedCompName = "Gated Custom Module";
        const string savedShipName = "Gated Cruiser";
        const string savedOrdnanceName = "Gated Missile";

        var shipParts = baseComponents
            .Select(c => new SavedNamedComponentCount(c.design.Name, c.count, c.design.UniqueID))
            .Append(new SavedNamedComponentCount(savedCompName, 1))
            .ToList();

        var profile = new FactionProfileData
        {
            Name = "Tech Gate Co",
            LibraryEnabled = true,
            ComponentDesigns =
            {
                new SavedComponentDesign { Name = savedCompName, TemplateId = templateId, Inputs = new List<DesignerInput>() },
            },
            ShipDesigns =
            {
                new SavedShipDesign
                {
                    Name = savedShipName,
                    ArmorId = armorId,
                    ArmorThickness = 5f,
                    Components = shipParts,
                },
            },
            OrdnanceDesigns =
            {
                new SavedOrdnanceDesign
                {
                    Name = savedOrdnanceName,
                    FuelAmountKg = 50,
                    Components = { new SavedNamedComponentCount(savedCompName, 1) },
                    ArmorId = armorId,
                    ArmorThickness = 1f,
                },
            },
        };

        string folder = FactionProfileStore.CreateNew(_tempDir, profile);
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);

        // Stage 1: Before prerequisite tech is researched, component, ship, and ordnance are all hidden/pending.
        Assert.That(info.ComponentDesigns.Values.Any(c => c.Name == savedCompName), Is.False);
        Assert.That(info.ShipDesigns.Values.Any(s => s.Name == savedShipName), Is.False);
        Assert.That(info.MissileDesigns.Values.Any(m => m.Name == savedOrdnanceName), Is.False);
        Assert.That(info.ProfileState!.PendingCount, Is.EqualTo(3));

        // Stage 2: Unlock the prerequisite template tech -> component appears as READY TO RESEARCH (not auto-researched!).
        info.Data.Unlock(templateId);
        int unlocked1 = FactionProfileLibrary.EvaluateUnlocks(kit.Game, faction);
        Assert.That(unlocked1, Is.EqualTo(1));

        var compDesign = info.ComponentDesigns.Values.FirstOrDefault(c => c.Name == savedCompName);
        Assert.That(compDesign, Is.Not.Null, "component design should now appear once its template tech is unlocked");

        // Verify it still requires research (if its research cost > 0, it is in LockedCargoGoods and NOT IndustryDesigns).
        if (compDesign!.ResearchCostValue > 0)
        {
            Assert.That(info.IndustryDesigns.ContainsKey(compDesign.UniqueID), Is.False, "component must NOT be auto-researched");
            Assert.That(info.Data.LockedCargoGoods.Contains(compDesign.UniqueID), Is.True);
            Assert.That(info.Data.IsResearchable(compDesign.TechID), Is.True, "component design research project must be researchable");

            // Ship and ordnance MUST still stay hidden until the component design is actually researched!
            Assert.That(info.ShipDesigns.Values.Any(s => s.Name == savedShipName), Is.False);
            Assert.That(info.MissileDesigns.Values.Any(m => m.Name == savedOrdnanceName), Is.False);

            // Stage 3: Complete the component design's own research.
            info.Data.IncrementTechLevel(compDesign.TechID);
            info.IndustryDesigns[compDesign.UniqueID] = compDesign;
        }

        int unlocked2 = FactionProfileLibrary.EvaluateUnlocks(kit.Game, faction);
        Assert.That(unlocked2, Is.EqualTo(2));
        Assert.That(info.ShipDesigns.Values.Any(s => s.Name == savedShipName), Is.True, "ship design should unlock once all its components are researched");
        Assert.That(info.MissileDesigns.Values.Any(m => m.Name == savedOrdnanceName), Is.True, "ordnance design should unlock once all its components are researched");
        Assert.That(info.ProfileState.PendingCount, Is.EqualTo(0));
    }

    [Test]
    public void GroundDesigns_KitUnitGroupFormation_AutoSaveAndUnlockInOrder()
    {
        var kit1 = OrdnanceTestKit.Quickstart();
        var faction1 = kit1.Faction;
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Ground Doctrine", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit1.Game, faction1, _tempDir, folder);

        using var server1 = new EngineGameServer(kit1.Game);
        var session1 = server1.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction1.Id }).Session;

        // 1. Save custom ground kit (from first available kit template)
        var kitTemplate = kit1.Game.StartingGameData.GroundKitTemplates.Values.First();
        var kitValues = kitTemplate.Properties.ToDictionary(p => p.Id, p => p.Default);
        var saveKit = server1.SubmitCommand(session1, new SaveGroundKitCommand(faction1.Id, new GroundKitSpec("Profile Rifle", kitTemplate.UniqueID, kitValues)));
        Assert.That(saveKit.Accepted, Is.True, saveKit.RejectionReason);

        // 2. Save a ground unit design (clone a built-in soldier design's parts so it is guaranteed valid)
        var sampleUnit = kit1.Game.StartingGameData.GroundDesigns.Values.First(d => d.Species != "");
        var saveUnit = server1.SubmitCommand(session1, new SaveGroundDesignCommand(faction1.Id,
            new GroundDesignSpec("Profile Trooper", sampleUnit.Species, sampleUnit.Components.ToList(), 0)));
        Assert.That(saveUnit.Accepted, Is.True, saveUnit.RejectionReason);
        string unitId = saveUnit.CommandId!;

        // 3. Save a ground group using that custom unit
        var saveGroup = server1.SubmitCommand(session1, new SaveGroundGroupCommand(faction1.Id,
            new GroundGroupSpec("", "Profile Squad", new Dictionary<string, int> { [unitId] = 4 })));
        Assert.That(saveGroup.Accepted, Is.True, saveGroup.RejectionReason);
        string groupId = saveGroup.CommandId!;

        // 4. Save a ground formation using that custom group
        var saveForm = server1.SubmitCommand(session1, new SaveGroundFormationCommand(faction1.Id,
            new GroundFormationSpec("", "Profile Company", new Dictionary<string, int> { [groupId] = 3 }, new Dictionary<string, int>())));
        Assert.That(saveForm.Accepted, Is.True, saveForm.RejectionReason);

        // Verify all 4 auto-saved to profile on disk
        var disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.GroundKitDesigns.Any(k => k.Name == "Profile Rifle"), Is.True);
        Assert.That(disk.GroundDesigns.Any(d => d.Name == "Profile Trooper"), Is.True);
        Assert.That(disk.GroundGroups.Any(g => g.Name == "Profile Squad"), Is.True);
        Assert.That(disk.GroundFormations.Any(f => f.Name == "Profile Company"), Is.True);

        // Now start a brand-new campaign with that profile and verify all 4 unlock automatically in dependency order!
        var kit2 = OrdnanceTestKit.Quickstart();
        var faction2 = kit2.Faction;
        FactionProfileLibrary.AttachAndApply(kit2.Game, faction2, _tempDir, folder);

        var data2 = kit2.Game.StartingGameData;
        Assert.That(data2.GroundComponents.Values.Any(c => c.OwnerFactionId == faction2.Id && c.Name == "Profile Rifle"), Is.True);
        Assert.That(data2.GroundDesigns.Values.Any(d => d.OwnerFactionId == faction2.Id && d.Name == "Profile Trooper"), Is.True);
        Assert.That(data2.GroundGroups.Values.Any(g => g.OwnerFactionId == faction2.Id && g.Name == "Profile Squad"), Is.True);
        Assert.That(data2.GroundFormations.Values.Any(f => f.OwnerFactionId == faction2.Id && f.Name == "Profile Company"), Is.True);
        Assert.That(InfoOf(faction2).ProfileState!.PendingCount, Is.EqualTo(0));
    }

    /// <summary>A unit whose load of a weapon of one's own was set by hand has the same load in the next campaign.</summary>
    [Test]
    public void TheAmmunitionSetForAWeaponOfOnesOwn_IsInTheNextCampaignToo()
    {
        var kit = OrdnanceTestKit.Quickstart();
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Loads", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, kit.Faction, _tempDir, folder);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = kit.Faction.Id }).Session;
        string Done(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        var data = kit.Game.StartingGameData;
        var template = data.GroundKitTemplates["chemical-slugthrower"];
        string rifle = Done(new SaveGroundKitCommand(kit.Faction.Id, new GroundKitSpec("Own Rifle", template.UniqueID, new Dictionary<string, double>(template.Presets.Single(p => p.Name == "Infantry rifle").Values))));
        string load = data.GroundComponents[rifle].StandardLoad.Single();
        Done(new SaveGroundDesignCommand(kit.Faction.Id, new GroundDesignSpec("Own Trooper", "species-human", new[] { "uniform", rifle, load, load, load }, 0) { AmmoPickedFor = new[] { rifle } }));

        var next = OrdnanceTestKit.Quickstart();
        FactionProfileLibrary.AttachAndApply(next.Game, next.Faction, _tempDir, folder);
        var components = next.Game.StartingGameData.GroundComponents;
        var trooper = next.Game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Own Trooper");
        string name = data.GroundComponents[load].Name;
        Assert.That(trooper.Components.Select(c => components[c].Name), Is.EqualTo(new[] { components["uniform"].Name, "Own Rifle", name, name, name }));
    }

    /// <summary>What is saved again under its name has one entry in the profile, and the next campaign can make it: also a design with ammunition that its weapon has no more.</summary>
    [TestCase(false), TestCase(true)]
    public void AnOverwrittenWeaponAndUnit_ReplaceTheirEntries_InPlaceAndInTheField(bool inTheField)
    {
        var kit = OrdnanceTestKit.Quickstart();
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Again", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, kit.Faction, _tempDir, folder);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = kit.Faction.Id }).Session;
        string Done(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        var data = kit.Game.StartingGameData;
        string Rifle(string name, double calibre, double ap)
            => Done(new SaveGroundKitCommand(kit.Faction.Id, new GroundKitSpec(name, "chemical-slugthrower", new Dictionary<string, double>(data.GroundKitTemplates["chemical-slugthrower"].Presets.Single(p => p.Name == "Infantry rifle").Values)
                { ["CalibreMm"] = calibre, ["Ball"] = 1, ["Ap"] = ap })));
        string Trooper(string name, int members, params string[] parts)
            => Done(new SaveGroundDesignCommand(kit.Faction.Id, new GroundDesignSpec(name, "species-human", parts, members) { AmmoPickedFor = parts.Where(p => p.StartsWith("kit-") && !p.EndsWith("-load")).ToList() }));

        string rifle = Rifle("Own Rifle", 5.5, 1);
        string trooper = Trooper("Trooper", 6, "uniform", rifle, rifle + "-ball-load", rifle + "-ap-load"), other = Trooper("Other", 0, "uniform", rifle, rifle + "-ap-load");
        string platoon = Done(new SaveGroundFormationCommand(kit.Faction.Id, new GroundFormationSpec("", "Platoon", new Dictionary<string, int> { [trooper] = 2 }, new Dictionary<string, int>())));
        // Its group, as large as the player made it.
        Done(new SaveGroundGroupCommand(kit.Faction.Id, new GroundGroupSpec(trooper, "Trooper", new Dictionary<string, int> { [trooper] = 8 })));
        if (inTheField)
        {
            var colony = kit.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()).First(c => c.FactionOwnerID == kit.Faction.Id);
            GroundArmies.Place(kit.Faction.Id, colony.Blob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity, new RoutePoint(2, 18), "Army", new Dictionary<string, int> { [trooper] = 1 }, ArmyPosture.Defend);
        }

        string again = Rifle("own rifle", 8, 0);
        Assert.That(again == rifle, Is.EqualTo(!inTheField));
        string next = Trooper("TROOPER", 0, "helmet", "uniform", again, again + "-ball-load");
        Assert.That(next == trooper, Is.EqualTo(!inTheField));

        var disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That((disk.GroundKitDesigns.Single().Name, disk.GroundKitDesigns.Single().Values["CalibreMm"]), Is.EqualTo(("own rifle", 8.0)));
        Assert.That(disk.GroundDesigns.Select(d => (d.Name, d.Members)), Is.EquivalentTo(new[] { ("TROOPER", 8), ("Other", 0) }));
        Assert.That(disk.GroundGroups, Is.Empty, "it comes with the design");

        var newGame = OrdnanceTestKit.Quickstart();
        FactionProfileLibrary.AttachAndApply(newGame.Game, newGame.Faction, _tempDir, folder);
        Assert.That(InfoOf(newGame.Faction).ProfileState!.PendingCount, Is.EqualTo(0));
        var made = newGame.Game.StartingGameData;
        var designs = made.GroundDesigns.Values.Where(d => d.OwnerFactionId == newGame.Faction.Id).ToDictionary(d => d.Name);
        Assert.That(designs.Keys, Is.EquivalentTo(new[] { "TROOPER", "Other" }));
        Assert.That(designs["TROOPER"].Components, Does.Contain("helmet"));
        Assert.That(designs["Other"].Components.Count(c => c.EndsWith("-ball-load")), Is.EqualTo(1), "the standard load");
        var group = made.GroundGroups.Values.Single(g => g.OwnerFactionId == newGame.Faction.Id);
        Assert.That((group.Name, group.Members.Values.Single()), Is.EqualTo(("TROOPER", 8)));
        Assert.That(made.GroundFormations.Values.Single(f => f.Name == "Platoon").Groups, Is.EquivalentTo(new Dictionary<string, int> { [group.UniqueID] = 2 }));
        Assert.That(data.GroundFormations[platoon].Groups.Keys, Is.EqualTo(new[] { trooper }));
    }

    /// <summary>A vehicle with a custom hull round an engine of one's own: the engine has another id in the next campaign, and stands in the same place.</summary>
    [Test]
    public void ACustomHullRoundPartsOfOnesOwn_IsInTheNextCampaignToo()
    {
        var kit = OrdnanceTestKit.Quickstart();
        GroundCombat.RetiredRoster.TeachAll(kit.Game);
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Hulls", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, kit.Faction, _tempDir, folder);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = kit.Faction.Id }).Session;
        string Done(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        var data = kit.Game.StartingGameData;
        string engine = Done(new SaveGroundKitCommand(kit.Faction.Id, new GroundKitSpec("Own Engine", "electric-drive", new Dictionary<string, double> { ["PowerKw"] = 400 })));
        string tank = Done(new SaveGroundDesignCommand(kit.Faction.Id, new GroundDesignSpec("Own Hull", "", new[] { "crewman", "crewman", engine, "power-supply", "fuel-tank", "tank-track", "tank-track", "tank-gun-75mm" }, 1)
        {
            CustomHull = new() { FrontMm = 77, Places = new[] { new GroundPartPlace(engine, 1, -3, 0, 0.8) } },
        }));

        var next = OrdnanceTestKit.Quickstart();
        GroundCombat.RetiredRoster.TeachAll(next.Game);
        FactionProfileLibrary.AttachAndApply(next.Game, next.Faction, _tempDir, folder);
        var again = next.Game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Own Hull");
        var (was, now) = (data.GroundDesigns[tank].CustomHull!, again.CustomHull!);
        string its = again.Components.Single(c => next.Game.StartingGameData.GroundComponents[c].Name == "Own Engine");
        Assert.That(now.Spec.Places.Select(p => p.Component == its ? p with { Component = engine } : p), Is.EqualTo(was.Spec.Places));
        Assert.That((now.Spec.FrontMm, now.Hull.MassKg), Is.EqualTo((77.0, was.Hull.MassKg)));
    }

    [Test]
    public void DeletedPartsAndGroundDesigns_LeaveTheProfile_AndTheLibraryDoesNotBringThemBack()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        var info = InfoOf(faction);
        var data = kit.Game.StartingGameData;
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Second Thoughts", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;
        string Done(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        FactionProfileData Disk() => FactionProfileStore.Load(_tempDir, folder)!;

        var template = info.Data.ComponentTemplates.Values.First();
        Done(new CreateComponentDesignCommand(faction.Id, template.UniqueID, "Loose Part", Array.Empty<DesignerInput>()));
        var part = info.ComponentDesigns.Values.Single(c => c.Name == "Loose Part");
        var slugthrower = data.GroundKitTemplates["chemical-slugthrower"];
        string rifle = Done(new SaveGroundKitCommand(faction.Id, new GroundKitSpec("Loose Rifle", slugthrower.UniqueID, new Dictionary<string, double>(slugthrower.Presets.Single(p => p.Name == "Infantry rifle").Values))));
        string unit = Done(new SaveGroundDesignCommand(faction.Id, new GroundDesignSpec("Loose Trooper", "species-human", new[] { "helmet", "uniform", rifle }, 4)));
        Assert.That((Disk().ComponentDesigns.Count, Disk().GroundKitDesigns.Count, Disk().GroundDesigns.Count), Is.EqualTo((1, 1, 1)));

        // The rifle's entry goes, and the trooper's that was made with it stays.
        Done(new DeleteGroundKitDesignCommand(faction.Id, rifle));
        Assert.That((Disk().GroundKitDesigns.Count, Disk().GroundDesigns.Count), Is.EqualTo((0, 1)));
        Done(new DeleteGroundDesignCommand(faction.Id, unit));
        Done(new DeleteComponentDesignCommand(faction.Id, part.UniqueID));
        Assert.That((Disk().ComponentDesigns.Count, Disk().GroundDesigns.Count), Is.EqualTo((0, 0)));

        void NothingIsBack()
        {
            Assert.That(info.ComponentDesigns.Values.Where(c => c.Name == "Loose Part").Select(c => c.IsDeleted), Is.EqualTo(new[] { true }));
            Assert.That(data.GroundComponents.Values.Where(c => c.Name == "Loose Rifle").Select(c => c.Deleted), Is.EqualTo(new[] { true }));
            Assert.That(data.GroundDesigns.Values.Where(d => d.Name == "Loose Trooper").Select(d => d.Deleted), Is.EqualTo(new[] { true }));
        }
        FactionProfileLibrary.EvaluateUnlocks(kit.Game, faction);
        NothingIsBack();
        // Nor when the library is switched off and on again, also with a design that waits for the deleted part.
        info.ProfileState!.PendingShips.Add(new SavedShipDesign { Name = "Waits", ArmorId = info.Data.Armor.Keys.First(), Components = { new SavedNamedComponentCount("Loose Part", 1, part.UniqueID) } });
        Done(new SetFactionProfileLibraryEnabledCommand(faction.Id, false));
        Done(new SetFactionProfileLibraryEnabledCommand(faction.Id, true));
        NothingIsBack();
        Assert.That(info.ShipDesigns.Values.Any(s => s.Name == "Waits"), Is.False);
    }

    [Test]
    public void AChangedGroundGroup_ReplacesItsOldSelfInTheProfile_AndADeletedOneLeavesIt()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        string folder = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Regroup", LibraryEnabled = true });
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);
        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;
        string Done(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        string Group(string id, string name, params (string Design, int Count)[] members)
            => Done(new SaveGroundGroupCommand(faction.Id, new GroundGroupSpec(id, name, members.ToDictionary(m => m.Design, m => m.Count))));
        string Formation(string id, string name, Dictionary<string, int> groups, Dictionary<string, int> formations)
            => Done(new SaveGroundFormationCommand(faction.Id, new GroundFormationSpec(id, name, groups, formations)));

        // A group of its own, and one that was saved with a unit design.
        string squad = Group("", "Squad", ("rifle-soldier", 4)), spare = Group("", "Spare", ("tank", 1));
        string trooper = Done(new SaveGroundDesignCommand(faction.Id, new GroundDesignSpec("Trooper", "species-human", kit.Game.StartingGameData.GroundDesigns["rifle-soldier"].Components, 6)));
        string company = Formation("", "Company", new() { [squad] = 2, [trooper] = 1 }, new());
        Formation("", "Battalion", new(), new() { [company] = 3 });

        Assert.That(Group(squad, "Big squad", ("rifle-soldier", 8)), Is.EqualTo(squad));
        Assert.That(Group(trooper, "Trooper", (trooper, 3), ("tank", 1)), Is.EqualTo(trooper));
        Assert.That(Formation(company, "Big company", new() { [squad] = 2, [trooper] = 1 }, new()), Is.EqualTo(company));
        Done(new DeleteGroundFormationCommand(faction.Id, spare));

        var disk = FactionProfileStore.Load(_tempDir, folder)!;
        Assert.That(disk.GroundGroups.Select(g => g.Name), Is.EquivalentTo(new[] { "Big squad", "Trooper" }));
        Assert.That(disk.GroundFormations.Select(f => f.Name), Is.EquivalentTo(new[] { "Big company", "Battalion" }));

        // The next campaign has them as they were changed, and nothing of what they were.
        var next = OrdnanceTestKit.Quickstart();
        FactionProfileLibrary.AttachAndApply(next.Game, next.Faction, _tempDir, folder);
        var data = next.Game.StartingGameData;
        var groups = data.GroundGroups.Values.Where(g => g.OwnerFactionId == next.Faction.Id).ToDictionary(g => g.Name);
        Assert.That(groups.Keys, Is.EquivalentTo(new[] { "Big squad", "Trooper" }));
        Assert.That(groups["Big squad"].Members, Is.EquivalentTo(new Dictionary<string, int> { ["rifle-soldier"] = 8 }));
        Assert.That(groups["Trooper"].Members.ToDictionary(m => data.GroundDesigns[m.Key].Name, m => m.Value), Is.EquivalentTo(new Dictionary<string, int> { ["Trooper"] = 3, [data.GroundDesigns["tank"].Name] = 1 }));
        var formations = data.GroundFormations.Values.Where(f => f.OwnerFactionId == next.Faction.Id).ToDictionary(f => f.Name);
        Assert.That(formations["Big company"].Groups, Is.EquivalentTo(new Dictionary<string, int> { [groups["Big squad"].UniqueID] = 2, [groups["Trooper"].UniqueID] = 1 }));
        Assert.That(formations["Battalion"].Formations, Is.EquivalentTo(new Dictionary<string, int> { [formations["Big company"].UniqueID] = 3 }));
        Assert.That(InfoOf(next.Faction).ProfileState!.PendingCount, Is.EqualTo(0));
    }

    [Test]
    public void ToggleOff_SkipsImportAndAutoSave_UntilReEnabled()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        var info = InfoOf(faction);
        var template = info.Data.ComponentTemplates.Values.First();

        var profile = new FactionProfileData
        {
            Name = "Toggle Test",
            LibraryEnabled = false,
            ComponentDesigns = { new SavedComponentDesign { Name = "Deferred Part", TemplateId = template.UniqueID } },
        };
        string folder = FactionProfileStore.CreateNew(_tempDir, profile);
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);

        // While disabled, saved designs are not unlocked and new saves do not write to disk.
        Assert.That(info.ComponentDesigns.Values.Any(c => c.Name == "Deferred Part"), Is.False);
        Assert.That(info.ProfileState!.PendingCount, Is.EqualTo(1));

        using var server = new EngineGameServer(kit.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = faction.Id }).Session;

        Assert.That(server.SubmitCommand(session, new CreateComponentDesignCommand(faction.Id, template.UniqueID, "Not AutoSaved", Array.Empty<DesignerInput>())).Accepted, Is.True);
        Assert.That(FactionProfileStore.Load(_tempDir, folder)!.ComponentDesigns.Any(c => c.Name == "Not AutoSaved"), Is.False);

        // Toggling the profile library ON via command unlocks pending designs and re-enables auto-save!
        var toggleOn = server.SubmitCommand(session, new SetFactionProfileLibraryEnabledCommand(faction.Id, true));
        Assert.That(toggleOn.Accepted, Is.True, toggleOn.RejectionReason);
        Assert.That(info.ComponentDesigns.Values.Any(c => c.Name == "Deferred Part"), Is.True);
        Assert.That(info.ProfileState.PendingCount, Is.EqualTo(0));

        Assert.That(server.SubmitCommand(session, new CreateComponentDesignCommand(faction.Id, template.UniqueID, "Now AutoSaved", Array.Empty<DesignerInput>())).Accepted, Is.True);
        Assert.That(FactionProfileStore.Load(_tempDir, folder)!.ComponentDesigns.Any(c => c.Name == "Now AutoSaved"), Is.True);
    }

    [Test]
    public void SaveAndLoad_PreservesPendingProfileDesigns_AndUnlocksAfterReload()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var faction = kit.Faction;
        var info = InfoOf(faction);

        var template = info.Data.ComponentTemplates.Values.First();
        string templateId = template.UniqueID;
        info.Data.ComponentTemplates.Remove(templateId);
        info.Data.LockedComponentTemplates[templateId] = template;

        var profile = new FactionProfileData
        {
            Name = "SaveLoad Profile",
            LibraryEnabled = true,
            ComponentDesigns = { new SavedComponentDesign { Name = "Reloaded Module", TemplateId = templateId } },
        };
        string folder = FactionProfileStore.CreateNew(_tempDir, profile);
        FactionProfileLibrary.AttachAndApply(kit.Game, faction, _tempDir, folder);
        Assert.That(info.ProfileState!.PendingCount, Is.EqualTo(1));

        string savePath = Path.Combine(_tempDir, "profile-save.json.gz");
        Game.SaveToFile(kit.Game, savePath);

        var reloaded = Game.LoadFromFile(savePath);
        FactionProfileLibrary.BindProfilesRoot(reloaded, _tempDir);
        var reloadedFaction = reloaded.Factions[faction.Id];
        var reloadedInfo = InfoOf(reloadedFaction);

        Assert.That(reloadedInfo.ProfileState, Is.Not.Null);
        Assert.That(reloadedInfo.ProfileState!.ProfileName, Is.EqualTo("SaveLoad Profile"));
        Assert.That(reloadedInfo.ProfileState.PendingCount, Is.EqualTo(1));

        // Unlock the template after reload -> pending design unlocks cleanly!
        reloadedInfo.Data.Unlock(templateId);
        Assert.That(FactionProfileLibrary.EvaluateUnlocks(reloaded, reloadedFaction), Is.EqualTo(1));
        Assert.That(reloadedInfo.ComponentDesigns.Values.Any(c => c.Name == "Reloaded Module"), Is.True);
    }

    [Test]
    public void ShipLiverySpec_SpecularFields_RoundTrip_Resolve_Validate_AndIsEmpty()
    {
        // IsEmpty returns false when only specular is set
        var specOnly = new ShipLiverySpec(PrimarySpecular: 0.5f);
        Assert.That(specOnly.IsEmpty(), Is.False);
        Assert.That(new ShipLiverySpec().IsEmpty(), Is.True);

        // Validate rejects out-of-range and non-finite specular values
        Assert.That(new ShipLiverySpec(PrimarySpecular: -0.1f).Problems(), Is.Not.Empty);
        Assert.That(new ShipLiverySpec(AccentSpecular: 1.2f).Problems(), Is.Not.Empty);
        Assert.That(new ShipLiverySpec(SecondarySpecular: float.NaN).Problems(), Is.Not.Empty);
        Assert.That(new ShipLiverySpec(PrimarySpecular: float.PositiveInfinity).Problems(), Is.Not.Empty);

        // Valid speculars pass Problems() and round-trip through FactionProfileStore JSON
        var valid = new ShipLiverySpec(
            Primary: "#335577",
            Accent: "#EEAA22",
            Secondary: "#F0F2F4",
            Pattern: LiveryPattern.Chevrons,
            Emblem: 3,
            CodePrefix: "TC",
            PrimarySpecular: 0.25f,
            AccentSpecular: 0.85f,
            SecondarySpecular: 0.60f);
        Assert.That(valid.Problems(), Is.Empty);

        var profile = new FactionProfileData { Name = "Specular Corp", Abbreviation = "SC", ShipLivery = valid };
        string folder = FactionProfileStore.CreateNew(_tempDir, profile);
        var loaded = FactionProfileStore.Load(_tempDir, folder);
        Assert.That(loaded?.ShipLivery, Is.EqualTo(valid));

        // Summary also carries ShipLivery for Quick Start dropdown swatches
        var summaries = FactionProfileStore.ListProfiles(_tempDir);
        Assert.That(summaries.Single(s => s.FolderName == folder).ShipLivery, Is.EqualTo(valid));

        // Resolve: ship class overrides faction per specular channel, null inherits
        var classOverride = new ShipLiverySpec(AccentSpecular: 0.10f);
        var resolved = ShipLiverySpec.Resolve(classOverride, valid);
        Assert.That(resolved, Is.Not.Null);
        Assert.That(resolved!.PrimarySpecular, Is.EqualTo(0.25f));
        Assert.That(resolved.AccentSpecular, Is.EqualTo(0.10f));
        Assert.That(resolved.SecondarySpecular, Is.EqualTo(0.60f));
    }

    [Test]
    public void FactionProfileStore_LastPlayedProfile_PersistsAndFallsBackWhenDeleted()
    {
        // Initially nothing recorded
        Assert.That(FactionProfileStore.GetLastPlayedProfileFolder(_tempDir), Is.Null);
        Assert.That(FactionProfileStore.TryGetLastPlayedProfileChoice(_tempDir, out var initialFolder, out bool initialNone), Is.False);
        Assert.That(initialFolder, Is.Null);
        Assert.That(initialNone, Is.False);

        string f1 = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Alpha Fleet", Abbreviation = "AF" });
        string f2 = FactionProfileStore.CreateNew(_tempDir, new FactionProfileData { Name = "Beta Guild", Abbreviation = "BG" });

        // Persist f1
        FactionProfileStore.SetLastPlayedProfileFolder(_tempDir, f1);
        Assert.That(FactionProfileStore.GetLastPlayedProfileFolder(_tempDir), Is.EqualTo(f1));
        Assert.That(FactionProfileStore.TryGetLastPlayedProfileChoice(_tempDir, out var got1, out bool none1), Is.True);
        Assert.That(got1, Is.EqualTo(f1));
        Assert.That(none1, Is.False);

        // Overwrite with f2
        FactionProfileStore.SetLastPlayedProfileFolder(_tempDir, f2);
        Assert.That(FactionProfileStore.GetLastPlayedProfileFolder(_tempDir), Is.EqualTo(f2));

        // Explicit "None" persists as explicitNone = true
        FactionProfileStore.SetLastPlayedProfileFolder(_tempDir, null);
        Assert.That(FactionProfileStore.GetLastPlayedProfileFolder(_tempDir), Is.Null);
        Assert.That(FactionProfileStore.TryGetLastPlayedProfileChoice(_tempDir, out var gotNone, out bool isNone), Is.True);
        Assert.That(gotNone, Is.Null);
        Assert.That(isNone, Is.True);

        // Point back to f2, then delete f2 on disk -> falls back cleanly
        FactionProfileStore.SetLastPlayedProfileFolder(_tempDir, f2);
        Directory.Delete(Path.Combine(_tempDir, f2), recursive: true);
        Assert.That(FactionProfileStore.GetLastPlayedProfileFolder(_tempDir), Is.Null);
        Assert.That(FactionProfileStore.TryGetLastPlayedProfileChoice(_tempDir, out var gotDeleted, out bool deletedNone), Is.False);
        Assert.That(gotDeleted, Is.Null);
        Assert.That(deletedNone, Is.False);
    }

    [Test]
    public void ShipLivery_AndRenderer_ApplyPerColourSpecular()
    {
        var matte = Pulsar4X.Client.Rendering.ShipLivery.Of(1, new ShipLiverySpec(
            Primary: "#406080", Accent: "#C04020", Secondary: "#D0D0D0",
            Pattern: LiveryPattern.Collars, Emblem: 0));
        var glossy = Pulsar4X.Client.Rendering.ShipLivery.Of(1, new ShipLiverySpec(
            Primary: "#406080", Accent: "#C04020", Secondary: "#D0D0D0",
            Pattern: LiveryPattern.Collars, Emblem: 0,
            PrimarySpecular: 0.9f, AccentSpecular: 0.8f, SecondarySpecular: 0.5f));

        Assert.That(matte.PrimarySpecular, Is.EqualTo(0f));
        Assert.That(glossy.PrimarySpecular, Is.EqualTo(0.9f));
        Assert.That(glossy.AccentSpecular, Is.EqualTo(0.8f));
        Assert.That(glossy.SecondarySpecular, Is.EqualTo(0.5f));
        Assert.That(matte, Is.Not.EqualTo(glossy));

        // EmblemShapes is public and yields valid polygons for every emblem
        for (int i = 0; i < ShipLiverySpec.Emblems; i++)
        {
            var shapes = Pulsar4X.Client.Rendering.ShipLivery.EmblemShapes(i);
            Assert.That(shapes.Length, Is.GreaterThan(0));
            Assert.That(shapes.All(p => p.Length >= 3), Is.True);
        }

        // ShipSkin.Livery carries AccentSpecular & SecondarySpecular onto SkinPiece, and ShipModelRenderer adds specular sheen
        var mesh = ShipTextureTests.Ship();
        var skin = Pulsar4X.Client.Rendering.ShipSkin.For(mesh);
        var glossyPaint = skin.Livery(glossy);
        Assert.That(glossyPaint.Pieces.Any(p => Math.Abs(p.Specular - 0.8f) < 1e-4f), Is.True);
        Assert.That(glossyPaint.Pieces.Any(p => Math.Abs(p.Specular - 0.5f) < 1e-4f), Is.True);

        var rMatte = new Pulsar4X.Client.Rendering.ShipModelRenderer();
        var rGloss = new Pulsar4X.Client.Rendering.ShipModelRenderer();
        rMatte.Build(mesh, 0.3, 2, 500, 400, 0.6, 0.35, -0.9, (160, 160, 160), (90, 175, 255), 1, skin: skin, livery: matte);
        rGloss.Build(mesh, 0.3, 2, 500, 400, 0.6, 0.35, -0.9, (160, 160, 160), (90, 175, 255), 1, skin: skin, livery: glossy);
        Assert.That(rGloss.TriangleCount, Is.EqualTo(rMatte.TriangleCount));
        double matteSum = rMatte.Vertices.ToArray().Sum(v => (double)v.Color.R + v.Color.G + v.Color.B);
        double glossSum = rGloss.Vertices.ToArray().Sum(v => (double)v.Color.R + v.Color.G + v.Color.B);
        Assert.That(glossSum, Is.GreaterThan(matteSum), "specular livery should brighten star-facing hull & paint vertices");
    }
}
