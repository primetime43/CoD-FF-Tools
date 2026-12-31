#requires -Version 7.6
# Run after a Release build. Only temporary copies are opened.
param([Parameter(Mandatory)][string[]]$Path)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$bin = Resolve-Path "$PSScriptRoot/../Call of Duty FastFile Editor/bin/Release/net10.0-windows"
foreach ($assembly in 'FastFileLib','Call of Duty FastFile Editor') {
    [void][Reflection.Assembly]::LoadFrom("$bin/$assembly.dll")
}
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
function Get-EditorField($name) { $type.GetField($name, $flags).GetValue($form) }
function Invoke-EditorMethod($name, [object[]]$arguments = @()) {
    $type.GetMethod($name, $flags).Invoke($form, $arguments)
}
function Read-Map($fileName) {
    $file = [Call_of_Duty_FastFile_Editor.Models.FastFile]::new($fileName)
    [void][FastFileLib.FastFileProcessor]::Decompress($fileName,$file.ZoneFilePath)
    $file.LoadZone()
    $walk = [FastFileLib.Iw4.Iw4ZoneReader]::new($file.OpenedFastFileZone.Data).Read()
    if (!$walk.ReachedPayloadEnd) { throw "Incomplete walk in $fileName at $($walk.EndOffset) $($walk.Error)" }
    return $file
}
foreach ($inputFile in Get-Item -Path $Path) {
    $work = [IO.Directory]::CreateTempSubdirectory('Iw4MapEditor-')
    $form = [Call_of_Duty_FastFile_Editor.MainWindowForm]::new([Call_of_Duty_FastFile_Editor.Services.RawFileService]::new())
    $type = $form.GetType()
    try {
        $copy = Join-Path $work.FullName $inputFile.Name
        Copy-Item -LiteralPath $inputFile.FullName -Destination $copy
        $file = Read-Map $copy
        $zone = $file.OpenedFastFileZone
        $type.GetField('_openedFastFile',$flags).SetValue($form,$file)
        $records = [Call_of_Duty_FastFile_Editor.Services.AssetRecordProcessor]::ProcessAssetRecords($file,$zone.ZoneFileAssets.ZoneAssetRecords)
        Invoke-EditorMethod ApplyAssetRecords @($records)
        Invoke-EditorMethod PrepareMapTabs
        $page = Get-EditorField _renderedMapPage
        (Get-EditorField _activateMapTab).Invoke($page)
        $scene = $page.Controls[0]
        if ($scene.GetType().Name -ne 'Iw4WorldViewer') { throw "No map preview for $inputFile" }
        $items = ($scene.Controls | Where-Object { $_ -is [Windows.Forms.ToolStrip] }).Items
        $clip = $items | Where-Object Text -eq 'Player clips'
        $spawn = $items | Where-Object Text -eq 'Spawns'
        $mesh = $items | Where-Object AccessibleName -eq 'Collision overlay'
        $geometry = $items | Where-Object AccessibleName -eq 'Geometry'
        $brush = $items | Where-Object Text -eq 'Brush bounds'
        $list = $scene.Inspectors.Controls | Where-Object { $_.GetType().Name -eq 'MapMarkerInspector' }
        $spawn.Checked = $true
        $group = $list.Controls | Where-Object AccessibleName -eq 'Entity class'
        $points = $list.Controls | Where-Object AccessibleName -eq 'Map markers'
        $total = $points.Items.Count
        $group.SelectedItem = 'mp_dm_spawn'
        if (!$points.Items.Count -or $points.Items.Count -ge $total) { throw "Spawn filter failed for $inputFile" }
        $points.SelectedIndex = 0
        if ($points.SelectedItem.Entity.ClassName -ne 'mp_dm_spawn') { throw 'Incorrect marker' }
        $clip.Checked = $true
        $view = $scene.GetType().GetField('preview',$flags)
        $preview = $view.GetValue($scene)
        $rows = $preview.Clips.GetType().GetField('_list',$flags).GetValue($preview.Clips)
        $only = $rows.Items.Count
        if ($spawn.Checked -or !$only -or !$scene.HasInspector) { throw 'Player clips did not open' }
        $rows.SelectedIndex = 0
        $filter = $preview.Clips.GetType().GetField('_filter',$flags).GetValue($preview.Clips)
        $filter.SelectedIndex = 1
        $all = $rows.Items.Count
        if ($all -le $only -or $filter.Items.Count -ne 2) { throw 'Incorrect read-only clip filters' }
        $mesh.SelectedIndex = 2
        $brush.Checked = $true
        $geometry.SelectedIndex = 0
        $preview = $view.GetValue($scene)
        if ($filter.IsDisposed -or $filter.SelectedIndex -ne 1 -or $rows.Items.Count -ne $all) { throw 'Player clip filter lost' }
        if (!$preview.Clips -or !$preview.HasBrushes -or [Math]::Abs($preview.CollisionLayer.Opacity - 0.35) -gt 0.001) {
            throw 'Overlay lost after changing geometry'
        }
        $spawn.Checked = $true
        $points.SelectedIndex = 0
        $selected = $points.SelectedItem.Entity
        $open = $list.Controls | Where-Object Text -eq 'Open in Entities'
        $open.GetType().GetMethod('OnClick',$flags).Invoke($open,@([EventArgs]::Empty))
        if (![object]::ReferenceEquals((Get-EditorField _collisionEntityTreeView).SelectedNode.Tag, $selected)) {
            throw 'Entity browser selection did not match the spawn'
        }
        [pscustomobject]@{ File=$inputFile.Name; Spawns=$total; PlayerOnly=$only; AllClips=$all }
    } finally {
        $form.Dispose()
        $work.Delete($true)
    }
}
