using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class AssistantTranscript : RichTextBox
{
    private readonly List<ScriptLink> _links = [];
    private readonly Font _bold;
    private readonly Font _underline;
    public event Action<ScriptLink>? Navigate;

    public AssistantTranscript()
    {
        Dock = DockStyle.Fill;
        ReadOnly = true;
        DetectUrls = false;
        ScrollBars = RichTextBoxScrollBars.Vertical;
        BorderStyle = BorderStyle.None;
        _bold = new Font(Font, FontStyle.Bold);
        _underline = new Font(Font, FontStyle.Underline);
        MouseMove += (_, e) => Cursor = LinkAt(e.Location) != null ? Cursors.Hand : Cursors.IBeam;
        MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && SelectionLength == 0 && LinkAt(e.Location) is { } link)
                Navigate?.Invoke(link);
        };
    }

    private ScriptLink? LinkAt(Point point)
    {
        int index = GetCharIndexFromPosition(point);
        var position = GetPositionFromCharIndex(index);
        if (Math.Abs(position.X - point.X) > Font.Height || Math.Abs(position.Y - point.Y) > Font.Height) return null;
        return _links.FirstOrDefault(l => index >= l.Start && index < l.Start + l.Length);
    }

    private void Append(string text, Font font, Color color)
    {
        Select(TextLength, 0);
        SelectionFont = font;
        SelectionColor = color;
        SelectedText = text;
    }

    public void Start(string script, string prompt, AssistantProvider provider)
    {
        Append("You  ·  " + script + "\n", _bold, ThemeManager.Accent);
        Append(prompt + "\n\n", Font, ThemeManager.Text);
        Append(provider.DisplayName() + "\n", _bold, ThemeManager.Success);
        ScrollToCaret();
    }

    public void Delta(string text)
    {
        Append(text, Font, ThemeManager.Text);
        ScrollToCaret();
    }

    public void Render(AssistantChatStore store, AssistantProvider provider)
    {
        Clear();
        _links.Clear();
        foreach (var turn in store.Chat.Turns)
        {
            Start(turn.Script, turn.Prompt, provider);
            int cursor = 0;
            foreach (var link in turn.Links)
            {
                Append(turn.Answer[cursor..link.Start], Font, ThemeManager.Text);
                _links.Add(link with { Start = TextLength });
                Append(turn.Answer.Substring(link.Start, link.Length), _underline, ThemeManager.Accent);
                cursor = link.Start + link.Length;
            }
            Append(turn.Answer[cursor..] + "\n\n", Font, ThemeManager.Text);
        }
        if (store.Warning != null) Append(store.Warning + "\n", Font, ThemeManager.Warning);
        ScrollToCaret();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bold.Dispose();
            _underline.Dispose();
        }
        base.Dispose(disposing);
    }
}
