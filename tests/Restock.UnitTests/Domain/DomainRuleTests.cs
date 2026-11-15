using Restock.Application.Common;
using Restock.Domain.Enums;
using Restock.Domain.Ordering;
using Restock.Domain.Pricing;

namespace Restock.UnitTests.Domain;

public sealed class PriceMathTests
{
    private static readonly PriceTier[] Tiers = [new(1, 1.90m), new(120, 1.85m), new(600, 1.78m)];

    [Theory]
    [InlineData(12, 1.90)]
    [InlineData(119, 1.90)]
    [InlineData(120, 1.85)]    // a tier applies from its min quantity inclusive
    [InlineData(599, 1.85)]
    [InlineData(600, 1.78)]
    [InlineData(10000, 1.78)]
    public void The_highest_tier_at_or_below_the_quantity_applies(decimal quantity, decimal expected) =>
        Assert.Equal(expected, PriceMath.ResolveUnitPrice(Tiers, quantity));

    [Fact]
    public void Below_every_tier_there_is_no_price() =>
        Assert.Null(PriceMath.ResolveUnitPrice([new PriceTier(10, 1m)], 5));

    [Fact]
    public void Line_applies_discount_before_vat_and_rounds_to_tetri()
    {
        // 588 x 1.85 = 1087.80 gross; -5% = 1033.41 net; 18% VAT = 186.0138 -> 186.01
        var line = PriceMath.CalculateLine(588, 1.85m, 5, 18);

        Assert.Equal(1087.80m, line.Gross);
        Assert.Equal(54.39m, line.Discount);
        Assert.Equal(1033.41m, line.Net);
        Assert.Equal(186.01m, line.Vat);
        Assert.Equal(1219.42m, line.Total);
        Assert.Equal(line.Gross - line.Discount + line.Vat, line.Total);
    }

    [Fact]
    public void Half_a_tetri_rounds_up() => Assert.Equal(0.13m, PriceMath.Round(0.125m));

    [Fact]
    public void A_seller_not_registered_for_vat_charges_none()
    {
        Assert.Equal(0m, PriceMath.EffectiveVatRate(18, sellerIsVatPayer: false));
        Assert.Equal(18m, PriceMath.EffectiveVatRate(18, sellerIsVatPayer: true));
    }

    [Theory]
    [InlineData(UnitOfMeasure.Pcs, true)]
    [InlineData(UnitOfMeasure.Case, true)]
    [InlineData(UnitOfMeasure.Kg, false)]
    [InlineData(UnitOfMeasure.L, false)]
    public void Only_countable_units_must_be_whole(UnitOfMeasure unit, bool countable) =>
        Assert.Equal(countable, PriceMath.IsCountable(unit));
}

public sealed class OrderWorkflowTests
{
    [Theory]
    [InlineData(OrderStatus.Placed, OrderStatus.Confirmed, OrderParty.Distributor)]
    [InlineData(OrderStatus.Placed, OrderStatus.Rejected, OrderParty.Distributor)]
    [InlineData(OrderStatus.Placed, OrderStatus.Cancelled, OrderParty.Retailer)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Shipped, OrderParty.Distributor)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Cancelled, OrderParty.Distributor)]
    [InlineData(OrderStatus.Shipped, OrderStatus.Delivered, OrderParty.Distributor)]
    public void Allowed(OrderStatus from, OrderStatus to, OrderParty party) =>
        Assert.True(OrderWorkflow.IsAllowed(from, to, party));

    [Theory]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Cancelled, OrderParty.Retailer)]   // too late for the shop
    [InlineData(OrderStatus.Placed, OrderStatus.Confirmed, OrderParty.Retailer)]      // cannot approve your own order
    [InlineData(OrderStatus.Placed, OrderStatus.Shipped, OrderParty.Distributor)]     // must confirm first
    [InlineData(OrderStatus.Shipped, OrderStatus.Cancelled, OrderParty.Distributor)]  // goods have left
    [InlineData(OrderStatus.Delivered, OrderStatus.Cancelled, OrderParty.Distributor)]
    [InlineData(OrderStatus.Cancelled, OrderStatus.Placed, OrderParty.Retailer)]
    public void Not_allowed(OrderStatus from, OrderStatus to, OrderParty party) =>
        Assert.False(OrderWorkflow.IsAllowed(from, to, party));

    [Fact]
    public void A_retailer_can_never_confirm_which_is_a_permission_not_a_state_problem()
    {
        Assert.False(OrderWorkflow.IsEverAllowed(OrderStatus.Confirmed, OrderParty.Retailer));   // -> 403
        Assert.True(OrderWorkflow.IsEverAllowed(OrderStatus.Cancelled, OrderParty.Retailer));    // sometimes -> 409 when too late
    }

    [Fact]
    public void Next_steps_drive_the_buttons_each_side_sees()
    {
        Assert.Equal([OrderStatus.Confirmed, OrderStatus.Rejected], OrderWorkflow.NextFor(OrderStatus.Placed, OrderParty.Distributor));
        Assert.Equal([OrderStatus.Cancelled], OrderWorkflow.NextFor(OrderStatus.Placed, OrderParty.Retailer));
        Assert.Empty(OrderWorkflow.NextFor(OrderStatus.Delivered, OrderParty.Distributor));
    }

    [Fact]
    public void Stock_is_released_on_cancel_or_reject_and_consumed_on_shipping()
    {
        Assert.True(OrderWorkflow.ReleasesReservation(OrderStatus.Cancelled));
        Assert.True(OrderWorkflow.ReleasesReservation(OrderStatus.Rejected));
        Assert.True(OrderWorkflow.ConsumesStock(OrderStatus.Shipped));
        Assert.False(OrderWorkflow.ConsumesStock(OrderStatus.Delivered));   // already gone at shipping
    }
}

public sealed class SlugTests
{
    [Theory]
    [InlineData("ბორჯომი", "borjomi")]
    [InlineData("წყალი & წვენი", "tsqali-tsveni")]
    [InlineData("ჟურნალი", "zhurnali")]
    [InlineData("Coca-Cola  Zero!", "coca-cola-zero")]
    [InlineData("  Beverages  ", "beverages")]
    [InlineData("რძის პროდუქტები", "rdzis-produktebi")]
    public void Creates_latin_url_slugs_including_from_georgian(string input, string expected) =>
        Assert.Equal(expected, Slug.Create(input));

    [Theory]
    [InlineData("borjomi", true)]
    [InlineData("coca-cola", true)]
    [InlineData("Borjomi", false)]
    [InlineData("-x", false)]
    [InlineData("ბორჯომი", false)]
    public void Validates_slugs(string slug, bool valid) => Assert.Equal(valid, Slug.IsValid(slug));
}
