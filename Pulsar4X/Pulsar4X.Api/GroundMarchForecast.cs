using System;

namespace Pulsar4X.Api;

/// <summary>What an army's march to a colony would come to if it were ordered now. Hostile armies do not count in it, and nothing in it tells of them.</summary>
public sealed record GroundMarchForecast
{
    /// <summary>Why it cannot go there; empty when it can. When it cannot, only this and <see cref="Blocked"/> mean anything.</summary>
    public string Refusal { get; init; } = "";
    /// <summary>What is in the way by land, in a few words: "the sea is in the way". Empty when something else keeps the army.</summary>
    public string Blocked { get; init; } = "";
    /// <summary>It stands there already.</summary>
    public bool There { get; init; }

    /// <summary>The colony it goes to, and whether that is one of its own faction, where it is filled up.</summary>
    public string Goal { get; init; } = "";
    public bool GoalIsYours { get; init; }

    /// <summary>The time in the game that this is for, when the army sets out (later while it musters), and when it is there.</summary>
    public DateTime AsOf { get; init; }
    public DateTime Leaves { get; init; }
    public DateTime Arrives { get; init; }
    /// <summary>How far it marches, and how far a flotilla takes it over the sea.</summary>
    public double Km { get; init; }
    public double SeaKm { get; init; }
    /// <summary>The flotilla that takes it; empty when it goes by itself.</summary>
    public string Flotilla { get; init; } = "";

    /// <summary>The colony where it is filled up before it sets out; empty for none.</summary>
    public string RefilledAt { get; init; } = "";
    /// <summary>How full its tanks are when it sets out, 0 to 1, and the fuel that its tankers have for the others.</summary>
    public double TankShare { get; init; }
    public double TankerKg { get; init; }
    /// <summary>How far its fuel takes it when it sets out, and how much further when it is there. Null when nothing in it burns fuel.</summary>
    public double? RangeKm { get; init; }
    public double? RangeLeftKm { get; init; }

    /// <summary>How far it has marched when the first of its groups runs dry; null when the fuel lasts.</summary>
    public double? DryAfterKm { get; init; }
    /// <summary>How far and how long it goes without fuel, and how much longer the march takes for it.</summary>
    public double CrawlKm { get; init; }
    public TimeSpan Crawl { get; init; }
    public TimeSpan Delay { get; init; }

    /// <summary>The food and water in its ration packs and boxes when it sets out, on top of its supply points.</summary>
    public double RationsKg { get; init; }
    /// <summary>When its rations and supply points are used up and it lives on what everybody has in the pockets; null when they last.</summary>
    public DateTime? SuppliesEnd { get; init; }
    /// <summary>When that is gone too, and hunger begins to take its morale; null when it has food and water all the way.</summary>
    public DateTime? FoodEnds { get; init; }
}
