namespace Pulsar4X.Client;

/// <summary>
/// Shared modifier-key step sizes for the component and ship designers.
/// Shift multiplies the base step by 10; Ctrl multiplies it by 100. Ctrl wins when both are held.
/// </summary>
public static class DesignerModifierStep
{
    public const int ShiftMultiplier = 10;
    public const int CtrlMultiplier = 100;

    public const string Tooltip = "Hold Shift for 10× or Ctrl for 100×.";

    public static int Multiplier(bool shift, bool ctrl)
        => ctrl ? CtrlMultiplier : shift ? ShiftMultiplier : 1;

    public static int Amount(int step, bool shift, bool ctrl)
        => step * Multiplier(shift, ctrl);

    public static double Amount(double step, bool shift, bool ctrl)
        => step * Multiplier(shift, ctrl);
}
