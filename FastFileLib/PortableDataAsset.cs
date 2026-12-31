namespace FastFileLib;

/// <summary>Resolved text only. A null WaW cell is distinct from an empty string.</summary>
public record PortableDataAsset(string Name, string? Value = null, string?[][]? Rows = null)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.StartsWith(',') ||
            Name.Any(c => c is < ' ' or > '~') || (Rows == null) == (Value == null))
            throw new InvalidDataException("Supply an ASCII name and either Value or rectangular Rows.");
        if (Rows != null && (Rows.Length == 0 || Rows[0] is not { Length: > 0 } first ||
            Rows.Any(row => row == null || row.Length != first.Length)))
            throw new InvalidDataException("Provide a nonempty rectangular table.");
    }
}
