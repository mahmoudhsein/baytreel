using BaytReel.Core.Sources;

namespace BaytReel.Core.Tests;

public class SearchFormTests
{
    private static string RealPage(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RealSites", "confidencerealestate.com", name + ".html"));

    [Fact]
    public void TheFilterPanelOfARealListPage_IsFound_WithItsLabels()
    {
        var text = SearchForm.Text(RealPage("all-properties-page-1"));

        Assert.NotNull(text);
        foreach (var label in new[] { "Floor", "Furnished", "Condition", "Payment Type", "Number of Bedrooms", "Area", "Indoor Parking" })
        {
            Assert.Contains(label, text);
        }

        // The panel only, not the listing cards next to it.
        Assert.DoesNotContain("REF#", text);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "searchform.txt"), text);
    }

    [Fact]
    public void APageWithoutFilters_HasNone() =>
        Assert.Null(SearchForm.Text("""<html><body><form><input name="q"></form><p>Listings</p></body></html>"""));

    [Theory]
    [InlineData("Floor 1", "Floor", "1")]
    [InlineData("Floor: Ground", "Floor", "Ground")]
    [InlineData("Floors 3", "Floor", null)]
    [InlineData("Parking Spaces 2", "Parking Spaces", "2")]
    [InlineData("Payment Type Cash", "Floor", null)]
    [InlineData("Floor", "Floor", null)]
    public void ALabelRow_GivesTheTextAfterItsLabel(string row, string label, string? value) =>
        Assert.Equal(value, WebsiteSource.AfterLabel(row, label));

    [Fact]
    public void ALabelSelector_ReadsTheRowWithThatLabel_WhereverItSits_AndNothingWhenTheRowIsMissing()
    {
        var row = new FieldSelector { Selector = ".single-specification" };

        // Floor is the 5th row on one page; on another the same position holds Parking Spaces, or the Reference.
        Assert.Equal(["1"], WebsiteSource.ReadValues(RealPage("property-51608"), row with { Label = "Floor" }));
        Assert.Equal(["2"], WebsiteSource.ReadValues(RealPage("property-51608"), row with { Label = "Parking Spaces" }));
        Assert.Equal(["2"], WebsiteSource.ReadValues(RealPage("property-52102"), row with { Label = "Parking Spaces" }));
        Assert.Empty(WebsiteSource.ReadValues(RealPage("property-52102"), row with { Label = "Floor" }));
        Assert.Empty(WebsiteSource.ReadValues(RealPage("property-52265"), row with { Label = "Parking Spaces" }));
    }

    [Fact]
    public void IconFeatures_AreReadByTheirIcon_SoAShopsBathroomsArentTakenForBedrooms()
    {
        var feature = new FieldSelector { Selector = ".basic-info .feature", Pattern = @"(\d+)" };

        Assert.Equal(["2"], WebsiteSource.ReadValues(RealPage("property-52102"), feature with { Label = "bathroom icon" }));
        Assert.Equal(["1"], WebsiteSource.ReadValues(RealPage("property-52102"), feature with { Label = "bedrooms icon" }));
        // A commercial listing shows the bathrooms icon first and no bedrooms icon at all.
        Assert.Empty(WebsiteSource.ReadValues(RealPage("property-51743"), feature with { Label = "bedrooms icon" }));
        Assert.Equal(["1"], WebsiteSource.ReadValues(RealPage("property-51743"), feature with { Label = "bathroom icon" }));
        Assert.Equal(["175"], WebsiteSource.ReadValues(RealPage("property-51743"), feature with { Label = "area icon" }));
    }
}
