using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WorkspaceDocuments : ToolStrip
{
    internal sealed record Document(TabPage Page, RawFileNode? Raw)
    {
        public string Title => Raw == null ? Page.Name == "renderedMap" ? "Map Editor" : Page.Text : Path.GetFileName(Raw.FileName);
        public string PathLabel => Raw?.FileName ?? Page.Text;
    }

    private sealed class DocumentButton(Document document) : ToolStripButton
    {
        public readonly Document Document = document;
        public event Action? Close;
        private bool _closing;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _closing = e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && e.X >= Width - Padding.Right;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_closing && (e.Button == MouseButtons.Middle || e.X >= Width - Padding.Right)) Close?.Invoke();
            _closing = false;
        }

        protected override void OnClick(EventArgs e)
        {
            if (!_closing) base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var close = new Rectangle(Width - Padding.Right, 0, Padding.Right, Height);
            TextRenderer.DrawText(e.Graphics, "×", Font, close, Checked ? SystemColors.HighlightText : ThemeManager.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            if (!Checked) return;
            using var line = new SolidBrush(ThemeManager.Accent);
            e.Graphics.FillRectangle(line, 0, Height - 3, Width, 3);
        }
    }

    public WorkspaceDocuments()
    {
        Dock = DockStyle.Top;
        GripStyle = ToolStripGripStyle.Hidden;
        AccessibleName = "Open documents";
        AutoSize = false;
        Height = LogicalToDeviceUnits(34);
    }

    public event Action<Document?>? Navigate;
    private IEnumerable<DocumentButton> Buttons => Items.OfType<DocumentButton>();
    public IEnumerable<Document> OpenDocuments => Buttons.Select(b => b.Document);

    public void SelectDocument(Document? document)
    {
        if (document?.Raw != null)
            RemoveWhere(d => d.Page == document.Page && d.Raw == null);
        if (document != null && !Buttons.Any(b => b.Document == document))
        {
            var button = new DocumentButton(document)
            {
                ToolTipText = document.PathLabel, AccessibleName = document.PathLabel,
                Padding = new Padding(9, 5, LogicalToDeviceUnits(25), 5), Margin = new Padding(1, 1, 0, 0),
                DisplayStyle = ToolStripItemDisplayStyle.Text, AutoToolTip = false
            };
            button.Click += (_, _) => Navigate?.Invoke(document);
            button.Close += () => Close(button);
            Items.Add(button);
        }
        // Reserve space for the active view without changing Ctrl+Tab order.
        foreach (var b in Buttons)
        {
            b.Checked = b.Document == document;
            b.Overflow = b.Checked ? ToolStripItemOverflow.Never : ToolStripItemOverflow.AsNeeded;
        }
        RefreshTitles();
    }

    public void RefreshTitles()
    {
        foreach (var b in Buttons)
        {
            string title = b.Document.Title;
            if (title.Length > 34) title = title[..16] + "…" + title[^14..];
            b.Text = title.Replace("&", "&&") + (b.Document.Raw?.HasUnsavedChanges == true ? " *" : "");
            b.ToolTipText = b.Document.PathLabel;
        }
    }

    public void RemoveWhere(Func<Document, bool> match)
    {
        foreach (var b in Buttons.Where(b => match(b.Document)).ToArray()) b.Dispose();
    }

    public void CloseActive()
    {
        if (Buttons.FirstOrDefault(b => b.Checked) is { } b) Close(b);
    }

    private void Close(DocumentButton button)
    {
        if (button.Checked)
        {
            int index = Items.IndexOf(button);
            var next = Buttons.Where(b => b != button).ToArray();
            Navigate?.Invoke(next.Length == 0 ? null : next[Math.Min(index, next.Length - 1)].Document);
            if (button.Checked) return;
        }
        button.Dispose();
    }

    public void Cycle(int direction)
    {
        int index = Array.FindIndex(Buttons.ToArray(), b => b.Checked);
        if (index >= 0) Navigate?.Invoke(((DocumentButton)Items[(index + direction + Items.Count) % Items.Count]).Document);
    }
}
