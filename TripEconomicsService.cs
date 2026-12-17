namespace TouristAgentBot;

public sealed class TripEconomicsService
{
    public (decimal Cost, decimal Price, decimal Profit) Calculate(decimal hotels, decimal guides, decimal transport, decimal meals, decimal activities, decimal markupPercent)
    {
        var cost = hotels + guides + transport + meals + activities;
        var price = Math.Round(cost * (1 + markupPercent / 100m), 2);
        return (cost, price, price - cost);
    }

    public (decimal Profit, decimal MarginPercent) CalculateMargin(decimal cost, decimal price)
    {
        if (price <= 0m) return (0m, 0m);
        var profit = price - cost;
        var marginPercent = profit / price * 100m;
        return (profit, Math.Round(marginPercent, 2));
    }

    public (decimal Price, decimal Profit, decimal MarginPercent) CalculateForMargin(decimal cost, decimal targetMarginPercent)
    {
        if (targetMarginPercent >= 100m) return (0m, 0m, 0m);
        var price = cost / (1m - targetMarginPercent / 100m);
        price = Math.Round(price, 2);
        var margin = CalculateMargin(cost, price);
        return (price, margin.Profit, margin.MarginPercent);
    }
}
