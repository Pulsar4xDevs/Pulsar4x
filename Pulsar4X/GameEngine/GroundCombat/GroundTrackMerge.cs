using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// For saves and faction profiles from when heavy and light tracks were two parts. Now there is one, which was the heavy one and keeps its id, and a light track is that one set narrower,
/// on smaller wheels and lighter built. What has no light tracks is left alone, so it can be done any number of times.
/// </summary>
internal static class GroundTrackMerge
{
    const string Tracks = "tank-track", Light = "light-track";

    /// <summary>Both are there and are set alike, by the game data that there are now.</summary>
    static bool Knows(ModDataStore data) => data.GroundComponents.TryGetValue(Light, out var light) && data.GroundComponents.TryGetValue(Tracks, out var tracks)
        && GroundFittings.TemplateOf(tracks, data) is { } template && template == GroundFittings.TemplateOf(light, data) && template.Properties.Any(p => p.Id == "BuildPercent");

    /// <summary>The settings with which a track is as wide, as high and as heavy as a light one with the settings that it has, on as many road wheels of the same size. It can be a little longer.</summary>
    static Dictionary<string, double> AsTracks(IReadOnlyDictionary<string, double>? values, ModDataStore data)
    {
        GroundComponentBlueprint With(string id, IReadOnlyDictionary<string, double> set) => new GroundDesignBlueprint { Components = { id }, Fittings = new() { [id] = new(set) } }.GearIn(data).First();
        var light = data.GroundComponents[Light];
        var template = GroundFittings.TemplateOf(light, data)!;
        var was = With(Light, values ?? new Dictionary<string, double>());
        var set = template.Properties.ToDictionary(p => p.Id, p => GroundFittings.ValueOf(light, p, values));
        foreach (string id in new[] { "WheelPercent", "WidthPercent", "LengthPercent", "HeightPercent", "BuildPercent" })
            set[id] = 100;
        // Each of them in proportion, and the later ones with the earlier ones as they are by then.
        void Match(string id, Func<GroundComponentBlueprint, double> figure)
        {
            var property = template.Properties.Single(p => p.Id == id);
            set[id] = Math.Clamp(Math.Round(100 * figure(was) / figure(With(Tracks, set)), 1), property.Min, property.Max);
        }
        Match("WheelPercent", t => t.WheelM);
        Match("WidthPercent", t => t.SizeM[1]);
        Match("LengthPercent", t => t.SizeM[0]);
        Match("HeightPercent", t => t.SizeM[2]);
        Match("BuildPercent", t => t.MassKg);
        return set;
    }

    /// <summary>A design's components, what is set on them and the places that its player gave them, with its light tracks as sets after those that were heavy. The same when it has none, or more in all than one part can be.</summary>
    internal static (List<string> Components, Dictionary<string, Dictionary<string, double>> Fittings, GroundCustomHullSpec? Hull) Merged(List<string> components, Dictionary<string, Dictionary<string, double>> fittings, GroundCustomHullSpec? hull, ModDataStore data)
    {
        int light = components.Count(c => c == Light), heavy = components.Count(c => c == Tracks);
        if (light == 0 || !Knows(data))
            return (components, fittings, hull);
        var template = GroundFittings.TemplateOf(data.GroundComponents[Tracks], data)!;
        if (light + heavy > template.Pair?.Most)
            return (components, fittings, hull);

        var sets = GroundFittings.ValuesOfEach(template, fittings.GetValueOrDefault(Light), light).Select(v => AsTracks(v, data)).ToList();
        // What is set for all of them stays that of the heavy ones, when there are any.
        var all = new Dictionary<string, double>(heavy > 0 ? fittings.GetValueOrDefault(Tracks) ?? new() : sets[0]);
        for (int i = 0; i < light; i++)
            foreach (var (id, value) in sets[i])
                all[GroundDesignSpec.OwnKey(id, heavy + i + 1)] = value;
        var merged = components.Select(c => c == Light ? Tracks : c).ToList();
        var set = fittings.Where(f => f.Key != Light).ToDictionary(f => f.Key, f => f.Value);
        set[Tracks] = all;
        return (merged, GroundFittings.Within(set.ToDictionary(f => f.Key, f => (IReadOnlyDictionary<string, double>)f.Value), merged, data),
            hull == null ? null : hull with { Places = hull.Places.Select(p => p.Component == Light ? p with { Component = Tracks, Number = p.Number + 2 * heavy } : p).ToList() });
    }

    /// <summary>
    /// Converts the designs of a save, and its heavy tracks get the name that they have now and wait for no tech as a whole. A design from before parts were adjusted
    /// (<see cref="GroundDesignBlueprint.Fittings"/> null) keeps the light track: it has places for just the parts that it has.
    /// </summary>
    /// <param name="current">What its mods have now.</param>
    internal static void AfterLoad(ModDataStore data, ModLoader.UnlockableData current)
    {
        // Tracks could be set for their return rollers and the end of their sprocket once.
        foreach (string id in new[] { Tracks, Light })
            if (data.GroundComponents.TryGetValue(id, out var part) && GroundFittings.TemplateOf(part, data) is { } template)
                foreach (var set in data.GroundDesigns.Values.Select(d => d.Fittings?.GetValueOrDefault(id)).OfType<Dictionary<string, double>>())
                    foreach (string gone in set.Keys.Where(k => template.Properties.All(p => p.Id != k.Split('.')[0])).ToList())
                        set.Remove(gone);
        if (!Knows(data))
            return;
        if (current.GroundComponents.TryGetValue(Tracks, out var now))
            (data.GroundComponents[Tracks].Name, data.GroundComponents[Tracks].NeedsTech) = (now.Name, now.NeedsTech);
        foreach (var design in data.GroundDesigns.Values.Where(d => d.Fittings != null && d.Components.Contains(Light)).ToList())
        {
            bool fit = GroundDesigner.Problem(design, 1, data) == null;
            var (components, fittings, _) = Merged(design.Components, design.Fittings!, null, data);
            if (components.Contains(Light))
                continue;
            if (design.CustomHull is { } hull)
                (hull.Spec, hull.Asked) = (Merged(design.Components, design.Fittings!, hull.Spec, data).Hull!, Merged(design.Components, design.Fittings!, hull.Asked, data).Hull);
            (design.Components, design.Fittings) = (components, fittings);
            data.GroundDesigns[design.UniqueID] = GroundDesigner.WithChangedPart(design, Tracks, fit, data);
        }
    }
}
