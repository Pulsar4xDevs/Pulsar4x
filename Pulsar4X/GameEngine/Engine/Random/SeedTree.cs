using System;
using System.Text;

namespace Pulsar4X.Engine;

/// <summary>
/// Keyed seed derivation. Every seed in a game hangs off the game seed: the game's root, then one node per star system,
/// then sub-streams under a system. A child is a pure function of its parent, a domain name and a stable key (a system
/// seed, a blueprint id, an entity id, a date), never of "the next roll", so the same tree comes out whatever order
/// the children are made in. See docs/design/determinism.md.
/// </summary>
public static class SeedTree
{
    /// <summary>The SplitMix64 finaliser: a bijection on 64 bits with full avalanche.</summary>
    public static ulong Mix(ulong z)
    {
        unchecked
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>The root of a game's seed tree, from the 32-bit game seed the player sees.</summary>
    public static ulong Root(int masterSeed) => Mix(unchecked((ulong)(uint)masterSeed) ^ 0x50554C5341523458UL); // "PULSAR4X"

    /// <summary>The child of <paramref name="parent"/> named <paramref name="domain"/> with key <paramref name="key"/>.</summary>
    public static ulong Derive(ulong parent, string domain, long key) => Derive(parent, Hash(domain), key);

    /// <summary><see cref="Derive(ulong,string,long)"/> with the domain already hashed by <see cref="Hash"/>, for hot loops
    /// that derive many keys under one domain. Gives exactly the same value as the string form.</summary>
    public static ulong Derive(ulong parent, ulong domainHash, long key)
    {
        unchecked
        {
            ulong d = Mix(domainHash ^ Mix((ulong)key));
            return Mix(parent ^ d);
        }
    }

    /// <summary><see cref="Derive(ulong,string,long)"/> with a string key (a blueprint id, a name).</summary>
    public static ulong Derive(ulong parent, string domain, string key) => Derive(parent, domain, unchecked((long)Hash(key)));

    /// <summary>A 32-bit seed for code that still takes an int (a system's generation seed, a portrait seed).</summary>
    public static int ToInt(ulong seed) => unchecked((int)(seed ^ (seed >> 32)));

    /// <summary>FNV-1a over the UTF-8 bytes, then mixed. The same in every process, unlike string.GetHashCode.</summary>
    public static ulong Hash(string text)
    {
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(text ?? ""))
                hash = (hash ^ b) * 1099511628211UL;
            return Mix(hash);
        }
    }
}
