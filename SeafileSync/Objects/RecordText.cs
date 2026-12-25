using System.Globalization;
using System.Text;

namespace SeafileSync.Objects;

/// <summary>
/// Builds a stored record's JSON exactly as Seafile's own programs write it: fields in alphabetical order, a space
/// after each colon and comma, and only what JSON insists on escaped. A record's ID is made from its bytes, so the same
/// folder written in another way would count as another folder.
/// </summary>
internal sealed class RecordText
{
    private readonly StringBuilder _text = new();

    public RecordText Raw(string text)
    {
        _text.Append(text);
        return this;
    }

    public RecordText Number(long value)
    {
        _text.Append(value.ToString(CultureInfo.InvariantCulture));
        return this;
    }

    public RecordText Quoted(string value)
    {
        _text.Append('"');

        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    _text.Append("\\\"");
                    break;
                case '\\':
                    _text.Append(@"\\");
                    break;
                case '\b':
                    _text.Append("\\b");
                    break;
                case '\f':
                    _text.Append("\\f");
                    break;
                case '\n':
                    _text.Append("\\n");
                    break;
                case '\r':
                    _text.Append("\\r");
                    break;
                case '\t':
                    _text.Append("\\t");
                    break;
                case < ' ':
                    _text.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
                    break;
                default:
                    _text.Append(c);
                    break;
            }
        }

        _text.Append('"');
        return this;
    }

    public byte[] ToBytes() => Encoding.UTF8.GetBytes(_text.ToString());
}
