using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Components;

/// <summary>
/// A save from before the fuel tank's two legacy shells were removed (11 Dec 2026) holds its own copies of the
/// fuel-tank template with them. On load each copy gets what the data now says: the legacy options leave the Shell
/// Material dropdown, a saved input or design JSON that still names one loads as stainless steel (the property's
/// FormerValues), and the old ids' presets give stainless steel. Designs already made keep their stored numbers until
/// they are edited. Running it again changes nothing.
/// </summary>
public static class FuelTankShellMigration
{
    const string TemplateId = "fuel-tank";
    const string ShellProperty = "Shell Material";
    const string Stainless = "stainless-steel";
    static readonly string[] LegacyShells = { "legacy-fuel-hold", "legacy-stainless-tank" };

    internal static void AfterLoad(Game game)
    {
        if (game.StartingGameData != null && game.StartingGameData.ComponentTemplates.TryGetValue(TemplateId, out var stored))
            Patch(stored);
        foreach (var faction in game.Factions.Values.Append(game.GameMasterFaction).Distinct())
        {
            if (faction == null || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.Data == null)
                continue;
            if (info.Data.ComponentTemplates.TryGetValue(TemplateId, out var unlocked) && unlocked != null)
                Patch(unlocked);
            if (info.Data.LockedComponentTemplates.TryGetValue(TemplateId, out var locked) && locked != null)
                Patch(locked);
        }
    }

    /// <summary>Removes the legacy shells from one copy of the fuel-tank template. Public for tests.</summary>
    public static void Patch(ComponentTemplateBlueprint template)
    {
        var shell = template.Properties?.FirstOrDefault(p => p.Name == ShellProperty);
        if (shell == null)
            return;

        shell.FormerValues ??= new Dictionary<string, string>();
        foreach (var legacy in LegacyShells)
        {
            shell.FormerValues.TryAdd(legacy, Stainless);
            var label = shell.DataDict?.FirstOrDefault(option => option.Value == "'" + legacy + "'").Key;
            if (label != null)
                shell.DataDict!.Remove(label);
        }

        if (template.FormerIds == null)
            return;
        foreach (var inputs in template.FormerIds.Values)
        {
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                if (input.Key != ShellProperty || !LegacyShells.Contains(input.AsString))
                    continue;
                input.Value = new JValue(Stainless);
                inputs[i] = input;
            }
        }
    }
}
