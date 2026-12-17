namespace TouristAgentBot;

public sealed class TripEconomicsService
{
    public (decimal Cost, decimal Price, decimal Profit) Calculate(decimal hotels, decimal guides, decimal transport, decimal meals, decimal activities, decimal markupPercent)
    {
        var cost = hotels + guides + transport + meals + activities;
        var price = Math.Round(cost * (1 + markupPercent / 100m), 2);
        return (cost, price, price - cost);
    }
}
