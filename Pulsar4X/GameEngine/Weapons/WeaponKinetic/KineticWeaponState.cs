using System;
using Newtonsoft.Json;
using Pulsar4X.Components;

namespace Pulsar4X.Weapons;

/// <summary>
/// One kinetic gun's own state: rounds in its magazine, the reload under way, when it may fire next and its charged
/// capacitor. Saved with the component. The shared <see cref="WeaponState"/> still ties the gun to its fire control.
/// </summary>
public class KineticWeaponState : ComponentAbilityState
{
    /// <summary>Rounds in the magazine now.</summary>
    [JsonProperty]
    public int RoundsLoaded { get; internal set; }

    /// <summary>When the reload under way ends; <see cref="DateTime.MinValue"/> when none is.</summary>
    [JsonProperty]
    public DateTime ReloadDone { get; internal set; } = DateTime.MinValue;

    /// <summary>The gun may fire its next burst at or after this time.</summary>
    [JsonProperty]
    public DateTime NextFire { get; internal set; } = DateTime.MinValue;

    /// <summary>Energy held for the next shot, J (railguns; always 0 for a chemical gun).</summary>
    [JsonProperty]
    public double CapacitorJ { get; internal set; }

    /// <summary>Recoil momentum the gun has put into its ship since it was built, N·s. Not applied to the ship's motion yet.</summary>
    [JsonProperty]
    public double RecoilImpulseNs { get; internal set; }

    /// <summary>Rounds fired since the gun was built.</summary>
    [JsonProperty]
    public long RoundsFired { get; internal set; }

    [JsonConstructor]
    private KineticWeaponState() { }

    /// <summary>A gun that starts with a full magazine.</summary>
    public KineticWeaponState(ComponentInstance componentInstance, int magazineRounds) : base(componentInstance)
    {
        RoundsLoaded = Math.Max(0, magazineRounds);
    }
}
