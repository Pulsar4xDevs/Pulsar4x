using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// A card for a colony seat holder (administrator, industry head, market head), opened by clicking
/// their portrait. The details are the commander window's right-hand pane
/// (<see cref="DisplayHelpers.PersonCard"/>); below them is the head's chatter (<see cref="HeadCardUi.Chatter"/>).
/// </summary>
public sealed class HeadCardWindow : UniquePulsarGuiWindow<HeadCardWindow>
{
    readonly HeadCardState _state = new();

    HeadCardWindow()
    {
    }

    internal static HeadCardWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<HeadCardWindow>(out var window))
            return window;
        return _uiState.WindowManager.AddUniqueWindow(new HeadCardWindow());
    }

    /// <summary>
    /// Call right after drawing a seat portrait. When the seat is held, the portrait shows a tooltip
    /// and a click opens the card for that seat.
    /// </summary>
    public static void PortraitClick(int colonyId, int holderId, HeadSeat seat)
    {
        if (holderId < 0)
            return;
        if (ImGui.IsItemHovered())
            PlainText.Tooltip(HeadCardUi.ClickTooltip);
        if (ImGui.IsItemClicked())
        {
            var window = GetInstance();
            window._state.Open(colonyId, seat);
            window.IsActive = true;
        }
    }

    internal override void Display()
    {
        if (!IsActive || _state.Target is not { } target)
        {
            _state.Close();
            return;
        }

        var galaxy = _uiState.GameClient?.Galaxy;
        ColonyView? view = null;
        if (galaxy != null)
        {
            foreach (var summary in galaxy.KnownSystems)
            {
                view = galaxy.GetSystem(summary.SystemId)?.GetEntity(target.ColonyId)?.GetView<ColonyView>();
                if (view != null)
                    break;
            }
        }

        ImGui.SetNextWindowSize(new Vector2(Styles.LeftColumnWidthLg, 520), ImGuiCond.FirstUseEver);
        using (var w = Window.Scope(HeadCardUi.Title(view, target.Seat) + "###head-card", ref IsActive, _flags))
        {
            if (!w.Visible)
                return;
            if (galaxy == null || view == null)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "This colony is no longer visible.");
                return;
            }

            var person = HeadCardUi.Holder(view, target.Seat, galaxy.Commanders);
            if (person != null)
                DisplayHelpers.PersonCard(_uiState, person, galaxy.Time.GameDateTime, PortraitRenderer.LargeSize);
            else
                PlainText.Colored(Styles.DescriptiveColor,
                    HeadCardUi.HolderId(view, target.Seat) < 0 ? HeadCardUi.VacantText : HeadCardUi.NotInRosterText);

            ImGui.NewLine();
            DisplayHelpers.Header("Chatter");
            PriceIntelView? intel = null;
            ProfitHintsView? hints = null;
            var client = _uiState.GameClient;
            if (target.Seat == HeadSeat.MarketHead && person != null && client != null)
            {
                intel = PriceIntelDisplay.Cache.Get(client, target.ColonyId, client.GetPriceIntel);
                hints = ProfitHintsDisplay.Cache.Get(client, target.ColonyId, client.GetProfitHints);
            }
            ImGui.PushTextWrapPos(0f);
            string hintLine = ProfitHintsUi.HeadLine(hints);
            if (hintLine.Length > 0)
                ImGui.TextUnformatted(hintLine);
            foreach (var line in HeadCardUi.Chatter(target.Seat, target.ColonyId, intel, galaxy.EventLog))
                ImGui.TextUnformatted(line);
            ImGui.PopTextWrapPos();
        }
    }
}
