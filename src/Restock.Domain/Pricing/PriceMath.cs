namespace Restock.Domain.Pricing;

public readonly record struct PriceTier(decimal MinQuantity, decimal UnitPrice);

/// <summary>Amounts for one order line, all rounded to tetri (2 decimals).</summary>
public readonly record struct LineAmounts(decimal Gross, decimal Discount, decimal Net, decimal Vat, decimal Total);

/// <summary>
/// Price arithmetic. The single place prices are computed, so the catalog, the cart and checkout
/// can never disagree about what something costs.
/// </summary>
public static class PriceMath
{
    /// <summary>
    /// The tier that applies to <paramref name="quantity"/>: the highest min_quantity at or below it.
    /// Null when the quantity is below every tier (the product is not sold in that amount).
    /// </summary>
    public static decimal? ResolveUnitPrice(IEnumerable<PriceTier> tiers, decimal quantity) =>
        tiers.Where(t => t.MinQuantity <= quantity)
             .OrderByDescending(t => t.MinQuantity)
             .Select(t => (decimal?)t.UnitPrice)
             .FirstOrDefault();

    /// <summary>
    /// Line totals. The partnership discount comes off the net amount, then VAT is added on what
    /// remains. Unit prices are net of VAT (price_list_items.unit_price).
    /// </summary>
    public static LineAmounts CalculateLine(decimal quantity, decimal unitPrice, decimal discountPercent, decimal vatRate)
    {
        var gross = Round(quantity * unitPrice);
        var net = Round(quantity * unitPrice * (1 - discountPercent / 100m));
        var vat = Round(net * vatRate / 100m);
        return new LineAmounts(gross, gross - net, net, vat, net + vat);
    }

    /// <summary>VAT applies only if the seller is registered for it.</summary>
    public static decimal EffectiveVatRate(decimal productVatRate, bool sellerIsVatPayer) =>
        sellerIsVatPayer ? productVatRate : 0m;

    /// <summary>Commercial rounding to 2 decimals (0.005 rounds up), as on Georgian invoices.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Countable units (pieces, packs, cases) cannot be ordered in fractions.</summary>
    public static bool IsCountable(Enums.UnitOfMeasure unit) =>
        unit is Enums.UnitOfMeasure.Pcs or Enums.UnitOfMeasure.Pack or Enums.UnitOfMeasure.Case;
}
