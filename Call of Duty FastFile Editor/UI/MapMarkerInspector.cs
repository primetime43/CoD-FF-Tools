using Call_of_Duty_FastFile_Editor.Models;
using System.Numerics;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class MapMarkerInspector : UserControl
{
    private sealed record Marker(MapEntity Entity, Vector3 Position)
    {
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
    private bool _spawns;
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

    public MapMarkerInspector(IEnumerable<MapEntity> entities)
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(6);
        _all = entities.Where(e => e.TryGetOrigin(out _)).Select(e =>
        {
            e.TryGetOrigin(out var point);
            return new Marker(e, point);
        }).ToArray();
        var open = new Button { Text = "Open in Entities", Dock = DockStyle.Bottom, AutoSize = true, Enabled = false };
        Controls.AddRange([_points, _details, open, _count, _group]);
        _group.SelectedIndexChanged += (_, _) => { if (!_updating) RefreshMarkers(); };
        _points.SelectedIndexChanged += (_, _) =>
        {
            var marker = _points.SelectedItem as Marker;
            open.Enabled = marker != null;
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

    public void SetMode(bool spawns)
    {
        _spawns = spawns;
        _updating = true;
        _group.Items.Clear();
        _group.Items.Add(spawns ? "All spawns" : "All entities");
        foreach (var name in Candidates().Select(m => m.Entity.ClassName)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            _group.Items.Add(name);
        _group.SelectedIndex = 0;
        _updating = false;
        RefreshMarkers();
    }

    private IEnumerable<Marker> Candidates() => _all.Where(m => !_spawns || IsSpawn(m.Entity));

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
