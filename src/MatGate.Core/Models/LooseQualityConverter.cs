using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatGate.Core.Models;

/// <summary>The picture quality by its name; one a newer version of an app wrote is "Auto" here instead of a library that cannot be read.</summary>
public sealed class LooseQualityConverter : JsonConverter<SessionQuality>
{
    public override SessionQuality Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        SessionQuality quality;
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return Enum.TryParse(reader.GetString(), ignoreCase: true, out quality) && Enum.IsDefined(quality) ? quality : SessionQuality.Auto;
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) && Enum.IsDefined((SessionQuality)number) ? (SessionQuality)number : SessionQuality.Auto;
            default:
                reader.Skip();
                return SessionQuality.Auto;
        }
    }

    public override void Write(Utf8JsonWriter writer, SessionQuality value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
