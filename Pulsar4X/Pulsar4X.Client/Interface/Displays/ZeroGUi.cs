using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The words the Production panel uses for zero-G lines and recipes.</summary>
public static class ZeroGUi
{
    /// <summary>The badge of a line in orbit: "Zero-G" for a workshop, "Orbital" for a drydock. Empty on the ground.</summary>
    public static string LineBadge(ProductionLineView line) => line.IsZeroG ? "Zero-G" : line.IsOrbital ? "Orbital" : "";

    public static string LineTip(ProductionLineView line)
        => line.IsZeroG ? "In orbit: it runs the recipes that need zero-G, and does those that gain from it faster and with less scrap."
            : line.IsOrbital ? "In orbit: finished hulls need no launch pad." : "";

    /// <summary>A recipe's tag on a line: "Zero-G required", "+25% Zero-G" where it has the bonus, "+25% in Zero-G" on the ground. Empty for ground work.</summary>
    public static string RecipeTag(ProductionLineView line, ConstructibleItemView item) => item.ZeroG switch
    {
        ZeroGRecipes.Required => "Zero-G required",
        ZeroGRecipes.Bonus => $"+{Percent(item.ZeroGPointsGain)}% " + (line.IsZeroG ? "Zero-G" : "in Zero-G"),
        _ => "",
    };

    /// <summary>The tag in full. Empty for ground work.</summary>
    public static string RecipeNote(ProductionLineView line, ConstructibleItemView item)
    {
        if (item.ZeroG == ZeroGRecipes.Required)
            return "Zero-G required: only a line in orbit makes it.";
        if (item.ZeroG != ZeroGRecipes.Bonus)
            return "";
        string gain = $"{Percent(item.ZeroGPointsGain)}% faster"
            + (item.ZeroGScrapShare < 1 ? $", with {Percent(1 - item.ZeroGScrapShare)}% less process scrap" : "");
        return line.IsZeroG ? $"Zero-G bonus: {gain}." : $"In orbit, on a zero-G line, it is {gain}.";
    }

    static string Percent(double share) => (share * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
}
