using Call_of_Duty_FastFile_Editor.GameDefinitions;
using Call_of_Duty_FastFile_Editor.IO;
using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;
using TypeId = FastFileLib.GameDefinitions.CoD5AssetTypePS3;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWWeaponBrowser : UserControl
{
    private sealed record Target(WaWXAnimModelSource Source, WaWAssetRange Asset,
        WaWModel? Model = null, WaWMaterialDetails? Material = null);

    private readonly List<WaWXAnimModelSource> _sources;
    private readonly IReadOnlyList<string> _recent;
    private readonly RecentFiles? _folders;
    private readonly Action<WaWXAnimModelSource> _remember;
    private readonly Action<WaWMaterialDetails, IWin32Window> _openMaterial;
    private readonly ComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
    private readonly ComboBox _slot = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 350, DropDownWidth = 530 };
    private readonly Panel _host = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(5) };
    private readonly Button _open = new() { AutoSize = true, Text = "Open asset" };
    private readonly Button _find = new() { AutoSize = true, Text = "Find in FastFiles" };
    private readonly Button _add = new() { AutoSize = true, Text = "Add file…" };
    private readonly Button _back = new() { AutoSize = true, Text = "Back" };
    private readonly Stack<Target> _history = new();
    private readonly Target _original;
    private readonly Dictionary<TypeId, WaWWeaponLink[]> _links = [];
    private Target _weapon;
    private CancellationTokenSource? _search;
    private WaWWeaponLink? Selected => _group.SelectedItem is Group group && _slot.SelectedIndex >= 0
        ? _links[group.Type][_slot.SelectedIndex] : null;

    private sealed record Group(TypeId Type, string Label)
    {
        public override string ToString() => Label;
    }

    public WaWWeaponBrowser(WaWAssetRange weapon, WaWXAnimModelSource current,
        IReadOnlyList<WaWXAnimModelSource> previous, IReadOnlyList<string> recent, RecentFiles? folders,
        Action<WaWXAnimModelSource> remember, Action<WaWMaterialDetails, IWin32Window> openMaterial)
    {
        _sources = previous.Where(s => s.Target == current.Target).Prepend(current).DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _recent = recent;
        _folders = folders;
        _remember = remember;
        _openMaterial = openMaterial;
        _original = _weapon = new(current, weapon);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        toolbar.Controls.AddRange([_back, _group, _slot, _open, _find, _add]);
        Controls.Add(_host);
        Controls.Add(_status);
        Controls.Add(toolbar);
        _group.SelectedIndexChanged += (_, _) => PopulateSlots();
        _slot.SelectedIndexChanged += (_, _) => Display();
        _back.Click += (_, _) => ShowWeapon(_history.Pop());
        _open.Click += (_, _) => OpenSelected();
        _find.Click += async (_, _) =>
        {
            if (_search != null) _search.Cancel();
            else await LoadSource(null);
        };
        _add.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = current.Filter };
            if (dialog.ShowDialog(this) == DialogResult.OK) await LoadSource(dialog.FileName);
        };
        Disposed += (_, _) => _search?.Cancel();
        ShowWeapon(_weapon);
    }

    public void SelectField(int offset)
    {
        _search?.Cancel();
        if (_weapon != _original)
        {
            _history.Clear();
            ShowWeapon(_original);
        }
        foreach (Group group in _group.Items)
        {
            int index = Array.FindIndex(_links[group.Type], link => link.HeaderOffset == offset);
            if (index < 0) continue;
            _group.SelectedItem = group;
            _slot.SelectedIndex = index;
            break;
        }
    }

    private void ShowWeapon(Target weapon)
    {
        _weapon = weapon;
        _back.Enabled = _history.Count > 0;
        _group.Items.Clear();
        _slot.Items.Clear();
        _links.Clear();
        var links = weapon.Asset.WeaponPreview!.Links().ToLookup(link => link.Type);
        foreach (var group in new Group[]
        {
            new(TypeId.xmodel, "Models & attachments"), new(TypeId.xanim, "Animations"),
            new(TypeId.weapon, "Linked weapons"), new(TypeId.material, "Materials"),
            new(TypeId.fx, "Effects"), new(TypeId.sound, "Sounds")
        })
        {
            if (!links.Contains(group.Type)) continue;
            _links[group.Type] = links[group.Type].ToArray();
            _group.Items.Add(group);
        }
        if (_group.Items.Count > 0) _group.SelectedIndex = 0;
        else Display();
    }

    private void PopulateSlots()
    {
        _slot.Items.Clear();
        if (_group.SelectedItem is not Group group) return;
        var links = _links[group.Type];
        foreach (var link in links)
            _slot.Items.Add($"{link.Slot}   ·   {link.Name}");
        _slot.SelectedIndex = Math.Max(0, Array.FindIndex(links, link => Resolve(link) != null));
    }

    private static Target? Match(WaWXAnimModelSource source, WaWWeaponLink link)
    {
        bool Named(string? name) => string.Equals(name, link.Name, StringComparison.OrdinalIgnoreCase);
        if (link.Type == TypeId.xmodel)
        {
            var model = source.Models.FirstOrDefault(m => Named(m.Name) && m.Asset.Surfaces.Count > 0);
            return model == null ? null : new(source, new WaWAssetRange { Name = model.Name }, model.Asset);
        }
        if (link.Type == TypeId.material && source.FindMaterial(link.Name) is { } material)
            return new(source, default, Material: material);
        foreach (var entry in source.Ranges)
        {
            bool matches = source.Target is Platform.PC or Platform.Wii
                ? link.Type == TypeId.fx && entry.Effect != null ||
                  link.Type == TypeId.weapon && entry.WeaponPreview != null ||
                  link.Type == TypeId.xanim && entry.Animation != null ||
                  link.Type == TypeId.sound && entry.Sound is { Aliases.Count: > 0 }
                : entry.MatchesType(link.Type);
            if (matches && Named(entry.Name) &&
                (link.Type != TypeId.material || entry.Material?.Details != null))
                return new(source, entry, Material: entry.Material?.Details);
        }
        return null;
    }

    private Target? Resolve(WaWWeaponLink link)
    {
        if (link.Material is { Name: { } name } local && !name.StartsWith(','))
            return new(_weapon.Source, default, Material: local);
        foreach (var source in _sources)
            if (Match(source, link) is { } target) return target;
        return null;
    }

    private void Display()
    {
        while (_host.Controls.Count > 0) _host.Controls[0].Dispose();
        _open.Visible = false;
        _find.Visible = false;
        _status.Text = $"Previewing {WaWWeaponDefinition.DisplayLabel(_weapon.Asset)}   ·   {Path.GetFileName(_weapon.Source.Path)}";
        if (Selected is not { } link)
        {
            Message("No named asset links in this definition.");
            return;
        }

        var target = Resolve(link);
        _find.Visible = target == null;
        if (target == null)
        {
            Message($"{link.Name}\n\nNo previewable definition in the loaded files. Try Find in FastFiles or Add file.");
            return;
        }

        _status.Text += $"     |     {link.Name}   ·   {Path.GetFileName(target.Source.Path)}";
        if (target.Model is { } model)
        {
            _host.Controls.Add(new WaWModelViewer(target.Asset, model, target.Source.Zone,
                (material, owner) => Material(target.Source, material, owner)) { Dock = DockStyle.Fill });
        }
        else if (target.Asset.Animation is { } animation)
        {
            var slider = new TrackBar
            {
                Dock = DockStyle.Bottom, AccessibleName = "Frame", TickStyle = TickStyle.None,
                Maximum = Math.Max(1, (int)animation.FrameCount), Enabled = animation.FrameCount > 0
            };
            var position = new Label { AutoSize = true, Dock = DockStyle.Bottom };
            void Frame() => position.Text = $"Frame {slider.Value} / {animation.FrameCount}   ·   {animation.FrameRate:0.##} fps";
            slider.ValueChanged += (_, _) => Frame();
            Frame();
            _host.Controls.Add(new WaWXAnimPlayback(link.Name, animation, target.Source, _sources.ToArray(),
                _recent, _remember, slider, _folders, _weapon.Asset.WeaponPreview) { Dock = DockStyle.Fill });
            _host.Controls.Add(slider);
            _host.Controls.Add(position);
        }
        else
        {
            _open.Visible = true;
            _open.Text = link.Type == TypeId.weapon ? "Preview weapon" : "Open asset";
            Message($"{link.Slot}\n{link.Name}\n\n{_open.Text} to inspect this reference.");
        }
    }

    private void Message(string text) => _host.Controls.Add(new Label
        { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });

    private void OpenSelected()
    {
        if (Selected is not { } link || Resolve(link) is not { } target) return;
        if (target.Asset.WeaponPreview != null)
        {
            _history.Push(_weapon);
            ShowWeapon(target);
            return;
        }
        var source = target.Source;
        if (target.Material != null)
        {
            Material(source, target.Material, this);
            return;
        }
        var sound = new WaWSoundPreviewSource(source.Zone, source.Path, source.Target);
        using Form? dialog = target.Asset.Sound != null ? new WaWSoundViewerForm(target.Asset, sound) :
            target.Asset.Effect != null ? new WaWEffectViewerForm(target.Asset, source.Ranges, sound) : null;
        dialog?.ShowDialog(this);
    }

    private void Material(WaWXAnimModelSource source, WaWMaterialDetails material, IWin32Window owner)
    {
        if (source == _sources[0])
        {
            _openMaterial(material, owner);
            return;
        }
        using var viewer = new WaWMaterialViewerForm(material, null, source.Zone, (details, window) =>
        {
            if (details.TechniqueSet is not { } set) return;
            var asset = CoD5GameDefinition.CreateTechSetAsset(source.Zone, set, null);
            using var tech = new TechSetViewerForm(asset, null, source.Zone, details);
            tech.ShowDialog(window);
        }, source.MaterialAssignments);
        viewer.ShowDialog(owner);
    }

    private async Task LoadSource(string? file)
    {
        using var search = new CancellationTokenSource();
        _search = search;
        _find.Text = "Stop search";
        _group.Enabled = _slot.Enabled = _back.Enabled = _add.Enabled = _open.Enabled = false;
        var selected = Selected;
        var folders = _folders?.Paths.ToArray() ?? [];
        try
        {
            string[] files = file != null ? [file] : await Task.Run(() =>
                WaWDependencyFiles.Find(_sources[0].Path, _recent, folders, search.Token), search.Token);
            foreach (var path in files)
            {
                search.Token.ThrowIfCancellationRequested();
                if (_sources.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                _status.Text = $"Checking {Path.GetFileName(path)}…";
                var (source, error) = await Task.Run(() => WaWXAnimModelSource.TryRead(path, _original.Source.Target), search.Token);
                search.Token.ThrowIfCancellationRequested();
                if (source == null)
                {
                    if (file != null) { _status.Text = error; return; }
                    continue;
                }
                if (file == null && (selected == null || Match(source, selected) == null)) continue;
                _sources.Add(source);
                _remember(source);
                Display();
                if (selected != null && Resolve(selected) == null)
                    _status.Text = $"Added {Path.GetFileName(path)}. {selected.Name} is still unresolved.";
                return;
            }
            _status.Text = file == null ? $"No definition found for {selected?.Name} in nearby or recent FastFiles." :
                "This file is already loaded.";
        }
        catch (OperationCanceledException) { if (!IsDisposed) _status.Text = "Search stopped."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!IsDisposed) _status.Text = ex.Message;
        }
        finally
        {
            _search = null;
            if (!IsDisposed)
            {
                _find.Text = "Find in FastFiles";
                _group.Enabled = _slot.Enabled = _add.Enabled = _open.Enabled = true;
                _back.Enabled = _history.Count > 0;
            }
        }
    }
}
