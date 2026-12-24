using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Puts ground combat's own data (a whole battle, or an army's groups) in a save as one compressed text. They are plain data without
/// entities, and a battle holds some thousands of events: the save's own way, with a type and a reference id on every object, would make
/// each of them several times as long.
/// </summary>
public sealed class GroundBattleJson : JsonConverter
{
    static readonly JsonSerializer Plain = With(new PointJson(), new EventJson(With(new PointJson())));

    static JsonSerializer With(params JsonConverter[] converters) => JsonSerializer.Create(new JsonSerializerSettings
    {
        ObjectCreationHandling = ObjectCreationHandling.Replace, Culture = CultureInfo.InvariantCulture, Converters = converters,
    });

    public override bool CanConvert(Type objectType) => true;

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => writer.WriteValue(value == null ? null : Pack(value));

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
        => reader.Value is string packed ? Unpack(packed, objectType) : null;

    static string Pack(object value)
    {
        using var bytes = new MemoryStream();
        using (var zip = new GZipStream(bytes, CompressionLevel.Fastest))
        using (var text = new StreamWriter(zip, new UTF8Encoding(false)))
            Plain.Serialize(text, value, value.GetType());
        return Convert.ToBase64String(bytes.ToArray());
    }

    static object? Unpack(string packed, Type type)
    {
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress);
        using var text = new StreamReader(zip, Encoding.UTF8);
        return Plain.Deserialize(text, type);
    }

    internal static T Copy<T>(T value) where T : class => (T)Unpack(Pack(value), typeof(T))!;

    /// <summary>An event as the name of its class and what it holds. Nothing that is not an event can be asked for by name.</summary>
    sealed class EventJson : JsonConverter
    {
        readonly JsonSerializer _inside;
        public EventJson(JsonSerializer inside) => _inside = inside;

        public override bool CanConvert(Type objectType) => typeof(ClashEvent).IsAssignableFrom(objectType);

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            writer.WriteStartArray();
            writer.WriteValue(value!.GetType().Name);
            _inside.Serialize(writer, value, value.GetType());
            writer.WriteEndArray();
        }

        public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
        {
            string? name = reader.ReadAsString();
            if (typeof(ClashEvent).Assembly.GetType($"{typeof(ClashEvent).Namespace}.{name}") is not { } type || !typeof(ClashEvent).IsAssignableFrom(type))
                throw new JsonSerializationException($"'{name}' is not an event of a ground battle");
            reader.Read();
            object? e = _inside.Deserialize(reader, type);
            reader.Read();
            return e;
        }
    }

    sealed class PointJson : JsonConverter<Vec2d>
    {
        public override void WriteJson(JsonWriter writer, Vec2d value, JsonSerializer serializer)
        {
            writer.WriteStartArray();
            writer.WriteValue(value.X);
            writer.WriteValue(value.Y);
            writer.WriteEndArray();
        }

        public override Vec2d ReadJson(JsonReader reader, Type objectType, Vec2d existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            var point = new Vec2d(reader.ReadAsDouble()!.Value, reader.ReadAsDouble()!.Value);
            reader.Read();
            return point;
        }
    }
}
