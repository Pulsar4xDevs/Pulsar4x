namespace Pulsar4X.Api;

/// <summary>
/// How a colony's Spaceport and its shuttles look on the map. Looks only: cost, throughput, range and fuel are the same. The first
/// is what a save from before there were styles loads with.
/// </summary>
public enum SpaceportStyle
{
    /// <summary>Winged shuttles launched upright from the pad, gliding home to land on a runway beside the colony.</summary>
    Runway,
    /// <summary>Cylindrical shuttles on a reusable booster; both come down on their engines, caught by the launch tower's arms.</summary>
    CatchTower,
}
