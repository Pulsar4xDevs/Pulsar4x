using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Client;

/// <summary>How a vessel and a hovercraft look in their paint: a hull with a pointed bow over the blocks that are shot at, and windows, mast, rails and the like on the deck.</summary>
public sealed partial class GroundDesignViewer
{
    /// <summary>The paint of vessels and hovercraft: a blue-grey.</summary>
    static readonly Vector3 _navalColour = new(0.47f, 0.54f, 0.60f);

    static bool IsNaval(GroundDesignPreview shown) => shown.Blocks.Count > 0 && GroundFloating.HasDeck(shown.Parts.Values.ToList());

    /// <summary>Blocks of a vessel that its hull is drawn over.</summary>
    static bool IsUnderTheHull(string block) => block == "hull" || block.StartsWith("bow ");

    static GroundModel3D HullFigure(GroundDesignPreview shown)
    {
        var hull = shown.Blocks[0];
        float belly = F(hull.Levels[0].ZM), deck = F(hull.Levels[^1].ZM), half = F(hull.Levels.Max(l => l.HalfWidthM)), rear = F(hull.Levels.Min(l => l.RearM)), front = F(hull.Levels.Max(l => l.FrontM));
        float bow = F(shown.Blocks.Where(b => b.Name.StartsWith("bow ")).Max(b => b.Levels.Max(l => l.FrontM))), keel = belly - F(GroundFloating.KeelM(2 * half)), water = keel + F(shown.DraftM);
        return GroundModel3D.Exterior().VesselHull(rear - 0.03f, front - 0.2f * (bow - front), bow + 0.55f * (bow - front), F(hull.CentreYM), half, keel, belly, deck, Math.Clamp(water, belly + 0.1f, deck - 0.25f));
    }

    /// <summary>Windows round the deckhouse and the mast on it, rails, and what lies about on the deck.</summary>
    static void OnTheDeck(GroundModel3D on, GroundDesignPreview shown, Func<Vector3, Vector3, bool> clear)
    {
        var hull = shown.Blocks[0];
        bool boat = GroundFloating.IsBoat(shown.Parts.Values);
        float y = F(hull.CentreYM), deck = F(hull.Levels[^1].ZM), half = F(hull.Levels[^1].HalfWidthM), rear = F(hull.Levels[^1].RearM), front = F(hull.Levels[^1].FrontM);
        var house = shown.Blocks.FirstOrDefault(b => b.Name == "deckhouse");
        // Without a deckhouse the crew are in the turret, and the mast is behind that.
        var under = house ?? shown.Blocks.FirstOrDefault(b => b.Name == "turret");
        if (house != null)
            Bridge(on, house);
        if (under != null)
        {
            var roof = under.Levels[^1];
            float wide = F(roof.HalfWidthM);
            float x = F(roof.RearM) + 0.12f, z = F(roof.ZM);
            if (house == null || !clear(new(x - 0.1f, y - 0.1f, z), new(x + 0.1f, y + 0.1f, z + 1)))
                (x, z) = (F(under.Levels[0].RearM) - 0.2f, deck);
            if (x > rear)
                on.Mast(new(x, F(under.CentreYM), z), z > deck ? boat ? 1.35f : 0.9f : 2, Math.Clamp(1.3f * wide, 0.7f, 1.8f));
        }
        // Over a vehicle deck the cover of its hold, where nothing stands on that.
        foreach (var (_, at, size) in Modules(shown, p => p.DeckKg > 0))
        {
            Vector3 low = new(at.X - 0.46f * size.X, at.Y - 0.42f * size.Y, deck), high = new(at.X + 0.46f * size.X, at.Y + 0.42f * size.Y, deck + 0.14f);
            if (clear(low, high))
                on.HoldCover(low, high);
        }
        if (!boat)
        {
            foreach (int side in new[] { -1, 1 })
                on.Headlight(new(front, y + side * 0.7f * half, deck - 0.14f), 0.08f);
            return;
        }
        foreach (int side in new[] { -1, 1 })
        {
            on.Rail(new(rear + 0.05f, y + side * 1.05f * half, deck + 0.05f), new(front - 0.1f * (front - rear), y + side * 1.05f * half, deck + 0.05f));
            on.Bollard(new(rear + 0.25f, y + side * 0.86f * half, deck)).Bollard(new(front + 0.25f * half, y + side * 0.62f * half, deck));
        }
        on.Rail(new(rear + 0.05f, y - 1.05f * half, deck + 0.05f), new(rear + 0.05f, y + 1.05f * half, deck + 0.05f));
        // A hatch on the foredeck.
        on.Hatch(new(front + 0.45f * half, y, deck), Vector3.UnitZ, Vector3.UnitX, 0.2f, false);
    }

    /// <summary>Tinted windows all round the upper part of a deckhouse, under a roof that stands out a little.</summary>
    static void Bridge(GroundModel3D on, GroundBlockBlueprint house)
    {
        var (foot, top) = (house.Levels[0], house.Levels[^1]);
        float high = F(top.ZM - foot.ZM), y = F(house.CentreYM);
        // The panes are as high as the house allows, up to half a metre.
        float to = 1 - 0.12f / high, from = MathF.Max(0.15f, to - 0.5f / high);
        if (high < 0.35f)
            return;
        float Between(double a, double b, float t) => F(a + t * (b - a));
        Vector3 At(float up, float along, float across) => new(Between(Between(foot.RearM, top.RearM, up), Between(foot.FrontM, top.FrontM, up), along), y + across * Between(foot.HalfWidthM, top.HalfWidthM, up), Between(foot.ZM, top.ZM, up));
        Vector3 ahead = Vector3.Normalize(new Vector3(high, 0, F(foot.FrontM - top.FrontM)));
        float wide = 2 * F(top.HalfWidthM), long_ = F(top.FrontM - top.RearM);
        void Row(int panes, Func<float, float, Vector3> place, Vector3 out_)
        {
            for (int i = 0; i < panes; i++)
            {
                float a = (i + 0.07f) / panes, b = (i + 0.93f) / panes;
                on.Panel(new[] { place(from, a), place(from, b), place(to, b), place(to, a) }, out_, GroundPaint.Glass);
            }
        }
        Row(Math.Clamp((int)MathF.Round(wide / 0.5f), 2, 5), (up, t) => At(up, 1, 0.94f * (2 * t - 1)), ahead);
        foreach (int left in new[] { -1, 1 })
            Row(Math.Clamp((int)MathF.Round(0.75f * long_ / 0.55f), 1, 4), (up, t) => At(up, 0.96f - 0.75f * t, left), Vector3.Normalize(new Vector3(0, left * high, F(foot.HalfWidthM - top.HalfWidthM))));
        // The eaves: a frame round the edge of the roof, so that what looks out of it is not covered.
        float z = F(top.ZM), rear = F(top.RearM), front = F(top.FrontM), half = F(top.HalfWidthM);
        on.Eaves(new(rear - 0.05f, y - half - 0.07f, z - 0.03f), new(front + 0.14f, y + half + 0.07f, z + 0.035f));
    }
}
