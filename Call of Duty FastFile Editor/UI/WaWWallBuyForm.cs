using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWWallBuyForm : Form
{
    public Action? Jump { get; private set; }
    public string? WeaponFilter { get; private set; }
    private sealed record Row(MapEntsData Source, WaWWallBuy Wall, Action? Show)
    {
        public MapEntity Trigger => Source.Entities[Wall.Trigger];
    }

    public WaWWallBuyForm(IEnumerable<MapEntsData> sources, IEnumerable<(MapEntity Entity, Action? Show)> targets,
        Action<MapEntsData, Dictionary<int, Vector3>> stage)
    {
        Text = "Wall buy locations";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(760, 475);
        MinimumSize = new Size(720, 375);
        Padding = new Padding(10);
        var list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, Dock = DockStyle.Fill, AccessibleName = "Wall buy triggers" };
        list.Columns.Add("Weapon", 220);
        list.Columns.Add("Trigger position (X Y Z)", 245);
        list.Columns.Add("Entities", 86);
        list.Columns.Add("Zone offset", 110);
        var status = new Label { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 6, 0, 0) };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, WrapContents = false };
        var axes = new[] { "X", "Y", "Z" }.Select(axis =>
        {
            var box = new TextBox { Width = 95, AccessibleName = axis };
            tools.Controls.AddRange([new Label { Text = axis, AutoSize = true, Padding = new Padding(0, 5, 0, 0) }, box]);
            return box;
        }).ToArray();
        var move = new Button { Text = "Stage move", AutoSize = true };
        var show = new Button { Text = "Show on map", AutoSize = true };
        var prices = new Button { Text = "Prices", AutoSize = true };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
        CancelButton = close;
        tools.Controls.AddRange([move, show, prices, close]);
        Controls.AddRange([list, tools, status]);

        static IReadOnlyDictionary<string, string>[] Fields(MapEntsData data) => data.Entities.Select(e => e.Properties).ToArray();
        var actions = targets.ToDictionary(x => x.Entity, x => x.Show);
        foreach (var data in sources)
        foreach (var wall in WaWWallBuy.Read(Fields(data)).OrderBy(w => w.Weapon))
        {
            var entity = data.Entities[wall.Trigger];
            var row = new Row(data, wall, actions.GetValueOrDefault(entity));
            list.Items.Add(new ListViewItem(new[] { wall.Weapon, entity.Properties.GetValueOrDefault("origin") ?? "Missing",
                wall.Members.Count.ToString(), $"0x{entity.SourceOffset:X}" }) { Tag = row });
        }

        Row? Selected() => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as Row : null;
        void RefreshRow()
        {
            var row = Selected();
            show.Enabled = row?.Show != null;
            prices.Enabled = row != null;
            move.Enabled = row != null && row.Wall.Problem == null;
            status.Text = row == null ? (list.Items.Count == 0 ? "This file has no verified wall buy triggers." : "Select a weapon.") :
                row.Wall.Problem ?? $"Move the trigger and {row.Wall.Members.Count - 1} linked entities by the same distance. Orientation stays unchanged.\r\nReview the pending origins in Changes before saving.";
            var parts = row?.Trigger.Properties.GetValueOrDefault("origin")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < axes.Length; i++)
            {
                axes[i].Enabled = move.Enabled;
                axes[i].Text = parts?.ElementAtOrDefault(i) ?? "";
            }
        }
        list.SelectedIndexChanged += (_, _) => RefreshRow();
        Shown += (_, _) =>
        {
            if (list.Items.Count > 0) list.Items[0].Selected = true;
            RefreshRow();
        };
        show.Click += (_, _) => { Jump = Selected()?.Show; if (Jump != null) Close(); };
        prices.Click += (_, _) => { WeaponFilter = Selected()?.Wall.Weapon; Close(); };
        list.ItemActivate += (_, _) => show.PerformClick();
        move.Click += (_, _) =>
        {
            if (Selected() is not { } row) return;
            try
            {
                if (!WaWMapEntities.TryReadVector(string.Join(" ", axes.Select(a => a.Text.Trim())), out var point))
                    throw new InvalidDataException("Enter X, Y and Z using a decimal point.");
                stage(row.Source, row.Wall.Move(Fields(row.Source), point));
                list.SelectedItems[0].SubItems[1].Text = row.Trigger.Properties["origin"];
                RefreshRow();
                status.Text = $"Staged {row.Wall.Weapon} at {row.Trigger.Properties["origin"]}. Review all {row.Wall.Members.Count} origins in Changes.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException)
            {
                status.Text = ex.Message;
            }
        };
    }
}
