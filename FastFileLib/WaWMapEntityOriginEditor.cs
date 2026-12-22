using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FastFileLib;

/// <summary>Changes entity origins without moving any block allocations.</summary>
public static partial class WaWMapEntityOriginEditor
{
    public static byte[] Replace(ReadOnlySpan<byte> payload, IReadOnlyDictionary<int, string> origins)
    {
        if (payload.Length == 0 || payload[^1] != 0 || payload[..^1].IndexOf((byte)0) >= 0)
            throw new InvalidDataException("The verified entity text must have one trailing NUL.");

        string original = Encoding.Latin1.GetString(payload[..^1]);
        var text = new StringBuilder(original);
        foreach (var (offset, position) in origins.OrderByDescending(edit => edit.Key))
        {
            string[] coordinates = position.Split(' ');
            if (coordinates.Length != 3 || !coordinates.All(coordinate =>
                float.TryParse(coordinate, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)) ||
                position.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new InvalidDataException("An entity origin needs three finite coordinates.");
            if ((uint)offset >= (uint)original.Length || original[offset] != '{')
                throw new InvalidDataException("The entity start has changed. Reopen the FastFile before saving.");

            Match end = EntityEnd().Match(original, offset + 1);
            Match key = OriginLine().Match(original, offset + 1);
            if (!end.Success || !key.Success || key.Index >= end.Index)
                throw new InvalidDataException("The selected entity has no stored origin to replace.");
            for (Match next = key.NextMatch(); next.Success && next.Index < end.Index; next = next.NextMatch())
                key = next;
            Group value = key.Groups[1];
            text.Remove(value.Index, value.Length).Insert(value.Index, position);
        }

        int excess = text.Length - original.Length;
        if (excess > 0)
        {
            // Adjacent quoted tokens have the same boundaries with or without a space between them.
            var separators = QuotedTokenSeparator().Matches(text.ToString());
            for (int i = separators.Count - 1; i >= 0 && excess > 0; i--)
            {
                Group separator = separators[i].Groups[1];
                int remove = Math.Min(excess, separator.Length);
                text.Remove(separator.Index, remove);
                excess -= remove;
            }
            if (excess > 0)
                throw new InvalidDataException("The moved origins exceed the available entity text space. Export the entity file to keep the edits.");
        }

        text.Append(' ', original.Length - text.Length).Append('\0');
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    [GeneratedRegex(@"(?m)^[ \t]*\}[ \t\r]*$")]
    private static partial Regex EntityEnd();

    [GeneratedRegex("(?im)^[ \\t]*\"origin\"[ \\t]*\"([^\"\\r\\n]*)\"[ \\t\\r]*$")]
    private static partial Regex OriginLine();

    [GeneratedRegex("(?m)^[ \\t]*\"[^\"\\r\\n]+\"([ \\t]+)\"[^\"\\r\\n]*\"[ \\t\\r]*$")]
    private static partial Regex QuotedTokenSeparator();

}
