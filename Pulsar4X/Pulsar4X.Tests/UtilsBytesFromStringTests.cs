using System.Linq;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>ImGui name-buffer encoding in <see cref="Utils.BytesFromString"/>. No ImGui and no game.</summary>
[TestFixture]
public class UtilsBytesFromStringTests
{
    static void AssertBuffer(byte[] buffer, int size, string expected)
    {
        Assert.That(buffer, Has.Length.EqualTo(size));
        Assert.That(buffer[size - 1], Is.EqualTo((byte)0), "the last byte is always a trailing NUL");
        Assert.That(buffer.Count(b => b == 0), Is.GreaterThanOrEqualTo(1));
        Assert.That(Utils.StringFromBytes(buffer), Is.EqualTo(expected));
        // The payload before the first NUL must be valid UTF-8 with no trailing partial character.
        int n = System.Array.IndexOf(buffer, (byte)0);
        Assert.That(Encoding.UTF8.GetString(buffer, 0, n), Is.EqualTo(expected));
    }

    [Test]
    public void AsciiUnderTheLimit_IsCopiedInFullWithATrailingNul()
    {
        var buffer = Utils.BytesFromString("hello", 16);
        AssertBuffer(buffer, 16, "hello");
        Assert.That(buffer.Take(6), Is.EqualTo(new byte[] { (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o', 0 }));
    }

    [Test]
    public void AsciiOverTheLimit_IsTruncatedToSizeMinusOne()
    {
        var buffer = Utils.BytesFromString(new string('a', 20), 8);
        AssertBuffer(buffer, 8, new string('a', 7));
    }

    [Test]
    public void CjkCrossingTheBoundary_DropsTheSplitCharacter()
    {
        // "中" is E4 B8 AD (3 bytes). size 5 leaves 4 payload bytes, which would split it.
        var buffer = Utils.BytesFromString("abc中", 5);
        AssertBuffer(buffer, 5, "abc");
    }

    [Test]
    public void EmojiCrossingTheBoundary_DropsTheSplitCharacter()
    {
        // "😀" is F0 9F 98 80 (4 bytes). "a😀" is 5 bytes; size 5 leaves 4, which would split the emoji.
        var buffer = Utils.BytesFromString("a😀", 5);
        AssertBuffer(buffer, 5, "a");
    }

    [Test]
    public void ExactFit_KeepsTheWholeStringAndATrailingNul()
    {
        AssertBuffer(Utils.BytesFromString("abcd", 5), 5, "abcd");
        AssertBuffer(Utils.BytesFromString("中", 4), 4, "中");
        AssertBuffer(Utils.BytesFromString("😀", 5), 5, "😀");
    }
}
