using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// How a hull section's contents are stowed: in decks across its round hold, crew fore and tanks aft. A big part has a deck to itself and is
/// built to the shape of the hull, as a rocket's tank is; small ones share a square deck. A part keeps its volume, whatever shape it is given.
/// <para>What a part takes of the hold does not depend on what else is in it, so the decks always go in when the sum of them does.</para>
/// </summary>
public static class HullInterior
{
    /// <summary>A part that would fill this share of the hold's width in length or more has a deck to itself.</summary>
    const double OwnDeck = 0.25;

    /// <summary>A shared deck is at most this share of the hold's width long.</summary>
    const double SharedDeck = 0.6;

    /// <summary>A stowed part: where it stands in the section's own frame, and the size it is built to.</summary>
    public readonly record struct Berth(HullPose Pose, HullFit Fit);

    sealed record Deck(List<(int Id, Vec3d Size, double Rank)> Parts, bool Shared, double NeedM, double WantM)
    {
        public double Rank => Parts.Max(p => p.Rank);
    }

    /// <summary>The length of the section's hold a part takes, metres, and whether it has a deck to itself.</summary>
    static (double LengthM, bool Own) Take(double holdWidth, Vec3d size, bool round)
    {
        double box = size.X * size.Y * size.Z, own = (round ? Math.PI / 4 : 1) * box / (Math.PI / 4 * holdWidth * holdWidth);
        return own >= OwnDeck * holdWidth ? (own, true) : (box / (holdWidth * holdWidth / 2), false);
    }

    /// <summary>The share of the section's room a part takes.</summary>
    public static double ShareOf(SectionShape section, ComponentDesign design, ModDataStore? data)
        => section.Hold is var hold ? Take(hold.DiameterM, HullParts.SizeOf(design, data), HullParts.IsRound(design, data)).LengthM / (hold.ForeX - hold.AftX) : 0;

    /// <summary>
    /// Stows <paramref name="parts"/> in the section. <c>Used</c> is the share of its room they take; over 1 it is overfull, and they are
    /// squeezed in for show.
    /// </summary>
    public static (Dictionary<int, Berth> Berths, double Used) Stow(SectionShape section, IEnumerable<(int Id, ComponentDesign Design)> parts, ModDataStore? data)
    {
        var (aftX, foreX, width) = section.Hold;
        double hold = foreX - aftX, square = width / Math.Sqrt(2);
        var berths = new Dictionary<int, Berth>();
        var decks = new List<Deck>();
        var small = new List<(int Id, Vec3d Size, double Rank)>();
        foreach (var (id, design) in parts)
        {
            var size = HullParts.SizeOf(design, data);
            var (length, own) = Take(width, size, HullParts.IsRound(design, data));
            if (own)
                decks.Add(new Deck(new() { (id, size, RankOf(design)) }, false, length, length));
            else
                small.Add((id, size, RankOf(design)));
        }
        static double Box(Vec3d s) => s.X * s.Y * s.Z;
        var shared = new List<(int Id, Vec3d Size, double Rank)>();
        void Close()
        {
            if (shared.Count == 0)
                return;
            double need = shared.Sum(p => Box(p.Size)) / (square * square);
            // High enough to stand its parts up, when there is room.
            decks.Add(new Deck(shared, true, need, Math.Max(need, Math.Min(SharedDeck * width, shared.Max(p => Math.Min(p.Size.X, Math.Min(p.Size.Y, p.Size.Z)))))));
            shared = new();
        }
        foreach (var part in small.OrderByDescending(p => p.Rank).ThenByDescending(p => Box(p.Size)).ThenBy(p => p.Id))
        {
            if (shared.Count > 0 && shared.Append(part).Sum(p => Box(p.Size)) > SharedDeck * width * square * square)
                Close();
            shared.Add(part);
        }
        Close();

        double needed = decks.Sum(d => d.NeedM), wanted = decks.Sum(d => d.WantM - d.NeedM), used = needed / hold;
        double squeeze = used > 1 ? 1 / used : 1, extra = wanted > 0 ? Math.Clamp((hold - needed) / wanted, 0, 1) : 0;
        double gap = Math.Max(0, hold - needed * squeeze - wanted * extra) / (decks.Count + 1), x = foreX;
        foreach (var deck in decks.OrderByDescending(d => d.Rank).ThenBy(d => d.Parts[0].Id))
        {
            double length = deck.NeedM * squeeze + (deck.WantM - deck.NeedM) * extra;
            x -= gap + length;
            var middle = new Vec3d(x + length / 2, 0, 0);
            if (deck.Shared)
                Divide(deck.Parts, middle, new Vec3d(length, square, square), berths);
            else
                berths[deck.Parts[0].Id] = new Berth(HullPose.Identity with { Position = middle }, new HullFit(length, width, width, Round: true));
        }
        // A bend's hold lies across its curve.
        if (section.IsBent)
            foreach (var (id, berth) in berths.ToList())
                berths[id] = berth with { Pose = section.HoldPose.Then(berth.Pose) };
        return (berths, used);
    }

    /// <summary>Crew fore, tanks aft, by the engines.</summary>
    internal static double RankOf(ComponentDesign design) => ShipDesignLayout.CategoryOf(design) switch
    {
        CoreCategory.Bridge => 5,
        CoreCategory.Crew => 4,
        CoreCategory.Cargo => 2,
        CoreCategory.Reactor => 1,
        CoreCategory.Engines => 0.5,
        CoreCategory.Fuel => 0,
        _ => 3,
    };

    /// <summary>Shares a box out between parts by their volume, halving it across its longest side until each has a box of its own.</summary>
    static void Divide(IReadOnlyList<(int Id, Vec3d Size, double Rank)> parts, Vec3d middle, Vec3d box, Dictionary<int, Berth> berths)
    {
        if (parts.Count == 1)
        {
            berths[parts[0].Id] = Put(parts[0].Size, middle, box);
            return;
        }
        double total = parts.Sum(p => p.Size.X * p.Size.Y * p.Size.Z), sum = 0;
        int cut = 1;
        double best = double.MaxValue, share = 0.5;
        for (int i = 1; i < parts.Count; i++)
        {
            var s = parts[i - 1].Size;
            sum += s.X * s.Y * s.Z;
            if (Math.Abs(sum / total - 0.5) < best)
                (best, cut, share) = (Math.Abs(sum / total - 0.5), i, sum / total);
        }
        var axis = box.X >= box.Y && box.X >= box.Z ? Vec3d.Fore : box.Y >= box.Z ? new Vec3d(0, 1, 0) : new Vec3d(0, 0, 1);
        double length = box.Dot(axis);
        Vec3d Part(double part) => box - axis * (length * (1 - part));
        Divide(parts.Take(cut).ToList(), middle + axis * (length * (1 - share) / 2), Part(share), berths);
        Divide(parts.Skip(cut).ToList(), middle - axis * (length * share / 2), Part(1 - share), berths);
    }

    /// <summary>A part in a box of its own: at its own size, turned as it fits best, or the least change of shape that makes it fit.</summary>
    static Berth Put(Vec3d size, Vec3d middle, Vec3d box)
    {
        Vec3d x = Vec3d.Fore, y = new(0, 1, 0), z = new(0, 0, 1);
        Berth? best = null;
        double least = double.MaxValue;
        foreach (var (fore, port, up) in new[] { (x, y, z), (y, x, z), (x, z, y), (y, z, x), (z, y, x), (z, x, y) })
        {
            // The room for its own length, width and height, turned so.
            var room = new[] { box.Dot(fore), box.Dot(port), box.Dot(up) };
            var own = new[] { size.X, size.Y, size.Z };
            var to = (double[])own.Clone();
            for (int pass = 0; pass < 3; pass++)
            {
                double lost = 1;
                for (int i = 0; i < 3; i++)
                    if (to[i] > room[i])
                    {
                        lost *= to[i] / room[i];
                        to[i] = room[i];
                    }
                var free = Enumerable.Range(0, 3).Where(i => to[i] < room[i] - 1e-9).ToList();
                if (lost <= 1 + 1e-12 || free.Count == 0)
                    break;
                foreach (int i in free)
                    to[i] *= Math.Pow(lost, 1.0 / free.Count);
            }
            for (int i = 0; i < 3; i++)
                to[i] = Math.Min(to[i], room[i]);
            double change = Enumerable.Range(0, 3).Sum(i => Math.Abs(Math.Log(to[i] / own[i])));
            if (change >= least - 1e-9)
                continue;
            least = change;
            best = new Berth(new HullPose(middle, fore, up), new HullFit(to[0], to[1], to[2]));
        }
        return best!.Value;
    }
}
