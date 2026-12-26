using System;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Pulsar4X.Tests;

[TestFixture]
public class MemoryBookTests
{
    static readonly DateTime Start = new(2100, 1, 1);

    [Test]
    public void Strength_HalvesEveryHalfLife()
    {
        var book = new MemoryBook();
        book.Remember(MemoryKind.Unreachable, Start, 12, 7);

        Assert.That(book.Strength(MemoryKind.Unreachable, Start, 7), Is.EqualTo(0.7).Within(1e-6));
        Assert.That(book.Strength(MemoryKind.Unreachable, Start.AddDays(30), 7), Is.EqualTo(0.35).Within(1e-6));
        Assert.That(book.Strength(MemoryKind.Unreachable, Start.AddDays(60), 7), Is.EqualTo(0.175).Within(1e-6));
        Assert.That(book.Strength(MemoryKind.Unreachable, Start, 8), Is.Zero, "another subject is not touched");
    }

    [Test]
    public void Repeats_NeverPassOne()
    {
        var book = new MemoryBook();
        for (int i = 0; i < 50; i++)
            book.Remember(MemoryKind.Failed, Start, 12, 7);

        Assert.That(book.Entries.Count, Is.EqualTo(1));
        Assert.That(book.Entries[0].Times, Is.EqualTo(50));
        Assert.That(book.Entries[0].Strength, Is.LessThanOrEqualTo(1f).And.GreaterThan(0.99f));
    }

    [Test]
    public void FirstUnreachable_BlocksForAboutFifteenDays_RepeatsForAboutTwentyThree()
    {
        var book = new MemoryBook();
        var at = Start;
        var entry = book.Remember(MemoryKind.Unreachable, at, 12, 7);
        Assert.That((MemoryBook.BlocksUntil(entry) - at).TotalDays, Is.EqualTo(14.6).Within(0.1));

        for (int i = 0; i < 10; i++)
        {
            at = MemoryBook.BlocksUntil(entry);
            Assert.That(MemoryBook.StrengthOf(entry, at), Is.EqualTo(MemoryBook.BlockStrength).Within(1e-3));
            entry = book.Remember(MemoryKind.Unreachable, at, 12, 7);
        }
        Assert.That((MemoryBook.BlocksUntil(entry) - at).TotalDays, Is.EqualTo(23).Within(0.1));
    }

    [Test]
    public void Prune_DropsFadedThenWeakestThenOldestThenLowestKey()
    {
        var book = new MemoryBook();
        book.Remember(MemoryKind.Failed, Start, 3, 1);
        var later = Start.AddDays(40); // eight half-lives of Failed
        book.Remember(MemoryKind.Unreachable, later, 3, 2);
        Assert.That(book.Entries.Select(e => e.SubjectId), Is.EqualTo(new[] { 2 }), "a faded entry goes on the next write");

        book.Remember(MemoryKind.GoodRoute, later, 3, 3);
        book.Remember(MemoryKind.Unreachable, later, 3, 5);
        book.Remember(MemoryKind.Unreachable, later, 3, 4);
        Assert.That(book.Entries.Select(e => e.SubjectId), Is.EqualTo(new[] { 2, 5, 4 }), "the weakest goes over the cap");

        book.Remember(MemoryKind.Unreachable, later, 3, 9);
        Assert.That(book.Entries.Select(e => e.SubjectId), Is.EqualTo(new[] { 5, 4, 9 }), "equal strength and age: the lowest key goes");
    }

    [Test]
    public void Forget_MatchesTheWholeKey()
    {
        var book = new MemoryBook();
        book.Remember(MemoryKind.RouteClosed, Start, 12, 1, 2, "iron");
        book.Remember(MemoryKind.RouteClosed, Start, 12, 1, 2, "steel");
        book.Forget(MemoryKind.RouteClosed, 1, 2, "iron");
        Assert.That(book.Entries.Single().Text, Is.EqualTo("steel"));
        book.ForgetAll(MemoryKind.RouteClosed);
        Assert.That(book.Entries, Is.Empty);
    }

    [Test]
    public void EmptyBook_StaysNull_AndDefaultsAreNotWritten()
    {
        var goals = new GoalsDB();
        Assert.That(goals.Memory, Is.Null);
        Assert.That(JsonConvert.SerializeObject(goals), Does.Not.Contain("Memory"));
        Assert.That(((GoalsDB)goals.Clone()).Memory, Is.Null);

        goals.Remember(MemoryKind.Failed, Start, 7);
        string entry = JsonConvert.SerializeObject(goals.Memory!.Entries[0]);
        Assert.That(entry, Does.Not.Contain("OtherId").And.Not.Contain("Text"));
        TestContext.WriteLine($"{entry.Length} bytes: {entry}");
        Assert.That(entry.Length, Is.LessThan(200));

        var back = JsonConvert.DeserializeObject<MemoryEntry>(entry)!;
        Assert.That(back.OtherId, Is.EqualTo(-1));
        Assert.That(back.Text, Is.EqualTo(""));
    }

    [Test]
    public void Clone_CopiesTheGivenGoalAndTheBook()
    {
        var goal = new Goal(GoalType.MoveTo);
        var goals = new GoalsDB { ActiveGoal = goal, GivenGoal = goal };
        goals.Remember(MemoryKind.GoodRoute, Start, 1, 2, "iron");

        var copy = (GoalsDB)goals.Clone();
        Assert.That(copy.GivenGoal, Is.SameAs(goal));
        copy.Memory!.ForgetAll(MemoryKind.GoodRoute);
        Assert.That(goals.Memory!.Entries.Count, Is.EqualTo(1), "the clone has its own book");
    }
}
