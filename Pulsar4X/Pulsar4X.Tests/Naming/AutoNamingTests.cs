using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Naming;

namespace Pulsar4X.Tests.Naming;

/// <summary>The token-based auto-naming engine: substitution, empty tokens, attribute tokens, rules, versions and ship tokens.</summary>
[TestFixture]
public class AutoNamingTests
{
    static readonly string[] None = Array.Empty<string>();

    static ComponentNameFacts Reactor(params NameAttribute[] attributes)
        => new("reactor", "Reactor", attributes, 2_000_000, 12.5, 1200);

    static readonly ComponentNameFacts Cargo = new("general-cargo-hold", "Cargo Hold", new[]
    {
        new NameAttribute("Shell Material", "Aluminium", false),
        new NameAttribute("Storage Volume", "500 m³", true),
        new NameAttribute("Power", "100 kW", true),
        new NameAttribute("Range", "3 km", true),
        new NameAttribute("Ejectable", "", false),
    }, 1500, 520, 80);

    static string Name(string pattern, ComponentNameFacts facts, params string[] existing) => AutoNaming.ComponentName(pattern, facts, existing);

    [Test]
    public void Tokens_AreReplaced_WithoutRegardToCase_AndUnknownTokensStayAsTyped()
    {
        Assert.That(Name("{template} {ATTR1} {Attr2}", Cargo), Is.EqualTo("Cargo Hold 500 m³ 100 kW"));
        Assert.That(Name("{ Template }-{Powr}", Cargo), Is.EqualTo("Cargo Hold-{Powr}"), "a typo shows");
        Assert.That(Name("{Mass} / {Volume} / {Cost}", Cargo), Is.EqualTo("1.5 t / 520 m³ / 80 BP"));
        Assert.That(Name("Hold", Cargo), Is.EqualTo("Hold"), "plain text is kept");
    }

    [Test]
    public void EmptyTokens_CollapseWithTheirSeparators()
    {
        var facts = Reactor(new NameAttribute("Mass", "500 kg", true));
        Assert.That(Name("{Template} {Attr1} {Attr2}", facts), Is.EqualTo("Reactor 500 kg"), "no trailing space");
        Assert.That(Name("{Template}  {Attr2}   {Attr1}", facts), Is.EqualTo("Reactor 500 kg"), "no double space");
        Assert.That(Name("{Template} - {Attr2} - {Attr1}", facts), Is.EqualTo("Reactor - 500 kg"), "one dash between");
        Assert.That(Name("{Template} ({Attr2})", facts), Is.EqualTo("Reactor"), "no empty brackets");
        Assert.That(Name("{Template} ({Attr1} {Attr2})", facts), Is.EqualTo("Reactor (500 kg)"));
        Assert.That(Name("{Attr2}, {Template}", facts), Is.EqualTo("Reactor"), "no leading comma");
        Assert.That(Name("{Template} / {Attr2}", facts), Is.EqualTo("Reactor"), "no trailing slash");
        Assert.That(Name("{Template} {Attr2} - {Attr1}", facts), Is.EqualTo("Reactor - 500 kg"), "the punctuated side is kept");
        Assert.That(Name("{Template} {Attr2}{Ejectable} {Attr1}", Cargo with { Attributes = Cargo.Attributes.Take(2).ToList() }),
            Is.EqualTo("Cargo Hold {Ejectable} 500 m³"),
            "an attribute this template does not have is unknown, so it shows");
    }

    [Test]
    public void NamedAttributeTokens_MatchTheTemplatesAttributes_IncludingNamesWithSpaces()
    {
        Assert.That(Name("{Template} {Storage Volume}", Cargo), Is.EqualTo("Cargo Hold 500 m³"));
        Assert.That(Name("{storage volume} {StorageVolume} {Range}", Cargo), Is.EqualTo("500 m³ 500 m³ 3 km"), "case and spaces ignored");
        Assert.That(Name("{Shell Material} {Template}", Cargo), Is.EqualTo("Aluminium Cargo Hold"));
        Assert.That(Name("{Template} {Ejectable} {Power}", Cargo), Is.EqualTo("Cargo Hold 100 kW"), "an unticked option drops out");
        Assert.That(AutoNaming.NamedAttributeTokens(Cargo), Is.EqualTo(new[] { "Shell Material", "Storage Volume", "Power", "Range", "Ejectable" }));
        Assert.That(AutoNaming.NamedAttributeTokens(Reactor(new NameAttribute("Mass", "1 t", true))), Is.Empty,
            "an attribute named like a generic token has no chip of its own (it is {Attr1})");
    }

    [Test]
    public void BodyAndStar_AreFilledFromTheFacts_AndDropOutWhenThereIsNone()
    {
        var atLuna = Cargo with { Body = "Luna", Star = "Sol" };
        Assert.That(Name("{Template} {Body} ({star}) {Roman}", atLuna), Is.EqualTo("Cargo Hold Luna (Sol) I"));
        Assert.That(Name("{Template} {Body} {Roman}", atLuna, "Cargo Hold Luna I", "Cargo Hold Mars IV"),
            Is.EqualTo("Cargo Hold Luna II"), "each world is numbered on its own");
        Assert.That(Name("{Template} - {Body} ({Star}) {Roman}", Cargo), Is.EqualTo("Cargo Hold - I"), "no picker: both drop out");
        Assert.That(Name(NamingRules.DefaultComponentRule, atLuna), Is.EqualTo(Name(NamingRules.DefaultComponentRule, Cargo)),
            "a rule without them does not change");
        Assert.That(AutoNaming.ComponentTokens, Does.Contain("Body").And.Contain("Star"), "offered as chips");
        Assert.That(AutoNaming.ShipTokens, Does.Not.Contain("Body").And.Not.Contain("Star"), "the ship designer has no picker");
    }

    [Test]
    public void PlaceLine_ShowsWhatAPlaceTokenStandsFor()
    {
        Assert.That(AutoNameField.PlaceLine("Body", "Luna"), Is.EqualTo("{Body} = Luna"));
        Assert.That(AutoNameField.PlaceLine("Star", ""), Is.EqualTo("{Star} = (none: the token drops out)"));
    }

    [Test]
    public void Attr1Attr2_AreTheFirstSliders_ElseMassThenVolume()
    {
        Assert.That(Name("{Attr1}|{Attr2}", Cargo), Is.EqualTo("500 m³|100 kW"), "the dropdown before them is not a slider");
        var none = Reactor(new NameAttribute("Fuel Type", "", false));
        Assert.That(Name("{Template} {Attr1} {Attr2}", none), Is.EqualTo("Reactor 2,000 t 12.5 m³"), "no sliders: mass, then volume");
        var one = Reactor(new NameAttribute("Lifetime", "30 s", true));
        Assert.That(Name("{Template} {Attr1} {Attr2}", one), Is.EqualTo("Reactor 30 s"), "one slider: Attr2 is empty");
    }

    [Test]
    public void Quantities_AreFormattedWithCleanUnits()
    {
        Assert.That(AutoNaming.FormatQuantity(100, "kW"), Is.EqualTo("100 kW"));
        Assert.That(AutoNaming.FormatQuantity(100, "KW"), Is.EqualTo("100 kW"));
        Assert.That(AutoNaming.FormatQuantity(2_000_000, "kg"), Is.EqualTo("2,000 t"));
        Assert.That(AutoNaming.FormatQuantity(1500, "kW"), Is.EqualTo("1.5 MW"));
        Assert.That(AutoNaming.FormatQuantity(12.345, "m^3"), Is.EqualTo("12.3 m³"));
        Assert.That(AutoNaming.FormatQuantity(40, "percent"), Is.EqualTo("40%"));
        Assert.That(AutoNaming.FormatQuantity(1200, "unknown"), Is.EqualTo("1,200"));
        Assert.That(AutoNaming.FormatQuantity(1200, "nm"), Is.EqualTo("1,200 nm"), "nanometres do not become anything else");
        Assert.That(AutoNaming.FormatQuantity(0.25, "m"), Is.EqualTo("0.25 m"));
        Assert.That(AutoNaming.FormatQuantity(7, "EvP"), Is.EqualTo("7 EvP"), "an unknown unit is kept");
    }

    [Test]
    public void TemplateRule_ReplacesTheFactionDefault_ForThatTemplateOnly()
    {
        var rules = new NamingRules();
        Assert.That(rules.ComponentRuleFor("reactor"), Is.EqualTo(NamingRules.DefaultComponentRule));
        Assert.That(rules.ShipRule, Is.EqualTo(NamingRules.DefaultShipRule));
        rules.ComponentRule = "{Template} {Mark}";
        rules.TemplateRules["general-cargo-hold"] = "{Storage Volume} Hold {Roman}";
        Assert.That(rules.ComponentRuleFor("reactor"), Is.EqualTo("{Template} {Mark}"));
        Assert.That(rules.ComponentRuleFor(null), Is.EqualTo("{Template} {Mark}"));
        Assert.That(Name(rules.ComponentRuleFor(Cargo.TemplateId), Cargo), Is.EqualTo("500 m³ Hold I"));
        var copy = rules.Clone();
        copy.TemplateRules.Clear();
        Assert.That(rules.TemplateRules, Has.Count.EqualTo(1), "a clone has its own template rules");
    }

    [Test]
    public void Versions_AreOneMoreThanTheHighestOfTheSameName_AndNeverDuplicate()
    {
        var facts = Reactor(new NameAttribute("Mass", "500 kg", true));
        const string rule = "{Template} {Attr1} {Roman}";
        Assert.That(Name(rule, facts), Is.EqualTo("Reactor 500 kg I"), "none yet");
        Assert.That(Name(rule, facts, "Reactor 500 kg I"), Is.EqualTo("Reactor 500 kg II"));
        Assert.That(Name(rule, facts, "Reactor 500 kg I", "reactor 500 KG ii"), Is.EqualTo("Reactor 500 kg III"), "case ignored");
        Assert.That(Name(rule, facts, "Reactor 500 kg IV"), Is.EqualTo("Reactor 500 kg V"), "after the highest, not count + 1");
        Assert.That(Name(rule, facts, "Reactor 500 kg"), Is.EqualTo("Reactor 500 kg II"), "an unnumbered name counts as I");
        Assert.That(Name(rule, facts, "Reactor 500 kg 3"), Is.EqualTo("Reactor 500 kg IV"), "a number in digits counts");
        Assert.That(Name(rule, facts, "Reactor 1 t II", "Reactor 500 kg Iron"), Is.EqualTo("Reactor 500 kg I"),
            "other names (and words that are not numerals) do not count");
        Assert.That(Name("{Template} {Mark}", facts, "Reactor Mk I", "Reactor Mk II"), Is.EqualTo("Reactor Mk III"));
        Assert.That(Name("{Template} v{Version}", facts, "Reactor vI"), Is.EqualTo("Reactor vII"));
        Assert.That(Name("{Roman} {Template}", facts, "I Reactor", "II Reactor"), Is.EqualTo("III Reactor"), "anywhere in the name");
        Assert.That(Name("{Template}", facts, "Reactor"), Is.EqualTo("Reactor"), "no version token, no numbering");
        Assert.That(Name("{Attr2} {Roman}", facts), Is.Empty, "a numeral alone is no name");
    }

    [Test]
    public void RomanNumerals_RoundTrip()
    {
        var expected = new Dictionary<int, string> { [1] = "I", [2] = "II", [3] = "III", [4] = "IV", [9] = "IX", [14] = "XIV", [40] = "XL", [1999] = "MCMXCIX" };
        foreach (var (n, numeral) in expected)
        {
            Assert.That(AutoNaming.ToRoman(n), Is.EqualTo(numeral));
            Assert.That(AutoNaming.FromRoman(numeral), Is.EqualTo(n));
            Assert.That(AutoNaming.FromRoman(numeral.ToLowerInvariant()), Is.EqualTo(n));
        }
        Assert.That(AutoNaming.FromRoman("IIII"), Is.Null);
        Assert.That(AutoNaming.FromRoman("VX"), Is.Null);
        Assert.That(AutoNaming.FromRoman("Iron"), Is.Null);
    }

    [Test]
    public void ShipTokens_RoleClassTonnageSpeedAndVersions()
    {
        var facts = new ShipNameFacts("Freighter", "Medium", 1_250_000, 4321, 900);
        Assert.That(AutoNaming.ShipName(NamingRules.DefaultShipRule, facts, None), Is.EqualTo("Freighter 1,250 t I"));
        Assert.That(AutoNaming.ShipName(NamingRules.DefaultShipRule, facts, new[] { "Freighter 1,250 t I" }), Is.EqualTo("Freighter 1,250 t II"));
        Assert.That(AutoNaming.ShipName("{Class} {Role} {Speed} {Mark}", facts, None), Is.EqualTo("Medium Freighter 4.32 km/s Mk I"));
        Assert.That(AutoNaming.ShipName("{role} ({DeltaV}) {Cost}", facts, None), Is.EqualTo("Freighter (4.32 km/s) 900 BP"));
        var bare = new ShipNameFacts("", "", 300_000, 0, 0);
        Assert.That(AutoNaming.ShipName("{Class} {Role} - {Tonnage} {Speed} {Roman}", bare, None), Is.EqualTo("300 t I"), "empty role and class collapse");
        Assert.That(AutoNaming.ShipName("{Role} {Template}", bare, None), Is.EqualTo("{Template}"), "component tokens are unknown to ships");
        Assert.That(AutoNaming.ShipName(NamingRules.DefaultShipRule, new ShipNameFacts("", "", 0, 0, 0), None), Is.Empty);
    }

    [Test]
    public void ShipRoleAndClass_AreWorkedOutFromTheParts()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        using var scope = game.EnterScope();
        ComponentDesign Part(string type, long mass) => new() { ComponentType = type, MassPerUnit = mass, Name = type };
        var gun = Part("Weapon", 2000);
        var hold = Part("Cargo Hold", 1000);
        var engine = Part("Engine", 50_000);
        Assert.That(DesignNaming.ShipRole(new[] { (gun, 1), (hold, 3), (engine, 1) }, false), Is.EqualTo("Freighter"), "most mass wins; engines do not count");
        Assert.That(DesignNaming.ShipRole(new[] { (gun, 2), (hold, 1) }, false), Is.EqualTo("Warship"));
        Assert.That(DesignNaming.ShipRole(new[] { (gun, 2) }, true), Is.EqualTo("Tanker"), "the tanker flag says so");
        Assert.That(DesignNaming.ShipRole(new[] { (engine, 1) }, false), Is.Empty);
        Assert.That(DesignNaming.ShipClass(0), Is.Empty);
        Assert.That(DesignNaming.ShipClass(200_000), Is.EqualTo("Light"));
        Assert.That(DesignNaming.ShipClass(1_000_000), Is.EqualTo("Medium"));
        Assert.That(DesignNaming.ShipClass(20_000_000), Is.EqualTo("Heavy"));
        Assert.That(DesignNaming.ShipClass(80_000_000), Is.EqualTo("Super-heavy"));
    }

    [Test]
    public void ComponentFacts_ComeFromTheDesigner_InTemplateOrder()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock("fuel-tank");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates["fuel-tank"], data, factionTechDB);

        var facts = DesignNaming.ComponentFacts(designer);
        Assert.That(facts.TemplateId, Is.EqualTo("fuel-tank"));
        Assert.That(facts.TemplateName, Is.EqualTo("Fuel Tank"));
        var sliders = facts.Attributes.Where(a => a.IsSlider).Select(a => a.Name).ToList();
        Assert.That(sliders.Take(2), Is.EqualTo(new[] { "Tank Volume", "Tank Radius" }));
        string volume = AutoNaming.FormatQuantity(designer.ComponentDesignProperties["Tank Volume"].Value, "m^3");
        Assert.That(AutoNaming.ComponentName("{Template} {Attr1}", facts, None), Is.EqualTo("Fuel Tank " + volume));
        Assert.That(volume, Does.EndWith(" m³"));
        Assert.That(AutoNaming.ComponentName("{Shell Material}", facts, None), Is.Not.Empty.And.Not.Contains("{"), "the dropdown's shown option");
        Assert.That(AutoNaming.NamedAttributeTokens(facts), Does.Contain("Tank Volume").And.Contain("Shell Material"));
    }

    [Test]
    public void AutoNameField_FollowsTheRule_UntilTheNameIsTyped()
    {
        var field = new AutoNameField();
        Assert.That(field.NameToShow("Old", "New"), Is.Null, "a loaded design keeps its name");
        field.StartNew();
        Assert.That(field.NameToShow("Old", "New"), Is.EqualTo("New"));
        Assert.That(field.NameToShow("New", "New"), Is.Null, "nothing to change");
        Assert.That(field.NameToShow("Old", " "), Is.Null, "never an empty name");
        field.Typed();
        Assert.That(field.NameToShow("Mine", "New"), Is.Null, "a typed name is not overwritten");
        field.Resume();
        Assert.That(field.NameToShow("Mine", "New"), Is.EqualTo("New"));
        field.KeepName();
        Assert.That(field.Auto, Is.False);

        Assert.That(AutoNameField.InsertToken("{Template} ", "Storage Volume"), Is.EqualTo("{Template} {Storage Volume}"));
        Assert.That(AutoNameField.InsertToken("", "Roman"), Is.EqualTo("{Roman}"));
    }

    [Test]
    public void MineTemplates_HaveABuiltInRule_ThatNamesTheMineral()
    {
        var rules = new NamingRules();
        foreach (var id in new[] { "dedicated-mine", "mantle-mine", "seabed-mine" })
        {
            Assert.That(rules.ComponentRuleFor(id), Is.EqualTo(NamingRules.DefaultMineRule), id);
            Assert.That(rules.UsesBuiltInTemplateRule(id), Is.True, id);
        }
        Assert.That(rules.ComponentRuleFor("fuel-tank"), Is.EqualTo(NamingRules.DefaultComponentRule), "other templates keep the default");
        Assert.That(rules.UsesBuiltInTemplateRule("fuel-tank"), Is.False);

        rules.TemplateRules["dedicated-mine"] = "{Template} {Roman}";
        Assert.That(rules.ComponentRuleFor("dedicated-mine"), Is.EqualTo("{Template} {Roman}"), "a template's own rule wins");
        Assert.That(rules.UsesBuiltInTemplateRule("dedicated-mine"), Is.False);

        rules.ComponentRule = "{Template} {Mark}";
        Assert.That(rules.ComponentRuleFor("mantle-mine"), Is.EqualTo("{Template} {Mark}"), "a changed faction default names mines too");
        Assert.That(rules.ComponentRuleFor("seabed-mine"), Is.EqualTo("{Template} {Mark}"));
    }

    [TestCase("dedicated-mine", "Mine")]
    [TestCase("mantle-mine", "Mantle Mine")]
    [TestCase("seabed-mine", "Seabed Mine")]
    public void MineDesigns_DefaultName_IncludesTheSelectedMineral(string templateId, string templateName)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(templateId);
        if (!data.ComponentTemplates.TryGetValue(templateId, out var template))
            template = data.LockedComponentTemplates[templateId];
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(template, data, factionTechDB);
        var rules = factionInfoDB.NamingRules;

        string DefaultName(IEnumerable<string> existing)
            => AutoNaming.ComponentName(rules.ComponentRuleFor(templateId), DesignNaming.ComponentFacts(designer), existing);

        string size = AutoNaming.ComponentName("{Attr1}", DesignNaming.ComponentFacts(designer), None);
        Assert.That(size, Is.Not.Empty, "the Area slider fills {Attr1}");
        string iron = DefaultName(None);
        Assert.That(iron, Is.EqualTo(templateName + " Iron " + size + " I"), "the default mineral");
        Assert.That(AutoNaming.ComponentName(NamingRules.DefaultComponentRule, DesignNaming.ComponentFacts(designer), None),
            Is.EqualTo(templateName + " " + size + " I"), "the plain default rule leaves the mineral out");

        var mineral = designer.ComponentDesignProperties["Mineral Type"];
        foreach (var choice in mineral.GuidDictionary.Keys.Where(k => k != "Iron").ToList())
        {
            mineral.SetValueFromDictionaryExpression(choice);
            designer.SetAttributes();
            Assert.That(DefaultName(None), Is.EqualTo(templateName + " " + choice + " " + size + " I"), choice);
        }

        mineral.SetValueFromDictionaryExpression("Copper");
        designer.SetAttributes();
        string copper = templateName + " Copper " + size + " I";
        Assert.That(DefaultName(new[] { copper }), Is.EqualTo(templateName + " Copper " + size + " II"), "a second design of the same mineral is numbered");
        mineral.SetValueFromDictionaryExpression("Iron");
        designer.SetAttributes();
        Assert.That(DefaultName(new[] { copper }), Is.EqualTo(iron), "another mineral is numbered on its own");

        designer.ComponentDesignProperties["Area"].SetValueFromInput(2_000_000);
        designer.SetAttributes();
        string bigger = AutoNaming.ComponentName("{Attr1}", DesignNaming.ComponentFacts(designer), None);
        Assert.That(bigger, Is.Not.EqualTo(size));
        Assert.That(DefaultName(None), Is.EqualTo(templateName + " Iron " + bigger + " I"), "the size still follows the Area slider");
    }
}
