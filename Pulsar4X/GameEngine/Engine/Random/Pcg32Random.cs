using System;

namespace Pulsar4X.Engine;

/// <summary>
/// PCG32 (XSH-RR, 64-bit state) behind the <see cref="Random"/> API, so code that takes a Random keeps working. Its whole
/// state is two numbers (<see cref="State"/> and <see cref="Increment"/>) which the save stores, so a loaded game goes on
/// with exactly the rolls the unsaved game would have made. The sequence is fixed by this file, not by the runtime.
/// Every public draw is overridden; the base class's own generator is never used.
/// </summary>
public sealed class Pcg32Random : Random
{
    const ulong Multiplier = 6364136223846793005UL;

    /// <summary>The 64-bit LCG state.</summary>
    public ulong State { get; private set; }

    /// <summary>The stream selector (always odd).</summary>
    public ulong Increment { get; private set; }

    /// <summary>A generator seeded from a seed-tree node. The stream is chosen from the same seed.</summary>
    public Pcg32Random(ulong seed) : base(0)
    {
        Increment = (SeedTree.Mix(seed ^ 0xDA3E39CB94B95BDBUL) << 1) | 1UL;
        State = 0;
        NextUInt();
        State = unchecked(State + seed);
        NextUInt();
    }

    Pcg32Random(ulong state, ulong increment, bool _) : base(0)
    {
        State = state;
        Increment = increment | 1UL;
    }

    /// <summary>Rebuilds a generator from a saved <see cref="State"/> and <see cref="Increment"/>.</summary>
    public static Pcg32Random FromState(ulong state, ulong increment) => new(state, increment, true);

    public uint NextUInt()
    {
        unchecked
        {
            ulong old = State;
            State = old * Multiplier + Increment;
            uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
            int rot = (int)(old >> 59);
            return (xorShifted >> rot) | (xorShifted << ((-rot) & 31));
        }
    }

    public ulong NextULong() => ((ulong)NextUInt() << 32) | NextUInt();

    /// <summary>Uniform in [0, bound) without modulo bias.</summary>
    uint Bounded(uint bound)
    {
        if (bound <= 1)
            return 0;
        uint threshold = unchecked((uint)-bound) % bound;
        while (true)
        {
            uint r = NextUInt();
            if (r >= threshold)
                return r % bound;
        }
    }

    ulong Bounded(ulong bound)
    {
        if (bound <= 1)
            return 0;
        if (bound <= uint.MaxValue)
            return Bounded((uint)bound);
        ulong threshold = unchecked(0UL - bound) % bound;
        while (true)
        {
            ulong r = NextULong();
            if (r >= threshold)
                return r % bound;
        }
    }

    public override int Next()
    {
        while (true)
        {
            int r = (int)(NextUInt() >> 1);
            if (r != int.MaxValue)
                return r;
        }
    }

    public override int Next(int maxValue)
    {
        if (maxValue < 0)
            throw new ArgumentOutOfRangeException(nameof(maxValue));
        return (int)Bounded((uint)maxValue);
    }

    public override int Next(int minValue, int maxValue)
    {
        if (minValue > maxValue)
            throw new ArgumentOutOfRangeException(nameof(minValue));
        ulong range = (ulong)((long)maxValue - minValue);
        return (int)(minValue + (long)Bounded(range));
    }

    public override long NextInt64()
    {
        while (true)
        {
            long r = (long)(NextULong() >> 1);
            if (r != long.MaxValue)
                return r;
        }
    }

    public override long NextInt64(long maxValue)
    {
        if (maxValue < 0)
            throw new ArgumentOutOfRangeException(nameof(maxValue));
        return (long)Bounded((ulong)maxValue);
    }

    public override long NextInt64(long minValue, long maxValue)
    {
        if (minValue > maxValue)
            throw new ArgumentOutOfRangeException(nameof(minValue));
        ulong range = unchecked((ulong)(maxValue - minValue));
        return unchecked(minValue + (long)Bounded(range));
    }

    /// <summary>Uniform in [0, 1) with 53 random bits.</summary>
    public override double NextDouble() => (NextULong() >> 11) * (1.0 / (1UL << 53));

    public override float NextSingle() => (NextUInt() >> 8) * (1.0f / (1 << 24));

    protected override double Sample() => NextDouble();

    public override void NextBytes(byte[] buffer) => NextBytes(buffer.AsSpan());

    public override void NextBytes(Span<byte> buffer)
    {
        int i = 0;
        while (i < buffer.Length)
        {
            uint r = NextUInt();
            for (int b = 0; b < 4 && i < buffer.Length; b++, i++)
                buffer[i] = (byte)(r >> (8 * b));
        }
    }
}
