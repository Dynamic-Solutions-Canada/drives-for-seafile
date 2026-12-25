using System.Text.Json;
using System.Text.Json.Serialization;

namespace SeafileSync.Web;

/// <summary>
/// Reads a yes or no that a server may write as a boolean, a number or text. Anything that is not clearly "no"
/// counts as yes, so an unfamiliar way of saying "encrypted" never makes a library look readable.
/// </summary>
internal sealed class LooseBooleanConverter : JsonConverter<bool>
{
    public override bool HandleNull => true;

    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null or JsonTokenType.False => false,
            JsonTokenType.Number => reader.GetDouble() != 0,
            JsonTokenType.String => reader.GetString() is not ("" or "0" or "false" or "False"),
            _ => true,
        };

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}
