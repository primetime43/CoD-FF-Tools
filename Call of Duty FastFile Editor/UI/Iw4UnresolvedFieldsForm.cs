using FastFileLib;
using FastFileLib.Iw4;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class Iw4UnresolvedFieldsForm : Form
{
    public Iw4UnresolvedFieldsForm(string name, ZoneAssetBody body)
    {
        Text = $"{name} · {body.MissingFields.Count:N0} unresolved fields";
        Size = new Size(790, 520);
        StartPosition = FormStartPosition.CenterParent;
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            AccessibleName = "Unresolved pointer fields", VirtualMode = true
        };
        list.Columns.Add("Field or target type", 225);
        list.Columns.Add("Zone offset", 110);
        list.Columns.Add("Body offset", 110);
        list.Columns.Add("Stored word", 110);
        list.Columns.Add("Block address", 170);
        list.RetrieveVirtualItem += (_, e) =>
        {
            var field = body.MissingFields[e.ItemIndex];
            var p = new FastFileLib.Iw4.Pointer(field.Raw);
            string address = p.Kind == PointerKind.Offset ? $"Block {p.StreamBlockIndex} + 0x{p.Offset:X}" : p.Kind.ToString();
            e.Item = new ListViewItem([field.Target, $"0x{field.Offset:X}", $"+0x{field.Offset - body.StartOffset:X}",
                $"0x{field.Raw:X8}", address]);
        };
        list.VirtualListSize = body.MissingFields.Count;
        Controls.Add(list);
        ThemeManager.ApplyTheme(this);
    }
}
