using System.Collections;
using System.Reflection;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor.UI;

// Read-only fallback for decoded records without a dedicated preview.
// Follow a pointer only when the user expands it. Large arrays are paged.
internal sealed class Iw4AssetInspector : Form
{
    private const int PageSize = 128;
    private sealed record Page(IList Items, int First, int End);

    public Iw4AssetInspector(BaseAsset asset)
        : this(asset, $"{asset.Type} · {asset.GetDisplayName ?? $"0x{asset.Offset:X}"}") { }

    public Iw4AssetInspector(MaterialPass pass)
        : this(pass, $"Rendering pass · 0x{pass.Offset:X}") { }

    private Iw4AssetInspector(object asset, string title)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(780, 610);
        var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, AccessibleName = "Decoded fields" };
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Node is not { Tag: { } value } node || node.Nodes.Count != 1 || node.Nodes[0].Text != "") return;
            node.Nodes.Clear();
            if (value is Page page)
                AddItems(node.Nodes, page.Items, page.First, page.End);
            else if (value is IList list)
                AddItems(node.Nodes, list, 0, list.Count);
            else
                AddMembers(node.Nodes, value);
        };
        AddMembers(tree.Nodes, asset);
        Controls.Add(tree);
        ThemeManager.ApplyTheme(this);
    }

    private static void AddItems(TreeNodeCollection nodes, IList items, int first, int end)
    {
        if (end - first <= PageSize)
        {
            for (int i = first; i < end; i++) Add(nodes, $"[{i}]", items[i]);
            return;
        }
        int step = Math.Max(PageSize, (end - first + PageSize - 1) / PageSize);
        for (int i = first; i < end; i += step)
        {
            int limit = Math.Min(end, i + step);
            Branch(nodes, $"[{i} … {limit - 1}]", new Page(items, i, limit));
        }
    }

    private static void AddMembers(TreeNodeCollection nodes, object value)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
        var type = value.GetType();
        foreach (var field in type.GetFields(flags))
            Add(nodes, field.Name, field.GetValue(value));
        foreach (var property in type.GetProperties(flags))
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0) continue;
            if (value is FastFileLib.Iw4.Pointer && property.Name == "IsResolved") continue;
            Add(nodes, property.Name, property.GetValue(value));
        }
    }

    private static void Add(TreeNodeCollection nodes, string label, object? value)
    {
        switch (value)
        {
            case null: nodes.Add($"{label}   —"); break;
            case string text: nodes.Add($"{label}   {text}"); break;
            case int n when label is "Offset" or "SourceOffset" or "Raw" or "GlassPointer":
                nodes.Add($"{label}   0x{n:X8}");
                break;
            case FastFileLib.Iw4.Pointer p:
                Branch(nodes, $"{label}   {p.Kind}  0x{p.Raw:X8}", p);
                break;
            case IList { Count: 0 }: nodes.Add($"{label}   [0]"); break;
            case IList list: Branch(nodes, $"{label}   [{list.Count:N0}]", list); break;
            default:
                var type = value.GetType();
                if (type.IsPrimitive || type.IsEnum || type.Namespace == "System.Numerics")
                    nodes.Add($"{label}   {value}");
                else
                    Branch(nodes, $"{label}   {type.Name}", value);
                break;
        }
    }

    private static void Branch(TreeNodeCollection nodes, string label, object value)
    {
        var node = nodes.Add(label);
        node.Tag = value;
        node.Nodes.Add("");
    }
}
