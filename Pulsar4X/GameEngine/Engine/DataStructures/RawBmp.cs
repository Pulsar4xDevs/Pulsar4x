using System;
using System.IO;
using System.IO.Compression;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pulsar4X.DataStructures
{
    /// <summary>
    /// Saved compactly by <see cref="RawBmpJsonConverter"/>: the pixels deflate-compressed (damage bitmaps are mostly one
    /// colour), instead of base64 of every byte.
    /// </summary>
    [JsonConverter(typeof(RawBmpJsonConverter))]
    public struct RawBmp
    {
        public byte[] ByteArray;
        public int Depth; //in bytes: in a picture bitmap this is the colour depth, ie a 8,8,8,8 bit rgba is 4 depth.
        public int Stride; //in a 32bit colour depth (ie 4 bits) this is 4 * width
        public int Width;
        public int Height;

        /// <summary>
        ///
        /// </summary>
        /// <param name="width">Canvas Width in pixels</param>
        /// <param name="height">Canvas Height in pixels</param>
        /// <param name="depth">Colour depth in bytes (default 4 for rgba)</param>
        public RawBmp(int width, int height, int depth = 4)
        {
            int size = depth * width * height;
            int stride = width * depth;

            ByteArray = new byte[size];
            Stride = stride;
            Depth = depth;
            Width = width;
            Height = height;
        }

        public void SetPixel( int x, int y, byte r, byte g, byte b, byte a)
        {
            int offset = (Stride * y) + (Depth * x);
            ByteArray[offset] = r;
            ByteArray[offset+1] = g;
            ByteArray[offset+2] = b;
            ByteArray[offset+3] = a;
        }

        public static void SetPixel(ref Byte[] buffer, int stride, int depth, int x, int y, byte r, byte g, byte b, byte a)
        {
            int offset = (stride * y) + (depth * x);
            buffer[offset] = r;
            buffer[offset+1] = g;
            buffer[offset+2] = b;
            buffer[offset+3] = a;
        }

        public int GetOffset(int x, int y)
        {
            return Stride * y + Depth * x;
        }

        public (byte r, byte g, byte b, byte a) GetPixel(int x, int y)
        {
            
            int colomn = x * Depth;
            int row = y * colomn;
            int stride = Width * Depth;
            
            int offset = (Stride * y) + (x * Depth);
            byte r = ByteArray[offset];
            byte g = ByteArray[offset + 1];
            byte b = ByteArray[offset + 2];
            byte a = ByteArray[offset + 3];
            return (r, g, b, a);
        }


    }

    /// <summary>
    /// Writes a <see cref="RawBmp"/> as <c>{"Width","Height","Depth","Stride","Deflate":base64}</c>, the pixels
    /// deflate-compressed. Reads that, and the older form with the pixels as a plain base64 <c>ByteArray</c> (bare or
    /// wrapped as <c>{"$type":"System.Byte[]","$value":...}</c>), so older saves still load.
    /// </summary>
    public sealed class RawBmpJsonConverter : JsonConverter<RawBmp>
    {
        public override void WriteJson(JsonWriter writer, RawBmp value, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(nameof(RawBmp.Width)); writer.WriteValue(value.Width);
            writer.WritePropertyName(nameof(RawBmp.Height)); writer.WriteValue(value.Height);
            writer.WritePropertyName(nameof(RawBmp.Depth)); writer.WriteValue(value.Depth);
            writer.WritePropertyName(nameof(RawBmp.Stride)); writer.WriteValue(value.Stride);
            writer.WritePropertyName("Deflate");
            if (value.ByteArray == null)
                writer.WriteNull();
            else
                writer.WriteValue(Deflate(value.ByteArray));
            writer.WriteEndObject();
        }

        public override RawBmp ReadJson(JsonReader reader, Type objectType, RawBmp existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
                return default;
            var o = JObject.Load(reader);
            var bmp = new RawBmp
            {
                Width = o.Value<int?>(nameof(RawBmp.Width)) ?? 0,
                Height = o.Value<int?>(nameof(RawBmp.Height)) ?? 0,
                Depth = o.Value<int?>(nameof(RawBmp.Depth)) ?? 0,
                Stride = o.Value<int?>(nameof(RawBmp.Stride)) ?? 0,
            };
            if (o.TryGetValue("Deflate", out var packed) && packed.Type == JTokenType.String)
                bmp.ByteArray = Inflate(Convert.FromBase64String((string)packed!));
            else if (o.TryGetValue(nameof(RawBmp.ByteArray), out var raw))
                bmp.ByteArray = raw.Type switch
                {
                    JTokenType.String => Convert.FromBase64String((string)raw!),
                    JTokenType.Bytes => (byte[])raw!,
                    JTokenType.Object when raw["$value"] is { } inner => Convert.FromBase64String((string)inner!),
                    _ => null!,
                };
            return bmp;
        }

        internal static string Deflate(byte[] bytes)
        {
            using var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
                deflate.Write(bytes, 0, bytes.Length);
            return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
        }

        internal static byte[] Inflate(byte[] packed)
        {
            using var input = new MemoryStream(packed);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            return output.ToArray();
        }
    }
}
