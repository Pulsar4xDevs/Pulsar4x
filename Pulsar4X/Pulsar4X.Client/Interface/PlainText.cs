using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client
{
    /// <summary>
    /// ImGui's SetTooltip, TextWrapped, TextDisabled, TextColored and BulletText read their text as a printf format, so a '%' in it
    /// ("25% of the main rate", a name, a game message) prints garbage or nothing. These show the text as it is. For plain
    /// <c>ImGui.Text</c> use <c>ImGui.TextUnformatted</c>. <c>PlainTextTests</c> fails on a format call given text that is not a
    /// plain literal.
    /// </summary>
    public static class PlainText
    {
        /// <summary>The text with each '%' doubled, so an ImGui format call prints it as it is. Null is "".</summary>
        public static string Escape(string? text) => text?.Replace("%", "%%") ?? "";

        public static void Tooltip(string? text) => ImGui.SetTooltip(Escape(text));

        public static void Wrapped(string? text) => ImGui.TextWrapped(Escape(text));

        public static void Disabled(string? text) => ImGui.TextDisabled(Escape(text));

        public static void Colored(Vector4 colour, string? text) => ImGui.TextColored(colour, Escape(text));

        public static void Bullet(string? text) => ImGui.BulletText(Escape(text));
    }
}
