using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    // A game world can be opened without loading the graphics world.
    private Form CreateNavigationViewer(WaWAssetRange asset)
    {
        var graph = CurrentNavigation(asset)!;
        var dialog = new Form
        {
            Text = $"Navigation – {asset.Name}", StartPosition = FormStartPosition.CenterParent,
            Size = new Size(880, 560), MinimumSize = new Size(560, 380)
        };
        var nodes = CreateAssetList(("Node", 70), ("Type", 60), ("Position", 280), ("Outgoing", 80), ("Removed", 85));
        var links = CreateAssetList(("Target", 70), ("State", 90), ("Distance", 90), ("Return link", 100),
            ("Negotiation", 110), ("Zone offset", 110));
        nodes.AccessibleName = "Path nodes";
        links.AccessibleName = "Outgoing links";
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = dialog.ClientSize, SplitterDistance = 275 };
        split.Panel1.Controls.Add(nodes);
        split.Panel2.Controls.Add(links);
        var edit = new Button { AutoSize = true, Text = "Remove link", Enabled = false, Visible = CanEditNavigation(asset) };
        var close = new Button { AutoSize = true, Text = "Close", DialogResult = DialogResult.Cancel };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        bar.Controls.AddRange([close, edit]);
        var help = new Label { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(6),
            Text = graph.Nodes.Count == 0 ? "This world has no path nodes." :
                graph.CanEditLinks ? "Select a node to see outgoing links. Each direction is separate." :
                "Select a node to inspect its outgoing links. This graph is read-only." };
        dialog.Controls.AddRange([split, help, bar]);
        dialog.CancelButton = close;
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            int removed = node.Links.Count(l => l.IsRemoved);
            nodes.Items.Add(new ListViewItem([i.ToString(), node.Type.ToString(), node.Origin.ToString("G6"),
                (node.Links.Count - removed).ToString(), removed.ToString()]));
        }
        void ShowLinks(int selected = -1)
        {
            edit.Enabled = false;
            links.Items.Clear();
            if (nodes.SelectedIndices.Count != 1) return;
            int n = nodes.SelectedIndices[0];
            var outgoing = graph.Nodes[n].Links;
            foreach (var link in outgoing)
                links.Items.Add(new ListViewItem([link.TargetIndex.ToString(), link.IsRemoved ? "Removed" : "Active",
                    link.Distance.ToString("G6"), graph.HasReturnLink(n, link) ? "Yes" : "No",
                    link.IsNegotiation ? "Yes" : "No", $"0x{link.Offset:X}"]));
            if (selected < 0) return;
            int removed = outgoing.Count(l => l.IsRemoved);
            nodes.Items[n].SubItems[3].Text = (outgoing.Count - removed).ToString();
            nodes.Items[n].SubItems[4].Text = removed.ToString();
            links.Items[selected].Selected = true;
            links.Items[selected].EnsureVisible();
        }
        nodes.SelectedIndexChanged += (_, _) => ShowLinks();
        links.SelectedIndexChanged += (_, _) =>
        {
            edit.Enabled = nodes.SelectedIndices.Count == 1 && links.SelectedIndices.Count == 1;
            if (edit.Enabled)
                edit.Text = graph.Nodes[nodes.SelectedIndices[0]].Links[links.SelectedIndices[0]].IsRemoved
                    ? "Restore link" : "Remove link";
        };
        edit.Click += (_, _) =>
        {
            if (!CanEditNavigation(asset)) return;
            int n = nodes.SelectedIndices[0], index = links.SelectedIndices[0];
            try
            {
                graph = StageNavigationLink(asset.Navigation!, n, index, !graph.Nodes[n].Links[index].IsRemoved);
                ShowLinks(index);
                RefreshMapEdits();
            }
            catch (InvalidDataException ex)
            {
                MessageBox.Show(dialog, ex.Message, "Edit navigation link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        dialog.Shown += (_, _) =>
        {
            if (nodes.Items.Count > 0) nodes.Items[0].Selected = true;
        };
        ThemeManager.ApplyTheme(dialog);
        return dialog;
    }
}
