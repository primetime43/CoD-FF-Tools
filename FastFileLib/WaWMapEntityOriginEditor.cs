using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FastFileLib;

/// <summary>Applies origin and purchase changes against the same original map_ents offsets.</summary>
public static partial class WaWMapEntityOriginEditor
{
    public static byte[] Replace(ReadOnlySpan<byte> payload, IReadOnlyDictionary<int, string> origins) =>
        Replace(payload, origins, null);

    public static byte[] Replace(ReadOnlySpan<byte> payload, IReadOnlyDictionary<int, string> origins,
        IReadOnlyDictionary<int, int>? triggerCosts)
    {
        if (payload.Length == 0 || payload[^1] != 0 || payload[..^1].IndexOf((byte)0) >= 0)
            throw new InvalidDataException("The verified entity text must have one trailing NUL.");

        string original = Encoding.Latin1.GetString(payload[..^1]);
        var text = new StringBuilder(original);
        var replacements = new List<(Group Span, string Text)>();
        foreach (var (offset, position) in origins)
        {
            string[] coordinates = position.Split(' ');
            if (coordinates.Length != 3 || !coordinates.All(coordinate =>
                float.TryParse(coordinate, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)) ||
                position.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new InvalidDataException("An entity origin needs three finite coordinates.");
            replacements.Add((Field(offset, OriginLine(), "origin"), position));
        }
        if (triggerCosts != null)
            foreach (var (offset, cost) in triggerCosts)
            {
                var field = Field(offset, CostLine(), "zombie_cost");
                if (cost < 0 || !WaWZombieDoor.TryCost(field.Value, out _))
                    throw new InvalidDataException("A purchase cost must be a nonnegative integer.");
                replacements.Add((field, cost.ToString(CultureInfo.InvariantCulture)));
            }
        foreach (var (span, value) in replacements.OrderByDescending(r => r.Span.Index))
            text.Remove(span.Index, span.Length).Insert(span.Index, value);

        int excess = text.Length - original.Length;
        if (excess > 0)
        {
            // Reuse padding from shorter moves saved earlier before compacting any field separators.
            while (excess > 0 && text[^1] == ' ')
            {
                text.Length--;
                excess--;
            }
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
                throw new InvalidDataException($"The changes need {excess:N0} more bytes than the entity text can hold. Use shorter values or revert another edit.");
        }

        text.Append(' ', original.Length - text.Length).Append('\0');
        return Encoding.Latin1.GetBytes(text.ToString());

        Group Field(int offset, Regex pattern, string name)
        {
            if ((uint)offset >= (uint)original.Length || original[offset] != '{')
                throw new InvalidDataException("The entity start has changed. Reopen the FastFile before saving.");
            Match end = EntityEnd().Match(original, offset + 1);
            if (!end.Success) throw new InvalidDataException("The selected entity has no closing brace.");
            Match key = pattern.Match(original, offset + 1, end.Index - offset - 1);
            if (!key.Success) throw new InvalidDataException($"The selected entity has no stored {name} to replace.");
            for (Match next = key.NextMatch(); next.Success; next = next.NextMatch())
            {
                if (name == "zombie_cost") throw new InvalidDataException("The trigger has duplicate purchase costs.");
                key = next;
            }
            return key.Groups[1];
        }
    }

    [GeneratedRegex(@"(?m)^[ \t]*\}[ \t\r]*$")]
    private static partial Regex EntityEnd();

    [GeneratedRegex("(?im)^[ \\t]*\"origin\"[ \\t]*\"([^\"\\r\\n]*)\"[ \\t\\r]*$")]
    private static partial Regex OriginLine();

    [GeneratedRegex("(?im)^[ \\t]*\"zombie_cost\"[ \\t]*\"([^\"\\r\\n]*)\"[ \\t\\r]*$")]
    private static partial Regex CostLine();

    [GeneratedRegex("(?m)^[ \\t]*\"[^\"\\r\\n]+\"([ \\t]+)\"[^\"\\r\\n]*\"[ \\t\\r]*$")]
    private static partial Regex QuotedTokenSeparator();

}
