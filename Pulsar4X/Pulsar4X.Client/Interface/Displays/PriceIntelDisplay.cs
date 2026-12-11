using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Client;

/// <summary>
/// Market tab panel for the market head's Price intel technique: other same-body offices that
/// bid above our ask or ask below our bid. The result is read once through
/// <see cref="IGameClient.GetPriceIntel"/> when the panel is first opened for a colony, then
/// cached; the Refresh button reads again. It never polls. All dynamic text goes through
/// TextUnformatted.
/// </summary>
public static class PriceIntelDisplay
{
    /// <summary>Shared with the market head's card (<see cref="HeadCardWindow"/>), so both read once.</summary>
    internal static readonly PriceIntelCache Cache = new();
    static readonly Vector4 Dim = new(0.65f, 0.65f, 0.70f, 1f);
    const float PanelHeight = 230f;

    /// <summary>The game date each colony's cached result was read at, so the label does not move every frame.</summary>
    static readonly System.Collections.Generic.Dictionary<int, string> ReadAt = new();

    public static void Draw(int colonyId, IGameClient? client, string nowText)
    {
        if (!ImGui.CollapsingHeader("Price intel###price-intel-" + colonyId))
            return;

        var view = client == null ? null : Cache.Peek(client, colonyId);
        if (client != null && view == null)
        {
            view = Cache.Get(client, colonyId, client.GetPriceIntel);
            ReadAt[colonyId] = nowText;
        }

        if (ImGui.Button("Refresh###price-intel-refresh-" + colonyId) && client != null)
        {
            view = Cache.Refresh(client, colonyId, client.GetPriceIntel);
            ReadAt[colonyId] = nowText;
        }
        if (ReadAt.TryGetValue(colonyId, out var readAt) && view != null)
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextUnformatted("Read " + readAt);
            ImGui.PopStyleColor();
        }

        if (PriceIntelUi.StateOf(view) != PriceIntelState.Ready)
        {
            // Locked or empty: just the Reason line, no tall empty box.
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(PriceIntelUi.Message(view));
            ImGui.PopTextWrapPos();
            return;
        }

        if (ImGui.BeginChild("price-intel-body-" + colonyId, new Vector2(0, PanelHeight), ImGuiChildFlags.Borders))
        {
            foreach (var good in PriceIntelUi.SortGoods(view!.Goods))
                DrawGood(good);
        }
        ImGui.EndChild();
    }

    static void DrawGood(PriceIntelGood good)
    {
        string id = PriceIntelUi.IdOf(good);
        if (!ImGui.TreeNodeEx(PriceIntelUi.GoodHeading(good) + "###pi-good-" + id, ImGuiTreeNodeFlags.DefaultOpen))
            return;
        DrawQuotes("Higher bids elsewhere (they pay more than we ask)", "bids-" + id, PriceIntelUi.SortBids(good.HigherBids));
        DrawQuotes("Cheaper asks elsewhere (they sell below our bid)", "asks-" + id, PriceIntelUi.SortAsks(good.LowerAsks));
        ImGui.TreePop();
    }

    static void DrawQuotes(string title, string id, System.Collections.Generic.IReadOnlyList<PriceIntelQuote> quotes)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
        if (quotes.Count == 0)
        {
            ImGui.TextUnformatted("  None");
            return;
        }
        if (!ImGui.BeginTable("##pi-" + id, 5, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn("Colony");
        ImGui.TableSetupColumn("Faction");
        ImGui.TableSetupColumn("Price");
        ImGui.TableSetupColumn("Quantity");
        ImGui.TableSetupColumn("Spread");
        ImGui.TableHeadersRow();
        foreach (var quote in quotes)
        {
            var row = PriceIntelUi.Row(quote);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Colony);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Faction);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Price);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Quantity);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Spread);
        }
        ImGui.EndTable();
    }
}
