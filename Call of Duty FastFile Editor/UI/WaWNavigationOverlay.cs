using System.Drawing.Drawing2D;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWNavigationOverlay
{
    private readonly WaWNavigationGraph _graph;
    private readonly (int Source, int Target)[] _edges;
    private readonly Vector2[] _screen;

    public WaWNavigationOverlay(WaWNavigationGraph graph)
    {
        _graph = graph;
        _screen = new Vector2[graph.Nodes.Count];
        var edges = new List<(int, int)>();
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            if (!graph.Nodes[i].HasPosition)
                continue;
            foreach (var link in graph.Nodes[i].Links)
                if (!link.IsRemoved && link.TargetIndex != i && graph.Nodes[link.TargetIndex].HasPosition &&
                    (i < link.TargetIndex || !graph.HasReturnLink(i, link)))
                    edges.Add((i, link.TargetIndex));
        }
        _edges = edges.ToArray();
    }

    public int? SelectedIndex { get; set; }

    public string Status
    {
        get
        {
            if (SelectedIndex is not int index)
                return $"{_graph.Nodes.Count:N0} navigation nodes  •  Click a node to inspect links";
            var node = _graph.Nodes[index];
            string type = node.Type switch
            {
                1 => "Path node",
                16 => "Negotiation start",
                17 => "Negotiation end",
                _ => $"Type {node.Type}"
            };
            int oneWay = node.Links.Count(link => !link.IsRemoved && !_graph.HasReturnLink(index, link));
            int removed = node.Links.Count(link => link.IsRemoved);
            string summary = $"Node {index}  •  {type}  •  {node.Links.Count - removed} outgoing  •  {oneWay} one-way";
            return removed == 0 ? summary : $"{summary}  •  {removed} removed";
        }
    }

    public int? HitTest(Point mouse, Func<Vector3, Vector3> projectToScreen)
    {
        Vector2 cursor = new(mouse.X, mouse.Y);
        float distance = 6 * 6;
        float depth = float.NegativeInfinity;
        int? hit = null;
        for (int i = 0; i < _graph.Nodes.Count; i++)
        {
            var node = _graph.Nodes[i];
            if (!node.HasPosition)
                continue;
            Vector3 projected = projectToScreen(node.Origin);
            float candidate = Vector2.DistanceSquared(new Vector2(projected.X, projected.Y), cursor);
            if (candidate < distance || (candidate == distance && projected.Z > depth))
            {
                hit = i;
                distance = candidate;
                depth = projected.Z;
            }
        }
        return hit;
    }

    public void Draw(Graphics graphics, Size size, Func<Vector3, Vector2> projectToScreen)
    {
        using var edges = new GraphicsPath();
        using var nodes = new GraphicsPath(FillMode.Winding);
        for (int i = 0; i < _graph.Nodes.Count; i++)
        {
            var point = _screen[i] = projectToScreen(_graph.Nodes[i].Origin);
            if (IsFinite(point) && point.X >= -3 && point.Y >= -3 && point.X <= size.Width + 3 && point.Y <= size.Height + 3)
            {
                nodes.StartFigure();
                nodes.AddEllipse(point.X - 2, point.Y - 2, 4, 4);
            }
        }
        foreach (var (source, target) in _edges)
        {
            Vector2 a = _screen[source], b = _screen[target];
            if (!IsFinite(a) || !IsFinite(b) || Math.Max(a.X, b.X) < 0 || Math.Max(a.Y, b.Y) < 0 ||
                Math.Min(a.X, b.X) > size.Width || Math.Min(a.Y, b.Y) > size.Height)
                continue;
            edges.StartFigure();
            edges.AddLine(a.X, a.Y, b.X, b.Y);
        }
        if (edges.PointCount > 0)
        {
            using var pen = new Pen(Color.FromArgb(SelectedIndex.HasValue ? 65 : 100, 92, 230, 197));
            graphics.DrawPath(pen, edges);
        }
        if (nodes.PointCount > 0)
        {
            using var brush = new SolidBrush(Color.FromArgb(SelectedIndex.HasValue ? 140 : 255, Color.MediumAquamarine));
            graphics.FillPath(brush, nodes);
        }

        if (SelectedIndex is int index && IsFinite(_screen[index]))
        {
            using var twoWay = new Pen(Color.Aquamarine, 2);
            using var oneWay = new Pen(Color.Orange, 2);
            foreach (var link in _graph.Nodes[index].Links)
            {
                if (link.IsRemoved)
                    continue;
                Vector2 target = _screen[link.TargetIndex];
                if (!IsFinite(target))
                    continue;
                var pen = _graph.HasReturnLink(index, link) ? twoWay : oneWay;
                DrawArrow(graphics, pen, _screen[index], target);
                graphics.DrawEllipse(pen, target.X - 3, target.Y - 3, 6, 6);
            }
            Vector2 point = _screen[index];
            graphics.FillEllipse(Brushes.Black, point.X - 6, point.Y - 6, 12, 12);
            graphics.DrawEllipse(Pens.White, point.X - 6, point.Y - 6, 12, 12);
            graphics.FillEllipse(Brushes.White, point.X - 2, point.Y - 2, 4, 4);
        }
    }

    private static void DrawArrow(Graphics graphics, Pen pen, Vector2 from, Vector2 to)
    {
        graphics.DrawLine(pen, from.X, from.Y, to.X, to.Y);
        Vector2 delta = to - from;
        float length = delta.Length();
        if (!float.IsFinite(length) || length < 10)
            return;
        Vector2 direction = delta / length;
        Vector2 tip = to - direction * 4;
        Vector2 tail = tip - direction * 6;
        Vector2 side = new Vector2(direction.Y, -direction.X) * 3;
        graphics.DrawLine(pen, tip.X, tip.Y, tail.X + side.X, tail.Y + side.Y);
        graphics.DrawLine(pen, tip.X, tip.Y, tail.X - side.X, tail.Y - side.Y);
    }

    private static bool IsFinite(Vector2 point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
}
