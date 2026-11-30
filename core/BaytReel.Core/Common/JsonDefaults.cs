using System.Text.Json;
using System.Text.Json.Serialization;

namespace BaytReel.Core.Common;

/// <summary>Wire format shared by the API, job payloads and stored JSON.</summary>
public static class JsonDefaults
{
    /// <summary>Enums are lowercase strings on the wire: <c>PossiblyRemoved</c> → <c>"possibly_removed"</c>.</summary>
    public static JsonStringEnumConverter EnumConverter() => new(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false);

    public static JsonSerializerOptions Options { get; } = Create();

    public static void Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Add(EnumConverter());
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
