using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The hybrid market for blended goods (industry-water slice 3), drawn in the Market tab's detail pane when scrap,
    /// food or luxury goods is selected. Every lot the colony can buy in its system is graded from its blend: grade
    /// buckets (Scrap Bulk / Industrial / High-Grade / Exotic; Food Basic / Fresh / Gourmet; Luxuries Common / Fine /
    /// Rare), each bought from its cheapest lot, then the assayed lots one by one (melt value and vs-melt for scrap,
    /// origin, distance, rarity and value for luxuries). A buy takes a proportional slice of the seller's pile, so the
    /// seller's mix is what the buyer's blend takes in.
    /// </summary>
    public static class BlendedMarketDisplay
    {
        sealed class State
        {
            public bool Chart;
            public int Amount = 500;
            public int SelectedLot = -1;
            public bool BestValueFirst = true;
        }

        static readonly Dictionary<(int, string), State> States = new();

        /// <summary>Freight fee offered on a buy from another body, as a share of the price (a hauler claims the haul).</summary>
        public const decimal FreightShare = 0.1m;

        public static bool IsBlended(string cargoId) => cargoId is BlendMath.ScrapId or BlendMath.FoodId or BlendMath.LuxuryId;

        static State Of(int colonyId, string cargoId)
        {
            if (!States.TryGetValue((colonyId, cargoId), out var state))
                States[(colonyId, cargoId)] = state = new State();
            return state;
        }

        /// <summary>True when the detail pane shows the price chart instead of the hybrid view for this good.</summary>
        public static bool ShowsChart(int colonyId, string cargoId) => Of(colonyId, cargoId).Chart;

        /// <summary>"Hybrid · Chart" switch on the detail heading.</summary>
        public static void DrawModeToggle(int colonyId, string cargoId)
        {
            var state = Of(colonyId, cargoId);
            BlendUi.Dim("View:");
            ImGui.SameLine();
            if (ImGui.RadioButton("Hybrid##blend-mode", !state.Chart))
                state.Chart = false;
            ImGui.SameLine();
            if (ImGui.RadioButton("Chart##blend-mode", state.Chart))
                state.Chart = true;
        }

        /// <summary>The lots of one good, cheapest first.</summary>
        public static List<BlendLotView> LotsOf(BlendedMarketView view, string cargoId)
            => view.Lots.Where(l => l.Blend.CargoId == cargoId).OrderBy(l => l.Ask).ToList();

        /// <summary>One grade bucket: offered units, the lowest ask, and the mass-weighted mix of its lots.</summary>
        public sealed record Bucket(string Grade, long Units, decimal AskFrom, BlendLotView? Cheapest, IReadOnlyList<BlendShareView> Mix, int Lots);

        /// <summary>The grade buckets of a good, in grade order (an empty grade has no lots and no ask).</summary>
        public static List<Bucket> Buckets(BlendedMarketView view, string cargoId)
        {
            var lots = LotsOf(view, cargoId);
            var buckets = new List<Bucket>();
            foreach (var grade in BlendMath.GradesOf(cargoId))
            {
                var mine = lots.Where(l => l.Blend.Grade == grade).ToList();
                var mix = new Dictionary<string, (string Name, double Kg)>();
                foreach (var lot in mine)
                    foreach (var share in lot.Blend.Shares)
                    {
                        var had = mix.GetValueOrDefault(share.Id, (share.Name, 0));
                        mix[share.Id] = (share.Name, had.Item2 + share.Share * lot.Units);
                    }
                double total = mix.Values.Sum(v => v.Kg);
                var shares = mix.OrderByDescending(m => m.Value.Kg)
                    .Select(m => new BlendShareView(m.Key, m.Value.Name, total > 0 ? m.Value.Kg / total : 0)).ToList();
                buckets.Add(new Bucket(grade, mine.Sum(l => l.Units), mine.Count > 0 ? mine.Min(l => l.Ask) : 0,
                    mine.FirstOrDefault(), shares, mine.Count));
            }
            return buckets;
        }

        /// <summary>The ask against the lot's estimated worth here (melt for scrap, value for luxuries), as a fraction; null when unknown.</summary>
        public static double? VsWorth(BlendLotView lot)
        {
            double worth = lot.Blend.CargoId == BlendMath.ScrapId ? lot.Blend.MeltPerUnit
                : lot.Blend.CargoId == BlendMath.LuxuryId ? lot.Blend.ValuePerUnit : 0;
            return worth > 0 ? (double)lot.Ask / worth - 1 : null;
        }

        /// <summary>Indented grade rows under a blended good in the goods list: each grade with its lowest ask.</summary>
        public static void DrawGradeRows(BlendedMarketView view, string cargoId)
        {
            foreach (var bucket in Buckets(view, cargoId))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                BlendUi.Dim("    ▸ " + bucket.Grade + (bucket.Lots > 0 ? "" : " (none)"));
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                if (bucket.Lots > 0)
                    BlendUi.Dim(bucket.AskFrom.ToString("0.###"));
            }
            int assayed = LotsOf(view, cargoId).Count;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            BlendUi.Dim($"    ▾ {(cargoId == BlendMath.LuxuryId ? "Origin" : "Assayed")} lots ({assayed})");
        }

        public static void Draw(EntitySnapshot colony, BlendedMarketView view, MarketGoodView? ownListing, string cargoId, string goodName, GlobalUIState uiState)
        {
            var state = Of(colony.Id, cargoId);
            var lots = LotsOf(view, cargoId);
            var own = view.Own.FirstOrDefault(b => b.CargoId == cargoId);
            long offered = lots.Sum(l => l.Units);
            double massPerUnit = lots.FirstOrDefault()?.Blend.MassPerUnitKg ?? own?.MassPerUnitKg ?? 1;

            ImGui.PushID("blend-" + cargoId);
            BlendUi.Colored(new Vector4(0.55f, 0.75f, 1f, 1f), $"{goodName} — {lots.Count} lots · {Stringify.Mass(offered * massPerUnit)} offered");
            DrawQuickTrade(colony, view, ownListing, own, lots, cargoId, state, uiState);
            ImGui.Separator();

            DrawBuckets(colony, cargoId, Buckets(view, cargoId), state, uiState);
            ImGui.Spacing();
            if (cargoId == BlendMath.LuxuryId && state.BestValueFirst)
                lots = lots.OrderBy(l => VsWorth(l) ?? 0).ToList();
            DrawLots(colony, cargoId, lots, state, uiState);
            DrawLegend(lots, own);
            ImGui.Separator();

            if (cargoId == BlendMath.ScrapId)
            {
                if (state.SelectedLot >= 0 && state.SelectedLot < lots.Count)
                    DrawAppraisal(colony, lots[state.SelectedLot], view, uiState);
                else
                    BlendUi.Dim("Select a lot to see its assay and the appraisal at your Recycler.");
            }
            if (own != null)
            {
                ImGui.TextUnformatted(cargoId == BlendMath.FoodId ? "Colony food blend" : "Your stock");
                BlendUi.Breakdown(own);
                if (cargoId == BlendMath.FoodId)
                    DrawVariety(own);
            }
            ImGui.PopID();
        }

        static void DrawQuickTrade(EntitySnapshot colony, BlendedMarketView view, MarketGoodView? ownListing, BlendView? own,
            List<BlendLotView> lots, string cargoId, State state, GlobalUIState uiState)
        {
            ImGui.TextUnformatted("Quick trade:");
            ImGui.SameLine();
            bool any = lots.Count > 0;
            if (!any)
                ImGui.BeginDisabled();
            if (ImGui.Button("Buy cheapest") && any)
                Buy(colony, lots[0], state.Amount, uiState);
            if (!any)
                ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110f);
            ImGui.InputInt("units##quick", ref state.Amount, 100);
            state.Amount = Math.Max(1, state.Amount);
            if (cargoId == BlendMath.ScrapId && own != null)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted("|");
                ImGui.SameLine();
                if (ImGui.Button("Sell at melt value"))
                {
                    uiState.GameClient?.SubmitCommandAsync(new SetMarketListingCommand(
                        colony.Id, cargoId, own.Units, (decimal)Math.Round(own.MeltPerUnit, 3),
                        ownListing?.BuyQuantity ?? 0, ownListing?.Bid ?? 0, ownListing?.Reserve ?? 0));
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"List your {Stringify.Mass(own.Units * own.MassPerUnitKg)} of scrap at its melt value here, {own.MeltPerUnit:0.###} cr/u.");
                ImGui.SameLine();
                BlendUi.Dim($"≈ {own.MeltPerUnit:0.###} cr/u");
            }
            if (cargoId == BlendMath.LuxuryId)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Sort: best value", ref state.BestValueFirst);
            }
        }

        static void DrawBuckets(EntitySnapshot colony, string cargoId, List<Bucket> buckets, State state, GlobalUIState uiState)
        {
            bool food = cargoId == BlendMath.FoodId;
            if (!ImGui.BeginTable("##blend-grades", food ? 6 : 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
                return;
            ImGui.TableSetupColumn("Grade", ImGuiTableColumnFlags.WidthFixed, 110f);
            ImGui.TableSetupColumn("Offered", ImGuiTableColumnFlags.WidthFixed, 80f);
            ImGui.TableSetupColumn("Typical mix", ImGuiTableColumnFlags.WidthStretch);
            if (food)
                ImGui.TableSetupColumn("Variety", ImGuiTableColumnFlags.WidthFixed, 60f);
            ImGui.TableSetupColumn("Ask from", ImGuiTableColumnFlags.WidthFixed, 70f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 44f);
            ImGui.TableHeadersRow();
            foreach (var bucket in buckets)
            {
                ImGui.TableNextRow();
                ImGui.PushID(bucket.Grade);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(bucket.Grade);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(bucket.Lots > 0 ? Stringify.Mass(bucket.Units * (bucket.Cheapest?.Blend.MassPerUnitKg ?? 1)) : "—");
                ImGui.TableNextColumn();
                if (bucket.Lots > 0)
                {
                    BlendUi.Bar(bucket.Mix, 160f);
                    BlendUi.Dim(BlendUi.TopShares(bucket.Mix));
                }
                else
                    BlendUi.Dim("no lots");
                if (food)
                {
                    ImGui.TableNextColumn();
                    int types = bucket.Mix.Count(m => m.Share >= BlendMath.VarietyMinShare);
                    ImGui.TextUnformatted(bucket.Lots > 0 ? (types == 1 ? "1 type" : $"{types} types") : "");
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(bucket.Lots > 0 ? bucket.AskFrom.ToString("0.###") : "—");
                ImGui.TableNextColumn();
                if (bucket.Cheapest != null && ImGui.SmallButton("Buy"))
                    Buy(colony, bucket.Cheapest, state.Amount, uiState);
                if (bucket.Cheapest != null && ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Buy {state.Amount:N0} units from the cheapest {bucket.Grade} lot ({bucket.Cheapest.SellerName}).");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        static void DrawLots(EntitySnapshot colony, string cargoId, List<BlendLotView> lots, State state, GlobalUIState uiState)
        {
            if (lots.Count == 0)
            {
                BlendUi.Dim("No lots on offer in this system that you can buy.");
                return;
            }
            bool lux = cargoId == BlendMath.LuxuryId, scrap = cargoId == BlendMath.ScrapId;
            int columns = lux ? 9 : scrap ? 7 : 6;
            if (!ImGui.BeginTable("##blend-lots", columns, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
                return;
            ImGui.TableSetupColumn(lux ? "Lot / Seller" : "Lot / Source", ImGuiTableColumnFlags.WidthStretch);
            if (lux)
            {
                ImGui.TableSetupColumn("Grade", ImGuiTableColumnFlags.WidthFixed, 44f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.WidthFixed, 56f);
                ImGui.TableSetupColumn("Dist.", ImGuiTableColumnFlags.WidthFixed, 52f);
                ImGui.TableSetupColumn("Rarity", ImGuiTableColumnFlags.WidthFixed, 44f);
                ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthFixed, 48f);
            }
            else
            {
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.WidthFixed, 56f);
                ImGui.TableSetupColumn(scrap ? "Composition" : "Mix", ImGuiTableColumnFlags.WidthFixed, 124f);
                if (scrap)
                    ImGui.TableSetupColumn("Melt", ImGuiTableColumnFlags.WidthFixed, 48f);
                else
                    ImGui.TableSetupColumn("Grade", ImGuiTableColumnFlags.WidthFixed, 56f);
            }
            ImGui.TableSetupColumn("Ask", ImGuiTableColumnFlags.WidthFixed, 48f);
            if (lux || scrap)
                ImGui.TableSetupColumn(lux ? "vs val" : "vs melt", ImGuiTableColumnFlags.WidthFixed, 50f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 34f);
            ImGui.TableHeadersRow();

            for (int i = 0; i < lots.Count; i++)
            {
                var lot = lots[i];
                ImGui.TableNextRow();
                ImGui.PushID(i);
                ImGui.TableNextColumn();
                string title = lux ? (lot.Blend.Shares.FirstOrDefault()?.Name ?? "Luxuries") : lot.SellerName;
                if (ImGui.Selectable(title + "##lot", state.SelectedLot == i, ImGuiSelectableFlags.None))
                    state.SelectedLot = i;
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    BlendUi.Breakdown(lot.Blend with { Units = lot.Units });
                    ImGui.EndTooltip();
                }
                BlendUi.Dim((lux ? lot.SellerName : $"{(scrap ? "assayed" : "graded")} · {lot.Blend.Grade}") + (lot.SameBody ? " · here" : ""));
                double kg = lot.Units * lot.Blend.MassPerUnitKg;
                if (lux)
                {
                    ImGui.TableNextColumn();
                    BlendUi.Colored(GradeColor(lot.Blend.Grade), lot.Blend.Grade);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Mass(kg));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(lot.DistanceAu <= 0 ? "local" : lot.DistanceAu < 0.1 ? $"{lot.DistanceAu:0.0000} AU" : $"{lot.DistanceAu:0.##} AU");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"×{lot.Rarity:0.0}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(lot.Blend.ValuePerUnit.ToString("0.##"));
                }
                else
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Mass(kg));
                    ImGui.TableNextColumn();
                    BlendUi.Bar(lot.Blend.Shares, 120f);
                    BlendUi.Dim(BlendUi.TopShares(lot.Blend.Shares, 1));
                    ImGui.TableNextColumn();
                    if (scrap)
                        ImGui.TextUnformatted(lot.Blend.MeltPerUnit.ToString("0.###"));
                    else
                        ImGui.TextUnformatted(lot.Blend.Grade);
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(lot.Ask.ToString("0.###"));
                if (lux || scrap)
                {
                    ImGui.TableNextColumn();
                    if (VsWorth(lot) is double vs)
                        BlendUi.Colored(vs <= 0 ? Styles.GoodColor : Styles.TerribleColor, $"{vs * 100:+0;-0}%");
                }
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("Buy"))
                    Buy(colony, lot, state.Amount, uiState);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Buy {Math.Min(state.Amount, lot.Units):N0} units from {lot.SellerName}: a proportional slice of this lot's mix.");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        static Vector4 GradeColor(string grade) => grade switch
        {
            "Rare" or "Exotic" or "Gourmet" => new Vector4(0.75f, 0.55f, 0.95f, 1f),
            "Fine" or "High-Grade" or "Fresh" => new Vector4(0.45f, 0.70f, 0.95f, 1f),
            _ => Styles.DescriptiveColor,
        };

        static void DrawLegend(List<BlendLotView> lots, BlendView? own)
        {
            var seen = new List<BlendShareView>();
            foreach (var shares in lots.Select(l => l.Blend.Shares).Append(own?.Shares ?? Array.Empty<BlendShareView>()))
                foreach (var share in shares)
                    if (seen.All(s => s.Id != share.Id) && seen.Count < 12)
                        seen.Add(share);
            float right = ImGui.GetContentRegionAvail().X;
            float x = 0;
            foreach (var share in seen)
            {
                float w = ImGui.CalcTextSize(share.Name).X + 24f;
                if (x > 0 && x + w < right)
                    ImGui.SameLine();
                else
                    x = 0;
                ImGui.ColorButton("##leg" + share.Id, BlendUi.ColorOf(share.Id), ImGuiColorEditFlags.NoTooltip, new Vector2(10, 10));
                ImGui.SameLine();
                BlendUi.Dim(share.Name);
                x += w;
            }
        }

        static void DrawAppraisal(EntitySnapshot colony, BlendLotView lot, BlendedMarketView view, GlobalUIState uiState)
        {
            ImGui.TextUnformatted("Selected lot: " + lot.SellerName);
            BlendUi.Breakdown(lot.Blend with { Units = lot.Units });
            double raw = lot.Blend.Shares.Sum(s => s.Share * s.PricePerKg) * lot.Blend.MassPerUnitKg;
            double margin = lot.Blend.MeltPerUnit - (double)lot.Ask;
            ImGui.TextUnformatted("Appraisal at your recycler");
            if (ImGui.BeginTable("##appraisal", 2, ImGuiTableFlags.SizingFixedFit))
            {
                void Row(string label, string value, Vector4? color = null)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(label);
                    ImGui.TableNextColumn();
                    if (color is { } c) BlendUi.Colored(c, value); else ImGui.TextUnformatted(value);
                }
                Row("Raw constituent value", $"{raw:0.###} cr/u");
                Row("Recycler yield (specialist)", $"{view.RecyclerYield * 100:0}%");
                Row("Est. melt value", $"{lot.Blend.MeltPerUnit:0.###} cr/u");
                Row("Asking price", $"{lot.Ask:0.###} cr/u");
                Row("Margin per unit", $"{margin:+0.###;-0.###}", margin >= 0 ? Styles.GoodColor : Styles.TerribleColor);
                Row($"Lot margin ({lot.Units:N0} u)", $"{margin * lot.Units:+#,0;-#,0} cr", margin >= 0 ? Styles.GoodColor : Styles.TerribleColor);
                ImGui.EndTable();
            }
            if (ImGui.Button("Buy lot"))
                Buy(colony, lot, lot.Units, uiState);
            BlendUi.Dim($"At a generalist Refinery ({view.RefineryYield * 100:0}% yield) this lot melts to about {lot.Blend.RefineryMeltPerUnit:0.###} cr/u.");
        }

        static void DrawVariety(BlendView food)
        {
            ImGui.TextUnformatted("Variety effect");
            ImGui.TextUnformatted($"Distinct food types: {food.DistinctTypes}");
            ImGui.TextUnformatted("Morale from variety: ");
            ImGui.SameLine();
            BlendUi.Colored(food.VarietyBonus >= 0.5 ? Styles.GoodColor : Styles.DescriptiveColor, $"+{food.VarietyBonus:0.#}");
            BlendUi.Dim($"Up to +{BlendMath.MaxVarietyBonus:0}, each new origin adds less. Only colonies that eat from their stores count it.");
        }

        /// <summary>
        /// Buys up to <paramref name="units"/> from a lot: delivered at once on the same body, else sealed at the seller with
        /// a freight fee of <see cref="FreightShare"/> of the price for a hauler.
        /// </summary>
        static void Buy(EntitySnapshot colony, BlendLotView lot, long units, GlobalUIState uiState)
        {
            long take = Math.Min(units, lot.Units);
            if (take <= 0)
                return;
            decimal fee = lot.SameBody ? 0m : Math.Round(lot.Ask * take * FreightShare, 2);
            uiState.GameClient?.SubmitCommandAsync(new SealShipmentCommand(
                colony.Id, lot.SellerId, new[] { new SealLine(lot.Blend.CargoId, take) }, fee));
        }
    }
}
