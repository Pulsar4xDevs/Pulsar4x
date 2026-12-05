using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client.Hosting;

/// <summary>The settings panel's editable fields (ImGui edits them by ref); <see cref="TryBuild"/> turns them into
/// <see cref="HostSettings"/>.</summary>
public sealed class HostSettingsDraft
{
    public int Port = HostSettings.DefaultPort;
    public string Bind = HostSettings.DefaultBind;
    public string SlotsText = "";
    public bool AutoJoin = true;
    public bool RequireModHash = true;
    public string PlayerName = "Host";

    /// <summary>The settings, or null with the problems in <paramref name="errors"/>.</summary>
    public HostSettings? TryBuild(IReadOnlyCollection<int>? humanFactionIds, out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        if (!HostSettings.TryParseSlots(SlotsText, out var slots, out var slotError))
            list.Add(slotError!);
        var settings = new HostSettings
        {
            Port = Port,
            Bind = (Bind ?? "").Trim(),
            Slots = slots,
            AutoJoin = AutoJoin,
            RequireModHash = RequireModHash,
            PlayerName = (PlayerName ?? "").Trim(),
        };
        list.AddRange(settings.Validate(humanFactionIds));
        errors = list;
        return list.Count == 0 ? settings : null;
    }
}
