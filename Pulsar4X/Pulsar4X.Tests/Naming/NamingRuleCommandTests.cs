using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Naming;

namespace Pulsar4X.Tests.Naming;

/// <summary>The faction's naming rules are set by <see cref="SaveNamingRuleCommand"/> and survive a save.</summary>
[TestFixture]
public class NamingRuleCommandTests : ApiTestBase
{
    FactionInfoDB Info(PlayerSession session) => _game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    [Test]
    public void Rules_AreSaved_Reset_AndKeptOverASave()
    {
        var session = Connect();
        var info = Info(session);
        string templateId = info.Data.ComponentTemplates.Keys.Concat(info.Data.LockedComponentTemplates.Keys).First();
        bool Save(NamingRuleScope scope, string? template, string? pattern)
            => _server.SubmitCommand(session, new SaveNamingRuleCommand(session.FactionId, scope, template, pattern)).Accepted;

        Assert.That(info.NamingRules.ComponentRule, Is.EqualTo(NamingRules.DefaultComponentRule));
        Assert.That(Save(NamingRuleScope.ComponentDefault, null, "{Template} {Mark}"), Is.True);
        Assert.That(Save(NamingRuleScope.ComponentTemplate, templateId, " {Power} {Roman} "), Is.True);
        Assert.That(Save(NamingRuleScope.Ship, null, "{Class} {Role} {Roman}"), Is.True);
        Assert.That(info.NamingRules.ComponentRuleFor("some-other-template"), Is.EqualTo("{Template} {Mark}"));
        Assert.That(info.NamingRules.ComponentRuleFor(templateId), Is.EqualTo("{Power} {Roman}"), "trimmed");
        Assert.That(info.NamingRules.ShipRule, Is.EqualTo("{Class} {Role} {Roman}"));

        Assert.That(Save(NamingRuleScope.ComponentTemplate, "no-such-template", "{Template}"), Is.False);
        Assert.That(Save(NamingRuleScope.ComponentTemplate, null, "{Template}"), Is.False);
        Assert.That(Save(NamingRuleScope.Ship, null, new string('x', 201)), Is.False);

        if (!Game.Load(Game.Save(_game)).Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var loaded)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(loaded.NamingRules.ComponentRule, Is.EqualTo("{Template} {Mark}"));
        Assert.That(loaded.NamingRules.ComponentRuleFor(templateId), Is.EqualTo("{Power} {Roman}"));
        Assert.That(loaded.NamingRules.ShipRule, Is.EqualTo("{Class} {Role} {Roman}"));

        Assert.That(Save(NamingRuleScope.ComponentTemplate, templateId, null), Is.True);
        Assert.That(info.NamingRules.TemplateRules, Is.Empty, "a template reset drops its own rule");
        Assert.That(Save(NamingRuleScope.ComponentDefault, null, " "), Is.True);
        Assert.That(info.NamingRules.ComponentRule, Is.EqualTo(NamingRules.DefaultComponentRule));
        Assert.That(Save(NamingRuleScope.Ship, null, null), Is.True);
        Assert.That(info.NamingRules.ShipRule, Is.EqualTo(NamingRules.DefaultShipRule));
    }
}
