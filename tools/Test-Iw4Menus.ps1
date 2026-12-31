#requires -Version 7.6
# Run after a Release build. Only temporary copies are opened and edited.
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
function Read-Patch($fileName) {
    $file = [Call_of_Duty_FastFile_Editor.Models.FastFile]::new($fileName)
    [void][FastFileLib.FastFileProcessor]::Decompress($fileName,$file.ZoneFilePath)
    $file.LoadZone()
    $walk = [FastFileLib.Iw4.Iw4ZoneReader]::new($file.OpenedFastFileZone.Data).Read()
    if (!$walk.ReachedPayloadEnd) { throw "Incomplete walk in $fileName at $($walk.EndOffset) $($walk.Error)" }
    return $file
}
foreach ($inputFile in Get-Item -Path $Path) {
    $work = [IO.Directory]::CreateTempSubdirectory('Iw4Menus-')
    $form = [Call_of_Duty_FastFile_Editor.MainWindowForm]::new([Call_of_Duty_FastFile_Editor.Services.RawFileService]::new())
    $type = $form.GetType()
    $bitmap = [Drawing.Bitmap]::new(960,540)
    try {
        $copy = Join-Path $work.FullName $inputFile.Name
        Copy-Item -LiteralPath $inputFile.FullName -Destination $copy
        $file = Read-Patch $copy
        $zone = $file.OpenedFastFileZone
        $type.GetField('_openedFastFile',$flags).SetValue($form,$file)
        $records = [Call_of_Duty_FastFile_Editor.Services.AssetRecordProcessor]::ProcessAssetRecords($file,$zone.ZoneFileAssets.ZoneAssetRecords)
        Invoke-EditorMethod ApplyAssetRecords @($records)
        Invoke-EditorMethod PopulateMenuFiles
        $tree = Get-EditorField menuFilesTreeView
        $preview = Get-EditorField _menuPreview
        $grid = Get-EditorField _menuPropsGrid
        $selector = Get-EditorField _menuItemSelector
        $guides = Get-EditorField _menuLayoutGuides
        $layers = Get-EditorField _menuLayers
        $boxes = $preview.GetType().GetField('_hitBoxes',$flags)
        $mouseDown = $preview.GetType().GetMethod('OnMouseDown',$flags)
        $displayText = $preview.GetType().GetMethod('DisplayText',$flags)
        [void]$tree.Handle
        $task = Invoke-EditorMethod SearchMenuDependencies @($inputFile.DirectoryName)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!$task.IsCompleted) {
            if ($timer.Elapsed.TotalSeconds -gt 60) { throw 'Dependency refresh timed out' }
            [Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 10
        }
        $task.GetAwaiter().GetResult() | Out-Null
        $dependencies = Get-EditorField _menuDependencies
        $preview.Dock = 'None'
        $preview.Size = $bitmap.Size
        $menus = $items = $missing = $runtime = $references = 0
        $mainNode = $editNode = $null
        $nodes = foreach ($root in $tree.Nodes) { $root; foreach ($child in $root.Nodes) { $child } }
        foreach ($node in $nodes) {
            $tree.SelectedNode = $node
            $menu = $node.Tag
            if ($menu -isnot [Call_of_Duty_FastFile_Editor.Models.MenuDef]) { continue }
            $menus++
            if ($preview.Menu -ne $menu -or $menu.ItemCount -ne $menu.Items.Count) { throw "Selection or item count mismatch in $($node.FullPath)" }
            foreach ($mode in $true,$false) {
                $guides.Checked = $mode
                $preview.DrawToBitmap($bitmap,$preview.ClientRectangle)
            }
            # Runtime-only layers should be individually selectable without synthetic graphics.
            if ($menu.Name -in 'weaponbar_hd','weaponbar_sd','minimap_fullscreen') {
                $hitBoxes = $boxes.GetValue($preview)
                if ($menu.Name -eq 'minimap_fullscreen') {
                    if ($hitBoxes.Count -ne 15 -or @($hitBoxes | ForEach-Object { $_.Item2.Top } | Sort-Object -Unique).Count -ne 15) {
                        throw "Overlapping or missing minimap rows in $($node.FullPath)"
                    }
                    if ($menu.Items.Count -ne 15 -or $menu.Items[2].Window.OwnerDraw -ne 159 -or
                        $menu.Items[2].Window.BackgroundMaterial -ne ',compass_map_default' -or
                        $menu.Items[9].Window.BackgroundMaterial -ne ',compassping_player' -or
                        $menu.Items[10].Window.BackgroundMaterial -ne ',white' -or
                        $menu.Items[11].Window.BackgroundMaterial -ne ',ac130_overlay_grain' -or
                        $menu.Items[2].HasInferredContent) {
                        throw 'Missing minimap layers or material hints'
                    }
                }
                if ($hitBoxes.Count -eq 0) { throw "No selectable layers in $($menu.Name)" }
            }
            if ($menu.Name -like 'prestige_reset*') {
                # At 960x540 the 300x204 centered popup spans roughly x330..630, y168..372.
                # Text must stay inside the dialog even when its background is unresolved.
                for ($y = 194; $y -lt 330; $y += 2) {
                    for ($x = 640; $x -lt 880; $x += 2) {
                        if ($bitmap.GetPixel($x,$y).GetBrightness() -gt 0.7) {
                            throw "Popup text overflow in $($menu.Name)"
                        }
                    }
                }
            }
            if ($menu.Name -eq 'kickwarning') {
                # A narrow preview previously hid Yes beneath the PS3 select glyph.
                $small = [Drawing.Bitmap]::new(480,310)
                try {
                    $preview.Size = $small.Size
                    $preview.DrawToBitmap($small,$preview.ClientRectangle)
                    # The stored top is 64 virtual units above center. Action offsets are 24 and 44.
                    foreach ($top in 135,145) {
                        $visible = $false
                        for ($y = $top; $y -lt $top + 9; $y++) {
                            for ($x = 260; $x -lt 300; $x++) {
                                if ($small.GetPixel($x,$y).GetBrightness() -gt 0.6) { $visible = $true }
                            }
                        }
                        if (!$visible) { throw "Missing confirmation label near row $top" }
                    }
                } finally {
                    $preview.Size = $bitmap.Size
                    $small.Dispose()
                }
            }
            if ($menu.Items.Count) {
                $layers.Checked = $true
                $preview.DrawToBitmap($bitmap,$preview.ClientRectangle)
                $rows = $boxes.GetValue($preview)
                if (!$rows.Count) { throw "No layer rows in $($node.FullPath)" }
                $last = $rows[$rows.Count - 1]
                $click = [Windows.Forms.MouseEventArgs]::new('Left',1,$last.Item2.Left+3,$last.Item2.Top+3,0)
                $mouseDown.Invoke($preview,@($click))
                if ($preview.SelectedItem -ne $last.Item1 -or $selector.SelectedIndex -ne $menu.Items.IndexOf($last.Item1)+1) {
                    throw "Layer selection failed in $($node.FullPath)"
                }
                $selector.SelectedIndex = 0
                $layers.Checked = $false
            }
            foreach ($item in $menu.Items) {
                if ($item.Text -match '^@\w+$' -and $null -eq $dependencies.FindText($item.Text.Substring(1)) -and
                    $displayText.Invoke($preview,@($item.Text)) -cne $item.Text) {
                    throw "Missing localization key replaced in $($node.FullPath)"
                }
                $items++
                $selector.SelectedIndex = $menu.Items.IndexOf($item) + 1
                if ($preview.SelectedItem -ne $item -or !$grid.Rows.Count) { throw "Item selection failed in $($node.FullPath)" }
                if ($item.UnresolvedText) { $missing++ }
                if ($item.HasTextExpression -and !$item.Text) { $runtime++ }
                if ($item.HasInferredContent) { $references++ }
            }
            if ($menu.Items.Count) { $selector.SelectedIndex = 0 }
            if ($menu.SharedMenuPointer -and $menu.EditableValues.Count) { throw 'Shared preview is editable' }
            if ($menu.InferredSource -and $menu.EditableValues.Count) { throw 'Inferred preview is editable' }
            foreach ($value in $menu.EditableValues) {
                if ($value.Type -notin 'Rect','Color') { continue }
                for ($i = 0; $i -lt 4; $i++) {
                    $expected = [BitConverter]::GetBytes([single]$value.FloatValues[$i])
                    [Array]::Reverse($expected)
                    if ([BitConverter]::ToInt32($expected,0) -ne [BitConverter]::ToInt32($zone.Data,$value.Offset + 4*$i)) {
                        throw "Incorrect $($value.Name) offset in $($node.FullPath)"
                    }
                }
            }
            if ($menu.Name -eq 'menu_xboxlive_lobby' -and '@MENU_CREATE_A_CLASS_CAPS' -notin $menu.Items.Text) { throw 'Missing lobby button' }
            if ($menu.Name -eq 'leaveprivatepartywarning' -and '@MENU_YES' -notin $menu.Items.Text) { throw 'Missing confirmation prompt' }
            if ($menu.Name -eq 'ac130_hud_hd' -and @($menu.Items | Where-Object Text).Count -ne 10) { throw 'Missing AC-130 prompts' }
            if ($menu.Name -eq 'systemlink_popup' -and '@MENU_JOIN_GAME' -notin $menu.Items.Text) { throw 'Missing expression text' }
            if (!$editNode -and $menu.EditableValues.Count) { $editNode = $node }
            if ($menu.Name -eq 'main') { $mainNode = $node }
        }
        if (!$menus -or $menus -ne $records.MenuLists.Menus.Count) { throw 'Menu tree coverage mismatch' }
        if ($records.MenuLists.Name -contains 'ui_mp/main.menu') {
            $shared = @($records.MenuLists.Menus | Where-Object SharedMenuPointer)
            if ($references -ne 0 -or $shared.Count -ne 7 -or 'settings_map' -notin $shared.Name -or 'settings_bonus_map' -notin $shared.Name) {
                throw 'Missing shared menu definitions'
            }
            if ('menu_xboxlive_lobby' -notin $records.MenuLists.Menus.Name) { throw 'Lobby name was not recovered' }
            if ($missing -ne 0) { throw "$missing unresolved text references" }
            if (!$mainNode) { throw 'Missing multiplayer main menu' }
            $tree.SelectedNode = $mainNode
            $button = $mainNode.Tag.Items | Where-Object Text -eq '@PLATFORM_PLAY_ONLINE_CAPS'
            Invoke-EditorMethod ActivatePreviewMenuItem @($button.PSObject.BaseObject)
            if ($preview.Menu.Name -ne 'menu_xboxlive') { throw 'Play Online navigation failed' }
            Invoke-EditorMethod ReturnToPreviewMenu
            if ($preview.Menu.Name -ne 'main') { throw 'Back navigation failed' }
            $editNode = $mainNode
        }
        $tree.SelectedNode = $editNode
        $row = $grid.Rows | Where-Object { $_.Tag.Name -eq 'rect' }
        $original = $zone.Data.Clone()
        $before = $row.Tag.GetDisplayValue()
        $changedX = if ($row.Tag.FloatValues[0] -eq 8) { 9 } else { 8 }
        $changed = "$changedX " + ($before -split ' ',2)[1]
        foreach ($value in '10 bad 1 2','1 2 NaN 4','1 2 3 4 5',$changed,$before) {
            $row.Cells[1].Value = $value
            Invoke-EditorMethod MenuPropsGrid_CellEndEdit @($grid,[Windows.Forms.DataGridViewCellEventArgs]::new(1,$row.Index))
            if ($value -eq $changed) {
                if ($preview.Menu.Window.Rect.X -ne $changedX) { throw 'Preview did not refresh' }
                $edited = Join-Path $work.FullName 'edited.zone'
                $saved = Join-Path $work.FullName 'roundtrip.ff'
                [IO.File]::WriteAllBytes($edited,$zone.Data)
                [FastFileLib.FastFileSaveService]::Save($edited,$saved,[FastFileLib.GameVersion]::MW2,'PS3',$false,$copy)
                $reopened = Read-Patch $saved
                if (![Linq.Enumerable]::SequenceEqual[byte]($zone.Data,$reopened.OpenedFastFileZone.Data)) { throw 'Reopened bytes differ' }
            } elseif ($row.Tag.GetDisplayValue() -ne $before -or ![Linq.Enumerable]::SequenceEqual[byte]($original,$zone.Data)) {
                throw "Rejected or reversed edit changed data for $value"
            }
        }
        [pscustomobject]@{ File=$inputFile.Name; Menus=$menus; Items=$items; InferredItems=$references
            UnresolvedText=$missing; RuntimeText=$runtime; UnresolvedMenus=@($records.MenuLists.UnresolvedReferences | Where-Object {$_}).Count }
    } finally {
        $bitmap.Dispose()
        $form.Dispose()
        if ($work.Parent.FullName -eq [IO.DirectoryInfo]::new([IO.Path]::GetTempPath()).FullName.TrimEnd('\') -and
            $work.Name.StartsWith('Iw4Menus-')) {
            $work.Delete($true)
        }
    }
}
