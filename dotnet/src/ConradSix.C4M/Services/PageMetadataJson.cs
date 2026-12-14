namespace ConradSix.C4M.Services;

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

// A page's metadata belongs to the host: a JSON object of at most MaxBytes that the engine stores on the page, filters
// pages by and shows editors, but never interprets.
internal static class PageMetadataJson
{
    // Measured as compact UTF-8 JSON.
    public const int MaxBytes = 8 * 1024;

    public const string Empty = "{}";

    public const string TooLarge = "Metadata must be at most 8 KB (8192 bytes) as JSON.";

    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // The metadata as it's stored, or null when it's larger than MaxBytes. No metadata is an empty object.
    public static string? Serialize(IReadOnlyDictionary<string, JsonElement>? metadata)
    {
        if (metadata is null)
        {
            return Empty;
        }

        var json = JsonSerializer.Serialize(metadata, Options);
        return Encoding.UTF8.GetByteCount(json) <= MaxBytes ? json : null;
    }

    public static IReadOnlyDictionary<string, JsonElement> Deserialize(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, Options) ?? [];

    // Whether a containment filter is a JSON object, the only shape metadata has.
    public static bool IsObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
