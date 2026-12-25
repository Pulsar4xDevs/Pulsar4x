using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameEngine.Engine.Orders;

/// <summary>
/// Commander skill tracks. Not GoalTypes — map via <see cref="DomainOf"/>.
/// Command, Nav and Survey came first. Industry (formerly Construction) is next so saved
/// skill dictionaries keep their meaning. New domains go last for the same reason. Old saves and
/// JSON that still name the fourth domain Construction load as Industry. Sensors, Weapons and
/// Engineering are earned in the officer seats of those roles (<see cref="GameEngine.People.OfficerSeatsDB"/>).
/// </summary>
public enum SkillDomain
{
    Command,
    Nav,
    Survey,
    Industry,
    Trade,
    Sensors,
    Weapons,
    Engineering,
}

public static class SkillDomains
{
    /// <summary>
    /// Leaf <see cref="GoalType.MoveTo"/> is Nav; geo/grav survey is Survey;
    /// <see cref="GoalType.BootstrapColony"/> is Industry.
    /// Fleet rollup of any of those is Command. Unknown types: no domain (no XP).
    /// </summary>
    public static SkillDomain? DomainOf(GoalType type, bool isFleet)
    {
        if (isFleet)
        {
            return type is GoalType.MoveTo or GoalType.ServeyBodies or GoalType.ScanAnomalies or GoalType.SurveySystem
                or GoalType.FleetTrade or GoalType.FleetFreighter or GoalType.FleetMoveGoods or GoalType.FleetBootstrap
                or GoalType.FleetHubAndSpoke or GoalType.FleetPassengers
                ? SkillDomain.Command
                : null;
        }

        return type switch
        {
            GoalType.MoveTo => SkillDomain.Nav,
            GoalType.ServeyBodies or GoalType.ScanAnomalies => SkillDomain.Survey,
            GoalType.BootstrapColony => SkillDomain.Industry,
            _ => null,
        };
    }

    /// <summary>Player-facing line for the person card. One effect, not the grant rule.</summary>
    public static string Effect(SkillDomain domain) => domain switch
    {
        SkillDomain.Command => "Fleet orders pass down faster.",
        SkillDomain.Nav => "Warp drops lead the target.",
        SkillDomain.Survey => "Surveys finish faster.",
        SkillDomain.Industry => "Splits large factory jobs across lines once Factory split is known.",
        SkillDomain.Trade => "Compares same-body trade-partner prices once Price intel is known.",
        SkillDomain.Sensors => "Learned from new contacts, in a Sensors seat.",
        SkillDomain.Weapons => "Learned from weapons fired, in a Weapons seat.",
        SkillDomain.Engineering => "Learned from damage the ship survives, in an Engineering seat.",
        _ => "",
    };

    /// <summary>
    /// Parses a saved domain name or ordinal. "Construction" is the pre-rename name of Industry.
    /// </summary>
    public static bool TryParse(string? key, out SkillDomain domain)
    {
        domain = default;
        if (string.IsNullOrWhiteSpace(key))
            return false;
        if (string.Equals(key, "Construction", StringComparison.OrdinalIgnoreCase))
        {
            domain = SkillDomain.Industry;
            return true;
        }
        if (Enum.TryParse(key, true, out domain) && Enum.IsDefined(domain))
            return true;
        if (int.TryParse(key, out int n) && Enum.IsDefined(typeof(SkillDomain), n))
        {
            domain = (SkillDomain)n;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Reads and writes <see cref="Dictionary{SkillDomain, Int32}"/> with domain-name keys,
/// accepting the old "Construction" name as Industry.
/// </summary>
public sealed class SkillPointsConverter : JsonConverter<Dictionary<SkillDomain, int>>
{
    public override Dictionary<SkillDomain, int> ReadJson(JsonReader reader, Type objectType,
        Dictionary<SkillDomain, int>? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        var result = hasExistingValue && existingValue != null
            ? existingValue
            : new Dictionary<SkillDomain, int>();
        result.Clear();
        if (reader.TokenType == JsonToken.Null)
            return result;

        var raw = JObject.Load(reader);
        foreach (var prop in raw.Properties())
        {
            if (prop.Name.StartsWith("$", StringComparison.Ordinal))
                continue;
            if (!SkillDomains.TryParse(prop.Name, out var domain))
                continue;
            result[domain] = prop.Value.Type == JTokenType.Null ? 0 : prop.Value.Value<int>();
        }
        return result;
    }

    public override void WriteJson(JsonWriter writer, Dictionary<SkillDomain, int>? value, JsonSerializer serializer)
    {
        writer.WriteStartObject();
        if (value != null)
        {
            foreach (var kv in value)
            {
                writer.WritePropertyName(kv.Key.ToString());
                writer.WriteValue(kv.Value);
            }
        }
        writer.WriteEndObject();
    }
}
