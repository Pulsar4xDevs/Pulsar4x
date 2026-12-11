using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>ImGui drawing for the survey words and answers in <see cref="GeoSurveyUi"/>.</summary>
    public static class GeoSurveyDisplay
    {
        public static Vector4 ToneColor(SurveyTone tone) => tone switch
        {
            SurveyTone.Good => Styles.GoodColor,
            SurveyTone.Ok => Styles.OkColor,
            SurveyTone.Bad => Styles.BadColor,
            _ => Styles.NeutralColor,
        };

        /// <summary>One coloured line, e.g. "Crust" / "Surveyed", per layer the body has.
        /// A layer the body lacks is listed dim only when <paramref name="showAbsent"/>.</summary>
        public static void DrawLayerRows(GeoSurveyView? geo, bool showAbsent = false)
        {
            if (geo == null)
                return;
            foreach (var row in GeoSurveyUi.LayerRows(geo))
            {
                if (!row.Exists && !showAbsent)
                    continue;
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(row.Name);
                ImGui.PopStyleColor();
                ImGui.SameLine(90f);
                ImGui.PushStyleColor(ImGuiCol.Text, ToneColor(row.Tone));
                ImGui.TextUnformatted(row.State);
                ImGui.PopStyleColor();
            }
        }
    }
}
