using System.Text;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// How the console shows names that came off the network (lobby faction and player names). Pure: strips control
/// characters so a name cannot inject a newline or a bell into the UI (or a copied invite).
/// </summary>
public static class HostDisplayText
{
    /// <summary>The text with every control character removed (C0 and C1, including newline, tab and bell). Null or
    /// empty stays empty. Ordinary Unicode letters, marks and punctuation are kept.</summary>
    public static string Safe(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        StringBuilder? built = null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c))
            {
                built ??= new StringBuilder(text.Length).Append(text, 0, i);
                continue;
            }
            built?.Append(c);
        }
        return built?.ToString() ?? text;
    }
}
