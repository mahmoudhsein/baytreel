using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Verticals.RealEstate;

namespace BaytReel.Core.Tests;

/// <summary>
/// Sale or rent comes from what the source itself says, never from a default. A real case: Confidence's KS142060
/// ("Apartment for rent/Fully Furnished/...", $4,500) was imported as Sale because the site's tag said so.
/// </summary>
public sealed class DealTypeTests
{
    private const string Ks142060 = "Apartment for rent/ Fully Furnished/Panoramic View/YARZEH-BAABDA/REF#KS142060";

    private static readonly Dictionary<string, string> Words = new() { ["Rental"] = "rent", ["Rent"] = "rent", ["Sale"] = "sale" };

    private static WebsiteSourceConfig Config() => new()
    {
        BaseUrl = "https://confidencerealestate.com",
        AllowedHosts = ["confidencerealestate.com"],
        ListingUrlPattern = "/property/(?<id>\\d+)$",
        DealTypeMap = Words,
        Fields = new()
        {
            ["title"] = new FieldSelector { Selector = "h1" },
            ["price"] = new FieldSelector { Selector = ".price" },
            ["description"] = new FieldSelector { Selector = ".description" },
            ["dealType"] = new FieldSelector { Selector = ".deal" },
        },
    };

    private static ListingContent Read(string title, string price = "USD 4,500", string? tag = null, string description = "Nice flat.", string path = "/property/50813") =>
        WebsiteSource.Map(
            $"<html><body><h1>{title}</h1><span class=\"price\">{price}</span><div class=\"description\">{description}</div>{(tag is null ? "" : $"<span class=\"deal\">{tag}</span>")}</body></html>",
            new Uri("https://confidencerealestate.com" + path),
            Config());

    [Fact]
    public void TheRealCase_TitleSaysRent_SiteTagSaysSale_IsRent()
    {
        var listing = Read(Ks142060, tag: "Sale");

        Assert.Equal(("rent", 4_500L, PricePeriod.Monthly), (listing.DealType, listing.PriceAmount, listing.PricePeriod));
    }

    [Fact]
    public void TheOppositeMistake_TitleSaysSale_SiteTagSaysRental_IsSale()
    {
        // Seen on the same site: "50 SQM Office for Sale ... USD 80,000" tagged Rental.
        var listing = Read("50 SQM Office for Sale/Prime location/JDAIDE-METN/REF#HN143553", "USD 80,000", "Rental");

        Assert.Equal(("sale", PricePeriod.Total), (listing.DealType, listing.PricePeriod));
    }

    [Fact]
    public void TheRealCase_ST142295_DescriptionHeadingSaysRent_SiteTagSaysSale_IsRentAtAMonthlyPrice()
    {
        var listing = Read(
            "ULTRA-PRIME COMMERCIAL LAND/GHAZIR-KFARHBAB, KESEROUAN/REF#ST142295", "USD 7,500", "Sale",
            "For Rent: $90,000 / year + 1 Month Commission 1,400 sqm with an impressive 50-meter facade directly on Ghazir - Kfarhbab main highway.");

        Assert.Equal(("rent", 7_500L, PricePeriod.Monthly), (listing.DealType, listing.PriceAmount, listing.PricePeriod));
    }

    [Theory]
    [InlineData("Apartment for rent in Hamra", "rent")]
    [InlineData("شقة للايجار في الحمرا", "rent")]
    [InlineData("شقة للإيجار في الحمرا", "rent")]
    [InlineData("Appartement à louer à Achrafieh", "rent")]
    [InlineData("Appartement en location à Achrafieh", "rent")]
    [InlineData("Apartment for sale in Hamra", "sale")]
    [InlineData("شقة للبيع في الحمرا", "sale")]
    [InlineData("FOR SALE: villa in Broummana", "sale")]
    public void TitleWording_English_Arabic_AndFrench_DecidesWithoutAnyTag(string title, string expected) =>
        Assert.Equal(expected, Read(title).DealType);

    [Theory]
    [InlineData("Prime location apartment, 3 bedrooms")]
    [InlineData("Sea view/Prime location/Achrafieh")]
    [InlineData("Apartment for sale or for rent")]
    [InlineData("Rental income guaranteed, great investment")]
    public void NoClearWords_NoTag_IsUnknown_NeverSale(string title)
    {
        var listing = Read(title);

        Assert.Equal((null, null), (listing.DealType, listing.PricePeriod));
    }

    [Fact]
    public void NoWordsAtAll_SiteTagIsUsed()
    {
        Assert.Equal("rent", Read("Apartment in Hamra", tag: "Rental").DealType);
        Assert.Equal("sale", Read("Apartment in Hamra", tag: "Sale").DealType);
    }

    [Theory]
    [InlineData("USD 900 per month")]
    [InlineData("$900 / month")]
    [InlineData("USD 900 monthly")]
    [InlineData("900 USD / year")]
    public void ARecurringPrice_WithNothingElse_IsRent(string price) =>
        Assert.Equal("rent", Read("Apartment in Hamra", price).DealType);

    [Theory]
    [InlineData("/for-rent/apartment/12", "rent")]
    [InlineData("/rent/12", "rent")]
    [InlineData("/ar/للايجار/12", "rent")]
    [InlineData("/for-sale/apartment/12", "sale")]
    [InlineData("/buy/12", "sale")]
    [InlineData("/property/12", null)]
    [InlineData("/rental-guide/12", null)]
    public void TheAddressPath_IsUsedWhenNothingElseSays(string path, string? expected) =>
        Assert.Equal(expected, Read("Apartment in Hamra", path: path).DealType);

    [Fact]
    public void TheDescription_IsTheLastResort_AndNeverBeatsTheTag()
    {
        Assert.Equal("rent", Read("Apartment in Hamra", description: "Fully furnished apartment for rent, call us.").DealType);
        Assert.Equal("sale", Read("Apartment in Hamra", tag: "Sale", description: "Ideal for rent investors. Apartment for rent nearby too.").DealType);
    }

    [Fact]
    public void AnUnknownTagWord_IsKeptSoTheSourcePageReportsIt()
    {
        Assert.Equal("Auction", Read("Apartment in Hamra", tag: "Auction").DealType);
    }

    [Theory]
    [InlineData(null, "rent", null)]
    [InlineData(1L, "rent", PricePeriod.Monthly)]
    [InlineData(1L, "sale", PricePeriod.Total)]
    [InlineData(1L, null, null)]
    public void ThePricePeriod_IsNeverAssumed(long? amount, string? deal, PricePeriod? expected) =>
        Assert.Equal(expected, WebsiteSource.PeriodFor(amount, deal));
}
