using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// The client log tail for feedback. The client has no log file: it writes to <see cref="Trace"/> (a console listener
/// in TRACE builds) and to <see cref="Console"/>. <see cref="Install"/> keeps the last <see cref="Capacity"/> lines of
/// both in memory: a trace listener, and a tee on Console.Out/Error that still writes through to the console.
/// </summary>
public static class FeedbackLog
{
    public const int Capacity = 500;

    static readonly object Gate = new();
    static readonly Queue<string> Lines = new();
    static bool _installed;

    /// <summary>Starts capturing (once). Call after any console trace listener is added, so lines are not doubled.</summary>
    public static void Install()
    {
        lock (Gate)
        {
            if (_installed)
                return;
            _installed = true;
        }
        Trace.Listeners.Add(new RingTraceListener());
        Console.SetOut(new TeeWriter(Console.Out, "out"));
        Console.SetError(new TeeWriter(Console.Error, "err"));
    }

    /// <summary>Adds one line to the tail (also used by tests).</summary>
    public static void Append(string line)
    {
        lock (Gate)
        {
            Lines.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} {line}");
            while (Lines.Count > Capacity)
                Lines.Dequeue();
        }
    }

    /// <summary>A copy of the captured lines, oldest first.</summary>
    public static IReadOnlyList<string> Snapshot()
    {
        lock (Gate)
            return Lines.ToArray();
    }

    internal static void ClearForTests()
    {
        lock (Gate)
            Lines.Clear();
    }

    sealed class RingTraceListener : TraceListener
    {
        readonly StringBuilder _partial = new();

        public override void Write(string? message)
        {
            lock (_partial)
                _partial.Append(message);
        }

        public override void WriteLine(string? message)
        {
            string line;
            lock (_partial)
            {
                line = _partial.Append(message).ToString();
                _partial.Clear();
            }
            Append("[trace] " + line);
        }
    }

    sealed class TeeWriter : TextWriter
    {
        readonly TextWriter _inner;
        readonly string _tag;
        readonly StringBuilder _partial = new();

        public TeeWriter(TextWriter inner, string tag) => (_inner, _tag) = (inner, tag);

        public override Encoding Encoding => _inner.Encoding;

        public override void Write(char value)
        {
            try { _inner.Write(value); } catch { /* the console may be gone at exit */ }
            Record(value.ToString());
        }

        public override void Write(string? value)
        {
            if (value == null)
                return;
            try { _inner.Write(value); } catch { }
            Record(value);
        }

        public override void WriteLine(string? value)
        {
            try { _inner.WriteLine(value); } catch { }
            Record((value ?? "") + "\n");
        }

        public override void WriteLine()
        {
            try { _inner.WriteLine(); } catch { }
            Record("\n");
        }

        public override void Flush()
        {
            try { _inner.Flush(); } catch { }
        }

        void Record(string text)
        {
            List<string>? done = null;
            lock (_partial)
            {
                foreach (char c in text)
                {
                    if (c == '\n')
                    {
                        (done ??= new()).Add(_partial.ToString().TrimEnd('\r'));
                        _partial.Clear();
                    }
                    else
                        _partial.Append(c);
                }
            }
            if (done != null)
                foreach (var line in done)
                    Append($"[{_tag}] {line}");
        }
    }
}
