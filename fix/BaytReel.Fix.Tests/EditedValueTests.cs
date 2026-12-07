using BaytReel.Core.Common;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Fix.Proposals;

namespace BaytReel.Fix.Tests;

public sealed class EditedValueTests
{
    private static readonly RealEstateVertical Vertical = new();

    [Theory]
    [InlineData("deal_type", " Sale ", "sale")]
    [InlineData("price_amount", "$450,000", "450000")]
    [InlineData("price_amount", "1 200 USD", "1200")]
    [InlineData("attributes.bedrooms", "3", "3")]
    [InlineData("attributes.size_sqm", "1,250", "1250")]
    [InlineData("attributes.property_type", "Apartment", "apartment")]
    [InlineData("attributes.furnished", "semi furnished", "semi_furnished")]
    [InlineData("title", "  Sea-view flat ", "Sea-view flat")]
    public void Accepts_AndStoresAsTheListingDoes(string field, string typed, string stored) =>
        Assert.Equal((stored, (string?)null), EditedValue.Normalize(field, typed, Vertical));

    [Theory]
    [InlineData("deal_type", "sael", ValidationCodes.Unsupported)]
    [InlineData("price_amount", "45o,000", ValidationCodes.Unsupported)]
    [InlineData("price_amount", "0", ValidationCodes.OutOfRange)]
    [InlineData("price_amount", "-5", ValidationCodes.Unsupported)]
    [InlineData("attributes.bedrooms", "2.5", ValidationCodes.OutOfRange)]
    [InlineData("attributes.bedrooms", "three", ValidationCodes.Unsupported)]
    [InlineData("attributes.floor", "300", ValidationCodes.OutOfRange)]
    [InlineData("attributes.property_type", "castle", ValidationCodes.Unsupported)]
    public void Refuses_ValuesTheVerticalWouldNotStore(string field, string typed, string code) =>
        Assert.Equal(((string?)null, code), EditedValue.Normalize(field, typed, Vertical));
}
