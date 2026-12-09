using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Marks a creature's organ component whose organ has no working attribute yet (carapace, gut, spine-launcher,
/// heat-vents, brood-sac, resonance-crown by default). It does nothing on install.
/// </summary>
public class ThrumbroodOrganAtb : IComponentDesignAttribute
{
    public string OrganId;

    [JsonConstructor]
    public ThrumbroodOrganAtb(string organId)
    {
        OrganId = organId;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Thrumbrood organ";

    public string AtbDescription() => "A Thrumbrood organ (" + OrganId + ") with no effect yet";
}

/// <summary>
/// The mandibles: how much rock a day the creature bites off an asteroid it is at. Read by
/// <see cref="ThrumbroodProcessor"/>; enlarging the organ raises the rate in place.
/// </summary>
public class ThrumbroodMandiblesAtb : IComponentDesignAttribute
{
    public double Bite_kgPerDay;

    [JsonConstructor]
    public ThrumbroodMandiblesAtb(double bite_kgPerDay)
    {
        Bite_kgPerDay = bite_kgPerDay;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Mandibles";

    public string AtbDescription() => "Bites " + Bite_kgPerDay.ToString("0.#") + " kg of rock a day off an asteroid";
}
