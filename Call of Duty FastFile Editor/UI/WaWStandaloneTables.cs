using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWStandaloneTables
{
    public static Form Create(WaWAssetRange range)
    {
        if (range.PackIndex is { } pack)
            return Table("Pack index", pack.Entries.Count,
                $"{pack.Entries.Count:N0} of {pack.DeclaredCount:N0} entries    •    Magic 0x{pack.Magic:X8}    •    " +
                $"Timestamp {pack.Timestamp}    •    Alignment {pack.Alignment:N0}    •    Data start 0x{pack.DataStart:X}",
                [("Entry", 85), ("Hash", 160), ("Stored offset", 160), ("Stored size", 160)], index =>
                {
                    var row = pack.Entries[index];
                    return [(index + 1).ToString(), $"0x{row.Hash:X8}", $"0x{row.Offset:X}", $"{row.Size:N0}"];
                });

        var group = range.ModelPieces!;
        return Table("Model pieces", group.Pieces.Count,
            $"{group.Pieces.Count:N0} of {group.DeclaredCount:N0} pieces    •    Array pointer 0x{group.ArrayPointer:X8}",
            [("Piece", 65), ("Model", 240), ("Pointer", 105), ("Zone offset", 95),
                ("Word +0x04", 100), ("Word +0x08", 100), ("Word +0x0C", 100)], index =>
            {
                var row = group.Pieces[index];
                return [(index + 1).ToString(), row.Model?.AssetName ?? (row.ModelPointer == 0 ? "—" : "Unresolved"),
                    $"0x{row.ModelPointer:X8}", $"0x{row.Offset:X}", $"0x{row.Word04:X8}",
                    $"0x{row.Word08:X8}", $"0x{row.Word0C:X8}"];
            });

        Form Table(string title, int count, string summary, (string Title, int Width)[] columns, Func<int, string[]> cells)
        {
            var form = new Form
            {
                Text = $"{title} – {range.Name ?? $"0x{range.StartOffset:X}"}",
                StartPosition = FormStartPosition.CenterParent, Size = new Size(900, 500)
            };
            var list = new ListView
            {
                AccessibleName = title, View = View.Details, FullRowSelect = true, GridLines = true,
                Dock = DockStyle.Fill, VirtualMode = true
            };
            foreach (var column in columns) list.Columns.Add(column.Title, column.Width);
            list.RetrieveVirtualItem += (_, e) => e.Item = new ListViewItem(cells(e.ItemIndex));
            list.VirtualListSize = count;
            form.Controls.Add(list);
            form.Controls.Add(new Label { Dock = DockStyle.Top, AutoSize = true, Text = summary, Padding = new Padding(8) });
            ThemeManager.ApplyTheme(form);
            return form;
        }
    }
}
