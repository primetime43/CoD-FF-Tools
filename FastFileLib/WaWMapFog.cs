using System.Globalization;
using System.Numerics;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Literal fog settings in a WaW map's createart script. A zero half-height means uniform density.</summary>
public sealed record WaWMapFog(float Start, float HalfDistance, float HalfHeight, float BaseHeight, Vector3 Color)
{
    internal static WaWMapFog? Read(string? worldName, byte[] zone, IReadOnlyList<WaWAssetRange> ranges)
    {
        if (string.IsNullOrWhiteSpace(worldName)) return null;
        string map = Path.GetFileNameWithoutExtension(WaWScriptDocument.Normalize(worldName));
        foreach (var range in ranges)
        {
            if (range.TypeId != (uint)CoD5AssetTypePS3.rawfile || range.Name is not string path) continue;
            string script = WaWScriptDocument.Normalize(path);
            if (!script.EndsWith($"/createart/{map}_art.gsc", StringComparison.OrdinalIgnoreCase) ||
                !RawFileScanner.TryReadWaWRawFile(zone, range.StartOffset, out _, out int offset, out int count) ||
                offset + count + 1 != range.EndOffset) continue;
            return FromScript(Encoding.Latin1.GetString(zone, offset, count));
        }
        return null;
    }

    public static WaWMapFog? FromScript(string source)
    {
        var script = new WaWScriptDocument("art.gsc", source);
        WaWMapFog? fog = null;
        foreach (var call in script.Reader.Calls)
        {
            if (call.Method || call.Path != null || call.Arguments == null ||
                !string.Equals(script.FunctionAt(call.Position)?.Name, "main", StringComparison.OrdinalIgnoreCase)) continue;
            bool volume = call.Function.Equals("setvolfog", StringComparison.OrdinalIgnoreCase);
            if (!volume && !call.Function.Equals("setexpfog", StringComparison.OrdinalIgnoreCase)) continue;
            // Multiple calls may be conditional. Do not guess the active branch or evaluate expressions.
            if (fog != null || call.Arguments != (volume ? 8 : 6)) return null;
            int start = source.IndexOf('(', call.Position) + 1;
            int end = source.IndexOf(')', start);
            if (start <= 0 || end <= start) return null;
            string[] args = source[start..end].Split(',');
            if (args.Length != call.Arguments) return null;
            var values = new float[args.Length];
            for (int i = 0; i < args.Length; i++)
                if (!float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                    !float.IsFinite(values[i])) return null;
            var color = new Vector3(values[^4], values[^3], values[^2]);
            if (values[0] < 0 || values[1] <= 0 || volume && values[2] <= 0 ||
                Vector3.Clamp(color, Vector3.Zero, Vector3.One) != color) return null;
            fog = new(values[0], values[1], volume ? values[2] : 0, volume ? values[3] : 0, color);
        }
        return fog;
    }
}
