using System.Net;
using System.Text.Json;

namespace BaytReel.Core.Tests.Infrastructure;

public static class ProblemAssertions
{
    /// <summary>Asserts the status code and the problem details "errorCode" extension.</summary>
    public static async Task AssertProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(errorCode, json.RootElement.GetProperty("errorCode").GetString());
    }

    /// <summary>Asserts a 400 validation problem with the given code for the field.</summary>
    public static async Task AssertValidationErrorAsync(this HttpResponseMessage response, string field, string code)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = json.RootElement.GetProperty("errors").GetProperty(field);
        Assert.Contains(errors.EnumerateArray(), e => e.GetString() == code);
    }
}
