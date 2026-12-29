using FastFileLib;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Reports the last rejected step in the map editor.</summary>
internal sealed class WalkInspector : ToolStripSplitButton
{
    private readonly CollisionPreview _view;
    private readonly Func<WaWWalkSource, bool> _select;
    private bool _unavailable;

    public WalkInspector(CollisionPreview view, bool editableModels, Func<WaWWalkSource, bool> select)
    {
        _view = view;
        _select = select;
        AccessibleName = "Inspect collision";
        Available = false;
        ButtonClick += (_, _) => Inspect();
        DropDownOpening += (_, _) =>
        {
            view.SuspendCamera();
            while (DropDownItems.Count > 0) DropDownItems[0].Dispose();
            if (view.FirstPerson?.Hit is not { } hit) return;
            void Detail(string text) => DropDownItems.Add(new ToolStripLabel(text) { Alignment = ToolStripItemAlignment.Left });
            if (hit.Source is not { } source)
            {
                Detail("No walkable ground within step range.");
                Detail("Switch to Fly to cross this gap.");
                return;
            }
            Detail(hit.Reason == WaWWalkStop.SteepSlope ? "Slope too steep" : "Blocked movement");
            Detail(Title(source));
            if (!string.IsNullOrEmpty(source.Name)) Detail(source.Name);
            if (source.Offset >= 0) Detail($"Zone offset 0x{source.Offset:X}");
            if (hit.Bounds is { } box)
            {
                Detail($"Minimum   {box.Minimum:F1}");
                Detail($"Maximum   {box.Maximum:F1}");
            }
            if (hit.Triangle is { } t)
            {
                Detail($"Contents 0x{t.Contents:X8}");
                Detail($"A   {t.A:F1}");
                Detail($"B   {t.B:F1}");
                Detail($"C   {t.C:F1}");
            }
            if (source.Kind == WaWWalkKind.XModel && !editableModels)
                Detail("Read-only model collision");
            else if (_unavailable)
                Detail("The matching editor is unavailable for this map.");
            else if (source.Kind is WaWWalkKind.XModel or WaWWalkKind.PlayerClip)
            {
                DropDownItems.Add(new ToolStripSeparator());
                DropDownItems.Add(source.Kind == WaWWalkKind.XModel ? "Select XModel" : "Select player clip",
                    null, (_, _) => Inspect());
            }
            else Detail(source.Kind == WaWWalkKind.Brush ? "Read-only world brush" : "Read-only terrain triangle");
        };
        view.FirstPersonChanged += RefreshHit;
        view.WalkHitChanged += RefreshHit;
        view.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.I || view.FirstPerson?.Hit == null || view.Gizmo.Dragging || view.Clips?.Dragging == true) return;
            e.SuppressKeyPress = true;
            Inspect();
        };
    }

    private static string Title(WaWWalkSource source) => source.Kind switch
    {
        WaWWalkKind.PlayerClip => $"Player clip #{source.Index}",
        WaWWalkKind.Brush => $"World brush #{source.Index}",
        WaWWalkKind.XModel => $"XModel #{source.Index}",
        _ => $"Terrain triangle #{source.Index}"
    };

    private void RefreshHit()
    {
        var hit = _view.FirstPerson?.Hit;
        _unavailable = false;
        Available = hit.HasValue;
        if (hit?.Source is { } source)
        {
            Text = $"Inspect {Title(source)} (I)";
            ToolTipText = string.IsNullOrEmpty(source.Name) ? Title(source) : $"{Title(source)} · {source.Name}";
        }
        else if (hit.HasValue)
        {
            Text = "No ground (I)";
            ToolTipText = "Drop exceeds step height. Switch to Fly to cross.";
        }
        _view.Invalidate();
    }

    private void Inspect()
    {
        if (_view.FirstPerson is not { Hit: { } hit } camera) return;
        _view.SuspendCamera();
        if (hit.Source is { Kind: WaWWalkKind.XModel or WaWWalkKind.PlayerClip } source)
        {
            if (_select(source))
            {
                camera.ClearHit();
                return;
            }
            _unavailable = true;
        }
        ShowDropDown();
    }
}
