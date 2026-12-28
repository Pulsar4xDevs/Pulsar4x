using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The pages the good inspector has been on, like a browser's: Back, Forward, and a new page drops what was forward.</summary>
public sealed class GoodHistory
{
    readonly List<string> _ids = new();
    int _at = -1;

    public string? Current => _at >= 0 ? _ids[_at] : null;
    public bool CanBack => _at > 0;
    public bool CanForward => _at < _ids.Count - 1;

    /// <summary>Goes to a good's page. The page already shown is not added twice.</summary>
    public void Go(string goodId)
    {
        if (goodId == Current)
            return;
        _at++;
        _ids.RemoveRange(_at, _ids.Count - _at);
        _ids.Add(goodId);
    }

    public void Back()
    {
        if (CanBack)
            _at--;
    }

    public void Forward()
    {
        if (CanForward)
            _at++;
    }
}

/// <summary>What the good inspector shows of a page, without the drawing.</summary>
public static class GoodInspectorUi
{
    /// <summary>
    /// The sources to list. Locked ones are hidden until asked for, except on the page of a good that is locked itself, which
    /// would have nothing to say without them.
    /// </summary>
    public static List<GoodSourceView> Sources(GoodInfoView page, bool showLocked)
        => page.Sources.Where(s => !s.Locked || showLocked || page.Locked).ToList();

    public static List<GoodUseView> Uses(GoodInfoView page, bool showLocked)
        => page.UsedIn.Where(u => !u.Locked || showLocked).ToList();

    /// <summary>How many sources and uses <see cref="Sources"/> and <see cref="Uses"/> leave out.</summary>
    public static int Hidden(GoodInfoView page, bool showLocked)
        => page.Sources.Count - Sources(page, showLocked).Count + page.UsedIn.Count - Uses(page, showLocked).Count;

    /// <summary>"needs Composite Materials", or "locked" when no tech opens it.</summary>
    public static string Needs(string unlockedBy) => unlockedBy.Length > 0 ? "needs " + unlockedBy : "locked";

    /// <summary>The line under a source's name: its rate at the place, else where it is done.</summary>
    public static string Summary(GoodSourceView source)
    {
        if (source.Locked)
            return Needs(source.UnlockedBy);
        if (!source.RunsHere)
            return source.Where.Length > 0 ? source.Where : source.Facilities;
        if (source.PerDay <= 0)
            return source.LineId.Length > 0 ? "On " + source.Where : source.Where;
        return $"{Rate(source.PerDay)} a day" + (source.LineId.Length > 0 ? " on " + source.Where : " here");
    }

    static string Rate(double perDay) => perDay >= 10 ? Math.Round(perDay).ToString("N0") : perDay.ToString("0.##");
}
