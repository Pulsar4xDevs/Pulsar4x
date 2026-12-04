namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Which inner-ring design the power widget draws. Clicking the widget flips this; the
/// choice is stored in <see cref="GameSettings.PowerRingStyle"/> so it survives a restart.
/// </summary>
public enum PowerRingStyle
{
    /// <summary>v5: outer supply ring and an inner cyan log-scale headroom ring.</summary>
    Headroom = 0,

    /// <summary>
    /// Two half-rings: charge to the right (green/cyan) and discharge to the left
    /// (red/orange), scaled by time to full or empty. See <see cref="PowerEta"/>.
    /// </summary>
    Eta = 1,
}

/// <summary>
/// The active <see cref="PowerRingStyle"/>, and the pure toggle used by the click handler
/// and the tests. When a <see cref="GameSettings"/> is loaded it is the source of truth;
/// otherwise the choice lives in memory for the harness and unit tests.
/// </summary>
public static class PowerRingStyleState
{
    static PowerRingStyle _memory = PowerRingStyle.Headroom;

    public static PowerRingStyle Current
    {
        get
        {
            var settings = SettingsOrNull();
            return settings != null ? settings.PowerRingStyle : _memory;
        }
        set
        {
            _memory = value;
            var settings = SettingsOrNull();
            if (settings != null)
                settings.PowerRingStyle = value;
        }
    }

    /// <summary>The other style. Pure: does not touch settings or memory.</summary>
    public static PowerRingStyle Next(PowerRingStyle style)
        => style == PowerRingStyle.Headroom ? PowerRingStyle.Eta : PowerRingStyle.Headroom;

    /// <summary>Flip the current style and write it to client settings when those are loaded.</summary>
    public static PowerRingStyle Toggle()
    {
        Current = Next(Current);
        SettingsOrNull()?.Save();
        return Current;
    }

    /// <summary>Point the in-memory fallback at a freshly loaded or reset settings object.</summary>
    public static void SyncFrom(Pulsar4X.Client.GameSettings settings) => _memory = settings.PowerRingStyle;

    static Pulsar4X.Client.GameSettings? SettingsOrNull()
    {
        var state = Pulsar4X.Client.UpdateWindowState._uiState;
        return state?.GameSettings;
    }
}
