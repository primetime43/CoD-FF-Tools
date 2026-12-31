using Call_of_Duty_FastFile_Editor.Models;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class MapMarkerInspector : UserControl
{
    private sealed record Marker(MapEntity Entity)
    {
        public Vector3 Position => Entity.TryGetOrigin(out var p) ? p : default;
        public override string ToString() => $"{Entity.DisplayName}   {Position.X:G}, {Position.Y:G}, {Position.Z:G}";
    }

    private readonly ComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Entity class", DropDownWidth = 320, Dock = DockStyle.Top };
    private readonly ListBox _points = new() { IntegralHeight = false, HorizontalScrollbar = true,
        AccessibleName = "Map markers", Dock = DockStyle.Fill };
    private readonly TextBox _details = new() { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Bottom, Height = 140 };
    private readonly Label _count = new() { AutoSize = true, Dock = DockStyle.Top };
    private readonly Marker[] _all;
    private Marker[] _filtered = [];
    private bool _spawns, _links;
    private readonly (Marker From, Marker To)[] _edges;
    public bool HasLinks => _edges.Length > 0;
    public (Vector3, Vector3)[] Edges => !_links ? [] : _edges.Where(e => _filtered.Contains(e.From) || _filtered.Contains(e.To))
        .Select(e => (e.From.Position, e.To.Position)).ToArray();
    private bool _updating;
    public event Action<MapEntity>? Selected;
    public event Action<MapEntity>? Activated;
    public event Action? FilterChanged;
    public Vector3[] Locations => _filtered.Select(p => p.Position).ToArray();
    public bool HasSpawns => _all.Any(p => IsSpawn(p.Entity));

    public static bool IsSpawn(MapEntity e) =>
        e.ClassName.Equals("info_player_start", StringComparison.OrdinalIgnoreCase) ||
        e.ClassName.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) &&
        e.ClassName.Split('_').Contains("spawn", StringComparer.OrdinalIgnoreCase);

    public MapMarkerInspector(IEnumerable<MapEntity> entities, Iw4MapTools? edits)
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(6);
        _all = entities.Where(e => e.TryGetOrigin(out _)).Select(e => new Marker(e)).ToArray();
        // An entity target can address multiple named entities. Preserve all positioned matches.
        _edges = (from source in _all
                  let target = source.Entity.Properties.GetValueOrDefault("target")
                  where !string.IsNullOrWhiteSpace(target)
                  join destination in _all on target equals destination.Entity.Properties.GetValueOrDefault("targetname")
                  select (source, destination)).ToArray();
        var move = new Button { Text = "Move entity", Dock = DockStyle.Bottom, AutoSize = true, Visible = edits != null };
        var reset = new Button { Text = "Reset position", Dock = DockStyle.Bottom, AutoSize = true, Visible = edits != null };
        var follow = new Button { Text = "Follow target", Dock = DockStyle.Bottom, AutoSize = true, Visible = false };
        move.Click += (_, _) => { if (_points.SelectedItem is Marker m) edits?.Edit(m.Entity); };
        reset.Click += (_, _) =>
        {
            if (_points.SelectedItem is Marker m && WaWMapEntities.TryReadVector(m.Entity.OriginalOrigin, out var point))
            {
                edits?.Move(m.Entity, point);
                Selected?.Invoke(m.Entity);
            }
        };
        follow.Click += (_, _) =>
        {
            if (_points.SelectedItem is not Marker marker) return;
            var targets = _edges.Where(e => e.From == marker).Select(e => e.To).ToArray();
            if (targets.Length == 0) return;
            if (_group.SelectedIndex != 0) _group.SelectedIndex = 0;
            _points.SelectedItem = targets[0];
        };
        var open = new Button { Text = "Open in Entities", Dock = DockStyle.Bottom, AutoSize = true, Enabled = false };
        Controls.AddRange([_points, _details, open, follow, reset, move, _count, _group]);
        reset.Enabled = move.Enabled = false;
        _group.SelectedIndexChanged += (_, _) => { if (!_updating) RefreshMarkers(); };
        _points.SelectedIndexChanged += (_, _) =>
        {
            var marker = _points.SelectedItem as Marker;
            open.Enabled = move.Enabled = marker != null;
            reset.Enabled = marker != null && marker.Entity.Properties.GetValueOrDefault("origin") != marker.Entity.OriginalOrigin;
            follow.Visible = marker != null && _links && _edges.Count(e => e.From == marker) == 1;
            _details.Text = marker == null ? "" : string.Join(Environment.NewLine,
                marker.Entity.Properties.Select(kv => $"{kv.Key}  {kv.Value}"));
            if (!_updating && marker != null) Selected?.Invoke(marker.Entity);
        };
        _points.DoubleClick += (_, _) => open.PerformClick();
        open.Click += (_, _) =>
        {
            if (_points.SelectedItem is Marker marker) Activated?.Invoke(marker.Entity);
        };
    }

    public void RefreshLocations(MapEntity? selected)
    {
        _updating = true;
        _points.Items.Clear();
        _points.Items.AddRange(_filtered);
        Highlight(selected);
    }

    public void SetMode(bool spawns, bool links)
    {
        _links = links;
        _spawns = spawns;
        _updating = true;
        _group.Items.Clear();
        _group.Items.Add(links ? "All linked entities" : spawns ? "All spawns" : "All entities");
        foreach (var name in Candidates().Select(m => m.Entity.ClassName)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            _group.Items.Add(name);
        _group.SelectedIndex = 0;
        _updating = false;
        RefreshMarkers();
    }

    private IEnumerable<Marker> Candidates() => _links ? _edges.SelectMany(e => new[] { e.From, e.To }).Distinct() :
        _all.Where(m => !_spawns || IsSpawn(m.Entity));

    private void RefreshMarkers()
    {
        _filtered = Candidates().Where(p => _group.SelectedIndex == 0 ||
            p.Entity.ClassName.Equals(_group.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        _points.BeginUpdate();
        _points.Items.Clear();
        _points.Items.AddRange(_filtered);
        _points.EndUpdate();
        _count.Text = $"{_filtered.Length:N0} {(_spawns ? "spawns" : "entities")} with an origin";
        FilterChanged?.Invoke();
    }

    public void Highlight(MapEntity? entity)
    {
        _updating = true;
        _points.SelectedIndex = Array.FindIndex(_filtered, m => m.Entity == entity);
        _updating = false;
    }

    public MapEntity? At(int index) => (uint)index < _filtered.Length ? _filtered[index].Entity : null;
}
