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
        $world = $records.Iw4Worlds.Values | Select-Object -First 1
        $collision = $records.Iw4Collisions.Values | Select-Object -First 1
        $walking = $world.ReadWalkWorld($zone.Data, $collision, $records.Iw4Models)
        if (!$walking.AngledBrushCount -or !$walking.DecodedPropCount) { throw 'Missing brush or prop collision' }

        # Use a real cutout and a translucent material, with generated alpha pixels in nested folders.
        $sample = $world.ReadMesh($zone.Data, [NullString]::Value, $records.Iw4Models, $false, -1, $false, $false, $true)
        $examples = @{}
        foreach ($range in $sample.ColorRanges) {
            if (!$range.Material) { continue }
            $material = $range.Material.GetPreviewMaterial()
            if (!$material.ColorName -or $material.Name -match 'glass|water' -or
                $material.Technique -notmatch '_(b|t)0c0') { continue }
            $key = $Matches[1]
            if ($examples.ContainsKey($key)) { continue }
            $name = $material.ColorName.TrimStart(',')
            if ($name -notmatch '^[a-z0-9_#.-]+$') { continue }
            $examples[$key] = $range.FirstTriangle
            $images = $work.CreateSubdirectory('textures/images')
            $bitmap = [Drawing.Bitmap]::new(4,4)
            try {
                $bitmap.SetPixel(0,0,[Drawing.Color]::FromArgb(117,100,150,200))
                $bitmap.Save((Join-Path $images.FullName "$name.png"),[Drawing.Imaging.ImageFormat]::Png)
            } finally { $bitmap.Dispose() }
            if ($examples.Count -eq 2) { break }
        }
        if ($examples.Count -ne 2) { throw 'Missing texture test materials' }
        $sample = $null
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
        $landed = 0
        $hits = @{}
        foreach ($marker in $points.Items) {
            $eye = [Numerics.Vector3]::Zero
            if (!$walking.TryLand($marker.Position + [Numerics.Vector3]::UnitZ * 60, [ref]$eye)) { continue }
            $landed++
            foreach ($axis in [Numerics.Vector3]::UnitX,[Numerics.Vector3]::UnitY) {
                foreach ($direction in -1,1) {
                    $hit = $null
                    [void]$walking.Move($eye, $axis * ($direction * 160), [ref]$hit)
                    if ($hit.Source) { $hits[$hit.Source.Kind.ToString()]++ }
                }
            }
        }
        if (!$hits.XModel -or !$hits.PlayerClip -or !$hits.Brush) { throw 'Walk did not encounter expected blockers' }
        $group.SelectedItem = 'mp_dm_spawn'
        if (!$points.Items.Count -or $points.Items.Count -ge $total) { throw "Spawn filter failed for $inputFile" }
        $points.SelectedIndex = 0
        if ($points.SelectedItem.Entity.ClassName -ne 'mp_dm_spawn') { throw 'Incorrect marker' }
        $view = $scene.GetType().GetField('preview',$flags)
        $preview = $view.GetValue($scene)
        $mapping = $preview.GetType().GetField('_textures',$flags).GetValue($preview)
        foreach ($triangle in $examples.Values) {
            $image = $mapping.Triangles[$triangle]
            if (!$image -or $image.Width -ne 4 -or ($image.Sample([Numerics.Vector2]::Zero) -shr 24) -ne 117) {
                throw "Nested PNG lookup or alpha failed at triangle $triangle"
            }
        }
        if ($mapping.Environment.Triangles[$examples.t].AlphaTest -ne 'AtLeast128' -or
            $mapping.Layers.BlendTriangles -notcontains $examples.b -or
            $mapping.Layers.BlendTriangles -contains $examples.t) { throw 'Incorrect cutout or blend pass' }
        $mapping = $null
        $spawnOffset = $points.SelectedItem.Entity.SourceOffset
        $newPosition = $points.SelectedItem.Position + [Numerics.Vector3]::UnitX
        $preview.GetType().GetField('_moveEntity',$flags).GetValue($preview).Invoke($newPosition)
        if ($points.SelectedItem.Position -ne $newPosition) { throw 'Moved marker did not refresh' }
        $links = $items | Where-Object Text -eq 'Entity links'
        $links.Checked = $true
        $edgeCount = $list.Edges.Count
        if (!$edgeCount -or !$points.Items.Count) { throw 'Missing entity links' }
        $clip.Checked = $true
        $rows = $preview.Clips.GetType().GetField('_list',$flags).GetValue($preview.Clips)
        $only = $rows.Items.Count
        if ($spawn.Checked -or !$only -or !$scene.HasInspector) { throw 'Player clips did not open' }
        $rows.SelectedIndex = 0
        $filter = $preview.Clips.GetType().GetField('_filter',$flags).GetValue($preview.Clips)
        $filter.SelectedIndex = 1
        $all = $rows.Items.Count
        if ($all -le $only -or $filter.Items.Count -ne 5) { throw 'Incorrect clip filters' }
        $item = $rows.Items | Where-Object { $_.Brush.CanResize } | Select-Object -First 1
        $rows.SelectedItem = $item
        $original = $item.State
        $newBounds = [FastFileLib.WaWClipState]::new($false, $original.Minimum, ($original.Minimum + $original.Maximum) * 0.5)
        $preview.Clips.GetType().GetField('_change',$flags).GetValue($preview.Clips).Invoke($item, $newBounds)
        $mesh.SelectedIndex = 2
        $brush.Checked = $true
        $geometry.SelectedIndex = 0
        $preview = $view.GetValue($scene)
        if ($filter.IsDisposed -or $filter.SelectedIndex -ne 1 -or $rows.Items.Count -ne $all) { throw 'Player clip filter lost' }
        if (!$preview.Clips -or !$preview.HasBrushes -or [Math]::Abs($preview.CollisionLayer.Opacity - 0.35) -gt 0.001) {
            throw 'Overlay lost after changing geometry'
        }
        $geometry.SelectedItem = 'Complete map'
        $props = $items | Where-Object Text -eq 'Edit props'
        $props.Checked = $true
        $preview = $view.GetValue($scene)
        $pick = $preview.PropScene.Invoke()
        $world = $records.Iw4Worlds.Values | Select-Object -First 1
        $prop = $pick.Props | Where-Object { $world.Header.Placements[$_.ModelIndex].Collider } | Select-Object -First 1
        $preview.SelectProp($pick, $prop)
        $pose = $preview.Gizmo.Pose
        $newPose = [FastFileLib.WaWPropPose]::new($pose.Position + [Numerics.Vector3]::UnitY,
            $pose.Angles + [Numerics.Vector3]::UnitY, $pose.Scale * 1.01)
        $preview.Gizmo.GetType().GetField('Changed',$flags).GetValue($preview.Gizmo).Invoke($newPose)
        $preview.Gizmo.GetType().GetField('Committed',$flags).GetValue($preview.Gizmo).Invoke()
        $spawn.Checked = $true
        $points.SelectedIndex = 0
        $selected = $points.SelectedItem.Entity
        $open = $list.Controls | Where-Object Text -eq 'Open in Entities'
        $open.GetType().GetMethod('OnClick',$flags).Invoke($open,@([EventArgs]::Empty))
        if (![object]::ReferenceEquals((Get-EditorField _collisionEntityTreeView).SelectedNode.Tag, $selected)) {
            throw 'Entity browser selection did not match the spawn'
        }
        $changes = @(Invoke-EditorMethod PendingChanges)
        if ($changes.Count -ne 3) { throw "Unexpected change count $($changes.Count)" }
        # Exercise a reversible single-bit edit independently of the combined save.
        $emptyMoves = [Collections.Generic.Dictionary[int,string]]::new()
        $emptyPoses = [Collections.Generic.Dictionary[int,FastFileLib.WaWPropPose]]::new()
        $toggle = [Collections.Generic.Dictionary[int,FastFileLib.WaWClipState]]::new()
        $toggle[$item.Brush.Offset] = [FastFileLib.WaWClipState]::new(!$original.BlocksPlayers, $original.Minimum, $original.Maximum)
        $disabled = [FastFileLib.Iw4.Iw4MapEditor]::Prepare($zone.Data, $emptyMoves, $toggle, $emptyPoses)
        $toggle[$item.Brush.Offset] = $original
        $restored = [FastFileLib.Iw4.Iw4MapEditor]::Prepare($disabled, $emptyMoves, $toggle, $emptyPoses)
        if (![Linq.Enumerable]::SequenceEqual[byte]($zone.Data, $restored)) { throw 'Clip restore changed unrelated bytes' }
        $disabled = $restored = $null
        $result = Invoke-EditorMethod ApplyAllChangesToZone
        $output = Join-Path $work.FullName 'edited.ff'
        Invoke-EditorMethod SaveAppliedChanges @($result, $true, $output.ToString())
        $reopened = Read-Map $output
        $bytes = $reopened.OpenedFastFileZone.Data
        $check = [FastFileLib.Iw4.Iw4ZoneReader]::new($bytes).Read()
        $map = ($check.AssetList.Assets | Where-Object Type -eq ColMapMp).XAssetPtr.Result
        $updated = ($check.AssetList.Assets | Where-Object Type -eq GfxMap).XAssetPtr.Result.Header
        $saved = $map.ReadPlayerClips($bytes) | Where-Object Index -eq $item.Brush.Index
        $source = [Call_of_Duty_FastFile_Editor.Models.ClipMapParser]::ParseVerifiedMapEnts($bytes,$map.Entities)
        $moved = $source.Entities | Where-Object SourceOffset -eq $spawnOffset
        $position = [Numerics.Vector3]::Zero
        $placement = $updated.Placements[$prop.ModelIndex]
        if (!$saved -or $saved.Original.BlocksPlayers -or !$saved.CanResize -or
            [Numerics.Vector3]::Distance($saved.Original.Maximum,$newBounds.Maximum) -gt 0.01 -or
            !$moved.TryGetOrigin([ref]$position) -or $position -ne $newPosition -or
            $placement.Origin -ne $newPose.Position -or $placement.Collider.Origin -ne $newPose.Position -or
            $placement.Scale -ne $newPose.Scale -or [Math]::Abs($placement.Pose.Angles.Y - $newPose.Angles.Y) -gt 0.1) {
            throw "Edited map verification failed for $inputFile"
        }
        [pscustomobject]@{ File=$inputFile.Name; Spawns=$total; PlayerOnly=$only; AllClips=$all; EntityLinks=$edgeCount;
            Landed=$landed; PropHits=$hits.XModel; WalkProps=$walking.DecodedPropCount; AngledBrushes=$walking.AngledBrushCount; Reopened=$true }
    } finally {
        $form.Dispose()
        $work.Delete($true)
    }
}
