using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Tests
{
    /// <summary>A browser tab: sends frames as our script does, and keeps the raw text of everything it is sent.</summary>
    internal sealed class BrowserTab : IDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private int _nextId;
        public readonly List<string> Raw = new();

        public static async Task<BrowserTab> Open(int port, string? origin = null)
        {
            var tab = new BrowserTab();
            if (origin != null) tab._socket.Options.SetRequestHeader("Origin", origin);
            await tab._socket.ConnectAsync(new Uri($"ws://localhost:{port}/ws"), new CancellationTokenSource(5000).Token);
            return tab;
        }

        public Task Send(string op, object? body = null, int id = 0)
            => _socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { Op = op, Id = id, Body = body }, WireJson.Options),
                WebSocketMessageType.Text, true, CancellationToken.None);

        private async Task<JsonElement?> Receive(int ms)
        {
            using var message = new MemoryStream();
            var buffer = new byte[16384];
            using var timeout = new CancellationTokenSource(ms);
            while (true)
            {
                WebSocketReceiveResult got;
                try { got = await _socket.ReceiveAsync(buffer, timeout.Token); }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException) { return null; }
                if (got.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, got.Count);
                if (!got.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(message.ToArray());
                Raw.Add(text);
                return JsonDocument.Parse(text).RootElement;
            }
        }

        /// <summary>Reads on until a frame fits, and returns its body.</summary>
        public async Task<JsonElement> Until(Func<JsonElement, bool> fits, string what)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                if (await Receive(10_000) is not { } frame) break;
                if (fits(frame)) return frame.GetProperty("Body");
            }
            Assert.Fail("never received " + what);
            return default;
        }

        public async Task<JsonElement> Ask(string op, object body)
        {
            int id = ++_nextId;
            await Send(op, body, id);
            return await Until(f => f.GetProperty("Op").GetString() == "response" && f.GetProperty("Id").GetInt32() == id, "the answer to " + op);
        }

        public Task<JsonElement> Event(string type, Func<JsonElement, bool>? fits = null)
            => Until(f => f.GetProperty("Op").GetString() == "event" && f.GetProperty("Body").GetProperty("Type").GetString() == type
                && (fits == null || fits(f.GetProperty("Body"))), type);

        public Task<JsonElement> Connect(int? faction, string? credential)
            => Ask("connect", new { PlayerName = "Tab", FactionId = faction, Credential = credential });

        /// <summary>True when nothing more than an answer to a harmless question comes: the connection is up, and silent.</summary>
        public async Task<bool> OnlyAnswersLobby()
        {
            int before = Raw.Count;
            await Ask("lobby", new { });
            return Raw.Count == before + 1;
        }

        // A cancelled receive already aborts the socket.
        public void Dispose() { _socket.Abort(); _socket.Dispose(); }
    }
}
