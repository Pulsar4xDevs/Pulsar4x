using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;

namespace Pulsar4X.People;

/// <summary>
/// How a person likes to run things (docs/plans/fleet-survey-escort-doctrine.md): three axes, 0 to 1, that everybody has and
/// nobody chooses. Rolled once from the portrait seed, so a candidate keeps theirs when hired, then saved. The first reader
/// is a fleet's system survey.
/// </summary>
public class OfficerDoctrine
{
    // The middle third of an axis is Balanced.
    const float Low = 1f / 3;
    const float High = 2f / 3;

    /// <summary>0 bold, 1 cautious.</summary>
    [JsonProperty] public float Caution { get; internal set; } = 0.5f;
    /// <summary>0 silent, 1 active.</summary>
    [JsonProperty] public float Sensors { get; internal set; } = 0.5f;
    /// <summary>0 by the book, 1 independent.</summary>
    [JsonProperty] public float Initiative { get; internal set; } = 0.5f;

    [JsonIgnore] public bool Cautious => Caution > High;
    [JsonIgnore] public bool Bold => Caution < Low;
    [JsonIgnore] public bool Active => Sensors > High;
    [JsonIgnore] public bool Silent => Sensors < Low;
    [JsonIgnore] public bool Independent => Initiative > High;
    [JsonIgnore] public bool ByTheBook => Initiative < Low;

    /// <summary>The same seed always gives the same person. It draws nothing from the game's random.</summary>
    public static OfficerDoctrine FromSeed(int portraitSeed)
        => new() { Caution = Roll(portraitSeed, 1), Sensors = Roll(portraitSeed, 2), Initiative = Roll(portraitSeed, 3) };

    static float Roll(int seed, int axis) => (float)(unchecked((uint)Portraits.Derive(seed, axis)) / (double)uint.MaxValue);

    /// <summary>The person's doctrine. Balanced on every axis when there is nobody, or nothing was rolled.</summary>
    public static OfficerDoctrine Of(CommanderDB? person) => person?.Doctrine ?? new OfficerDoctrine();

    public OfficerDoctrine Clone() => new() { Caution = Caution, Sensors = Sensors, Initiative = Initiative };

    /// <summary>The axes in words, for the person's card.</summary>
    public IReadOnlyList<CommanderDoctrineSnapshot> Describe() => new[]
    {
        new CommanderDoctrineSnapshot("Caution", Cautious ? "Cautious" : Bold ? "Bold" : "Balanced",
            Cautious ? "Wants full escorts before sending a surveyor out, and calls the unarmed ones back when a contact shows up."
            : Bold ? "Spreads out to finish quickly, with thinner escorts, and presses on past a contact."
            : "Escorts the ships that need it and keeps clear of contacts."),
        new CommanderDoctrineSnapshot("Sensors", Silent ? "Silent" : Active ? "Active" : "Balanced",
            Silent ? "Goes in on passive sensors only."
            : Active ? "Goes in with active sensors on."
            : "Leaves the emission control as it is set."),
        new CommanderDoctrineSnapshot("Initiative", ByTheBook ? "By the book" : Independent ? "Independent" : "Balanced",
            ByTheBook ? "Starts nothing new after an unexpected contact, and reports it."
            : Independent ? "Sends ships to new tasks without asking."
            : "Works round trouble and reports it."),
    };
}
