using System;
using System.Collections.Generic;
using System.Globalization;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The crew market card on People, Crew &amp; training (multi-faction phase 8): list this colony's spare trained crew,
    /// and buy from other colonies on the same body. Formatters and buy/list helpers are pure for tests.
    /// </summary>
    public static class ColonyCrewMarketDisplay
    {
        sealed class Draft
        {
            public bool Listed;
            public int Reserve;
            public int Ask;
            public readonly Dictionary<(int SellerColonyId, int SpeciesId), int> Counts = new();
        }

        static readonly Dictionary<int, Draft> _drafts = new();

        /// <summary>No ask may go below the default fee (1.5× tuition).</summary>
        public static decimal ClampAsk(decimal ask, decimal defaultFee)
            => Math.Max(ask, defaultFee);

        /// <summary>An offer row can be bought when the engine left <see cref="CrewOfferView.Reason"/> empty.</summary>
        public static bool OfferEnabled(CrewOfferView offer)
            => string.IsNullOrEmpty(offer.Reason);

        public static string Credits(decimal amount)
            => amount.ToString("N0", CultureInfo.InvariantCulture) + " cr";

        public static string ShareText(decimal share)
            => (share * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";

        public static string SellerPayout(decimal fee, decimal share)
            => Credits(Math.Round(fee * share, 2));

        /// <summary>
        /// Faction to show on the seller tooltip. Null when the faction name is the same as the seller
        /// (typical for a bloc colony), so the Faction column can stay hidden.
        /// </summary>
        public static string? FactionTip(CrewOfferView offer)
            => string.Equals(offer.SellerColonyName, offer.SellerFactionName, StringComparison.Ordinal)
                ? null
                : offer.SellerFactionName;

        /// <summary>
        /// Why Buy is disabled: the offer's engine Reason, a bad count, or not enough funds.
        /// Null when the buy can be submitted.
        /// </summary>
        public static string? BuyReason(CrewOfferView offer, long count, decimal funds)
        {
            if (!OfferEnabled(offer))
                return offer.Reason;
            if (count < 1)
                return "Enter a count of at least 1.";
            if (count > offer.Available)
                return "Only " + offer.Available.ToString("N0", CultureInfo.InvariantCulture) + " are on offer.";
            decimal cost = offer.Fee * count;
            if (funds < cost)
                return "Need " + Credits(cost) + " (" + Credits(offer.Fee) + " each).";
            return null;
        }

        public static void Display(int colonyId, CrewMarketView view, GlobalUIState uiState)
        {
            if (!_drafts.TryGetValue(colonyId, out var draft))
            {
                draft = NewDraft(view);
                _drafts[colonyId] = draft;
            }
            if (!Kit.BeginCard("crew-market", Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.CardHead("Crew market", Kit.Glyph.Gear);

            // Selling: listed or not, then what is kept back and the ask.
            float toggleW = 34 + 10 + Kit.Measure("Listed", Kit.BodyPx).X;
            float y = Kit.SettingHead("Selling", view.Listed ? $"{view.SpareToSell:N0} for sale" : "Not listed",
                view.Listed ? $"{Credits(view.Fee)} each · you get {SellerPayout(view.Fee, view.SellerShare)}" : "", toggleW);
            ImGui.SetCursorPosY(y + (Kit.ControlH - 20) * 0.5f);
            Kit.Toggle("##crew-listed", "Listed", ref draft.Listed);
            Kit.Tip("Sell the pool above the reserve to colonies on this world.");

            float rowY = ImGui.GetCursorPosY();
            ImGui.SetCursorPosY(rowY);
            var keepAt = ImGui.GetCursorScreenPos();
            Kit.TextAt(keepAt + new System.Numerics.Vector2(0, 7), "Keep back", Kit.Muted);
            ImGui.Dummy(new System.Numerics.Vector2(Kit.Measure("Keep back", Kit.BodyPx).X, Kit.ControlH));
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(rowY);
            Kit.NumberBox("##crew-reserve", ref draft.Reserve, 90);
            if (draft.Reserve < 0)
                draft.Reserve = 0;
            Kit.Tip("Crew kept back from the market.");
            ImGui.SameLine(0, 16);
            ImGui.SetCursorPosY(rowY);
            var askAt = ImGui.GetCursorScreenPos();
            Kit.TextAt(askAt + new System.Numerics.Vector2(0, 7), "Ask", Kit.Muted);
            ImGui.Dummy(new System.Numerics.Vector2(Kit.Measure("Ask", Kit.BodyPx).X, Kit.ControlH));
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(rowY);
            Kit.NumberBox("##crew-ask", ref draft.Ask, 100);
            if (!ImGui.IsItemActive())
                draft.Ask = (int)Math.Round(ClampAsk(draft.Ask, view.DefaultFee));
            Kit.Tip($"Fee per crew, at least {Credits(view.DefaultFee)} (1.5× tuition of {Credits(view.TuitionEquivalent)}). "
                + $"The seller gets {ShareText(view.SellerShare)}.");
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(rowY);
            decimal ask = ClampAsk(draft.Ask, view.DefaultFee);
            bool changed = draft.Listed != view.Listed || draft.Reserve != view.Reserve || ask != view.Fee;
            if (Kit.Button("Update##crew-update", Kit.Tone.Primary, height: Kit.ControlH, enabled: changed))
            {
                draft.Ask = (int)Math.Round(ask);
                uiState.GameClient?.SubmitCommandAsync(new ListCrewCommand(colonyId, draft.Listed, draft.Reserve, ask));
            }

            // Buying from other colonies on this world.
            if (view.Offers.Count > 0)
            {
                Kit.Rule(6);
                Kit.Label("BUY", Kit.Faint, Kit.SmallPx);
                decimal funds = 0;
                var faction = uiState.GameClient?.Galaxy.Faction;
                if (faction != null)
                    funds = faction.Funds - faction.AccruedThisMonth;
                float buyW = Kit.Measure("Buy", Kit.BodyPx).X + 26;
                foreach (var offer in view.Offers)
                {
                    var key = (offer.SellerColonyId, offer.SpeciesId);
                    if (!draft.Counts.TryGetValue(key, out int count))
                        count = 1;
                    ImGui.PushID(offer.SellerColonyId);
                    ImGui.PushID(offer.SpeciesId);
                    float oy = Kit.SettingHead("", offer.SellerColonyName,
                        $"{offer.SpeciesName} · {offer.Available:N0} available · {Credits(offer.Fee)} each", 90 + 8 + buyW, Kit.BodyPx);
                    Kit.Tip(FactionTip(offer) ?? "");
                    ImGui.SetCursorPosY(oy);
                    if (Kit.NumberBox("##buy-count", ref count, 90))
                        count = Math.Max(1, count);
                    draft.Counts[key] = Math.Max(1, count);
                    ImGui.SameLine(0, 8);
                    ImGui.SetCursorPosY(oy);
                    string? reason = BuyReason(offer, count, funds);
                    if (Kit.Button("Buy", Kit.Tone.Primary, height: Kit.ControlH, enabled: reason == null))
                        uiState.GameClient?.SubmitCommandAsync(new BuyCrewCommand(colonyId, offer.SellerColonyId, offer.SpeciesId, count));
                    Kit.Tip(reason ?? "");
                    ImGui.PopID();
                    ImGui.PopID();
                }
            }
            Kit.EndCard();
        }

        static Draft NewDraft(CrewMarketView view) => new Draft
        {
            Listed = view.Listed,
            Reserve = (int)Math.Clamp(view.Reserve, 0, int.MaxValue),
            Ask = (int)Math.Clamp(Math.Round(ClampAsk(view.Fee, view.DefaultFee)), 0, int.MaxValue),
        };
    }
}
