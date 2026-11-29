using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wafish.Plugin.ProxyLog.Models;

/// <summary>
/// Lightweight header list — replaces Dictionary&lt;string, string&gt; to eliminate
/// Dictionary hash table overhead (buckets + entries arrays).
/// 
/// For 5-10 headers, a List of KeyValuePair saves ~200-400 bytes per instance:
/// - Dictionary: int[] buckets (prime-sized) + Entry[] entries (~40 bytes each)
/// - List: just a flat array of KeyValuePair (16 bytes each = 2 string refs)
/// 
/// Serialized as JSON object {"key":"value"} for frontend compatibility
/// via HeaderListJsonConverter — no frontend changes required.
/// </summary>
[JsonConverter(typeof(HeaderListJsonConverter))]
public sealed class HeaderList : List<KeyValuePair<string, string>>
{
    /// <summary>
    /// Creates an instance of <see cref="HeaderList"/> with the supplied inputs.
    /// </summary>
    public HeaderList() : base()
    {
    }

    /// <summary>
    /// Creates an instance of <see cref="HeaderList"/> with the supplied inputs.
    /// </summary>
    /// <param name="capacity">The capacity used for header list.</param>
    public HeaderList(int capacity) : base(capacity)
    {
    }

    /// <summary>
    /// Add a header key-value pair.
    /// </summary>
    /// <param name="key">The key used for header list.</param>
    /// <param name="value">The value used for header list.</param>
    public void Add(string key, string value) => Add(new KeyValuePair<string, string>(key, value));

    /// <summary>
    /// Find a value by key (linear search — O(n) but n ≤ 10 in practice).
    /// </summary>
    /// <param name="key">The key used to find a matching value.</param>
    public string? FindValue(string key)
    {
        foreach (var kvp in this)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value;
            }
        }

        return null;
    }
}

/// <summary>
/// Custom JSON converter that serializes HeaderList as {"key":"value"} object format
/// and deserializes back — maintaining backward compatibility with the Dictionary format
/// used by frontend and existing SQLite data.
/// </summary>
public sealed class HeaderListJsonConverter : JsonConverter<HeaderList?>
{
    /// <summary>
    /// Reads bytes from the header list JSON converter stream into the supplied buffer.
    /// </summary>
    /// <param name="reader">The reader that this operation can update.</param>
    /// <param name="typeToConvert">The type to convert used for header list JSON converter.</param>
    /// <param name="options">The options used for header list JSON converter.</param>
    public override HeaderList? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        // Read as JSON object {"key":"value"}
        using var doc = JsonDocument.ParseValue(ref reader);
        var list = new HeaderList(doc.RootElement.EnumerateObject().Count());

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var value = prop.Value.ValueKind == JsonValueKind.Null ? null : prop.Value.GetString();
            list.Add(prop.Name, value ?? string.Empty);
        }

        return list;
    }

    /// <summary>
    /// Writes the supplied bytes through the header list JSON converter stream.
    /// </summary>
    /// <param name="writer">The writer used for header list JSON converter.</param>
    /// <param name="value">The value used for header list JSON converter.</param>
    /// <param name="options">The options used for header list JSON converter.</param>
    public override void Write(Utf8JsonWriter writer, HeaderList? value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        // Write as JSON object {"key":"value"} — same format as Dictionary<string,string>
        writer.WriteStartObject();

        foreach (var kvp in value)
        {
            writer.WriteString(kvp.Key, kvp.Value);
        }

        writer.WriteEndObject();
    }
}
