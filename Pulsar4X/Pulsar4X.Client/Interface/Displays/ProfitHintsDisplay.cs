using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Client;

/// <summary>
/// Market tab panel for the market head's Profit hints technique: goods this colony can make now, ranked by expected
/// profit at current same-body prices. Read once through <see cref="IGameClient.GetProfitHints"/> when the panel is
/// first opened for a colony, then cached; the Refresh button reads again. It never polls. All dynamic text goes
/// through TextUnformatted.
/// </summary>
public static class ProfitHintsDisplay
{
    /// <summary>Shared with the market head's card (<see cref="HeadCardWindow"/>), so both read once.</summary>
    internal static readonly ProfitHintsCache Cache = new();
    static readonly Vector4 Dim = new(0.65f, 0.65f, 0.70f, 1f);

    /// <summary>The game date each colony's cached result was read at, so the label does not move every frame.</summary>
    static readonly System.Collections.Generic.Dictionary<int, string> ReadAt = new();

    public static void Draw(int colonyId, IGameClient? client, string nowText)
    {
        if (!ImGui.CollapsingHeader("Profit hints###profit-hints-" + colonyId))
            return;

        var view = client == null ? null : Cache.Peek(client, colonyId);
        if (client != null && view == null)
        {
            view = Cache.Get(client, colonyId, client.GetProfitHints);
            ReadAt[colonyId] = nowText;
        }

        if (ImGui.Button("Refresh###profit-hints-refresh-" + colonyId) && client != null)
        {
            view = Cache.Refresh(client, colonyId, client.GetProfitHints);
            ReadAt[colonyId] = nowText;
        }
        if (ReadAt.TryGetValue(colonyId, out var readAt) && view != null)
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextUnformatted("Read " + readAt);
            ImGui.PopStyleColor();
        }

        ImGui.PushTextWrapPos(0f);
        if (ProfitHintsUi.StateOf(view) != PriceIntelState.Ready)
        {
            ImGui.TextUnformatted(ProfitHintsUi.Message(view));
        }
        else if (ImGui.BeginTable("##profit-hints-" + colonyId, 8, Styles.TableFlags))
        {
            ImGui.TableSetupColumn("Good");
            ImGui.TableSetupColumn("Sells at");
            ImGui.TableSetupColumn("Cost");
            ImGui.TableSetupColumn("Margin");
            ImGui.TableSetupColumn("Margin %");
            ImGui.TableSetupColumn("Demand");
            ImGui.TableSetupColumn("Est. profit");
            ImGui.TableSetupColumn("Buyer");
            ImGui.TableHeadersRow();
            foreach (var hint in ProfitHintsUi.Sort(view!.Hints))
            {
                var row = ProfitHintsUi.Row(hint);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.SellPrice);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.UnitCost);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Margin);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.MarginPercent);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Demand);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Profit);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Buyer);
            }
            ImGui.EndTable();
        }

        string skipped = ProfitHintsUi.SkippedLine(view);
        if (skipped.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextUnformatted(skipped);
            ImGui.PopStyleColor();
        }
        ImGui.PopTextWrapPos();
    }
}
