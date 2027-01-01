using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Pulsar4X.Api.Net;

/// <summary>
/// JSON serialization of the existing Pulsar4X.Api records for the network transport. The wire format is
/// the DTOs themselves (rule 2: send the records, not derived state), so there is no second schema.
///
/// Rule 1: the server deserializes untrusted input, so polymorphic types (<see cref="GameCommand"/>,
/// <see cref="IComponentView"/>) are resolved from a whitelist of concrete types in this assembly, never by
/// an arbitrary type name the sender supplies.
/// </summary>
public static class WireJson
{
    public static readonly JsonSerializerOptions Options = Build(withPolymorphism: true);
    private static readonly JsonSerializerOptions Inner = Build(withPolymorphism: false);

    private static JsonSerializerOptions Build(bool withPolymorphism)
    {
        var o = new JsonSerializerOptions
        {
            IncludeFields = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            MaxDepth = 64,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        if (withPolymorphism)
        {
            o.Converters.Add(new PolymorphicConverter<GameCommand>());
            o.Converters.Add(new PolymorphicConverter<IComponentView>());
        }
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static byte[] SerializeToUtf8<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8) => JsonSerializer.Deserialize<T>(utf8, Options);
    public static T? Deserialize<T>(JsonElement element) => element.Deserialize<T>(Options);

    private sealed class PolymorphicConverter<TBase> : JsonConverter<TBase>
    {
        private const string TypeKey = "$type";

        // Concrete types in the Api assembly only: the whitelist.
        private static readonly Dictionary<string, Type> Known = typeof(TBase).Assembly.GetTypes()
            .Where(t => typeof(TBase).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
            .ToDictionary(t => t.Name, t => t, StringComparer.Ordinal);

        public override TBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var node = JsonNode.Parse(ref reader) as JsonObject
                ?? throw new JsonException($"{typeof(TBase).Name} must be an object.");
            if (node[TypeKey]?.GetValue<string>() is not { } name || !Known.TryGetValue(name, out var type))
                throw new JsonException($"Unknown {typeof(TBase).Name} type.");
            node.Remove(TypeKey);
            return (TBase?)node.Deserialize(type, Inner);
        }

        public override void Write(Utf8JsonWriter writer, TBase value, JsonSerializerOptions options)
        {
            var type = value!.GetType();
            var node = JsonSerializer.SerializeToNode(value, type, Inner) as JsonObject ?? new JsonObject();
            var withType = new JsonObject { [TypeKey] = type.Name };
            foreach (var kv in node.ToArray())
            {
                node.Remove(kv.Key);
                withType[kv.Key] = kv.Value;
            }
            withType.WriteTo(writer);
        }
    }
}
