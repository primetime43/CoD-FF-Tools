#requires -Version 7.6
# Read-only regression checks for the sampled PS3 multiplayer maps after a Release build.
param([Parameter(Mandatory)][string[]]$Path)
$ErrorActionPreference = 'Stop'
$library = Resolve-Path "$PSScriptRoot/../FastFileCLI/bin/Release/net10.0/FastFileLib.dll"
[void][Reflection.Assembly]::LoadFrom($library)

foreach ($file in Get-Item -Path $Path) {
    $temp = [IO.Path]::GetTempFileName()
    try {
        [void][FastFileLib.FastFileProcessor]::Decompress($file.FullName, $temp)
        $data = [IO.File]::ReadAllBytes($temp)
    } finally {
        [IO.File]::Delete($temp)
    }
    $walk = [FastFileLib.Iw4.Iw4ZoneReader]::new($data).Read()
    if (!$walk.ReachedPayloadEnd -or $walk.Allocations.ReplayedLargeBytes -ne $walk.Header.BlockSize[4]) {
        throw "Incomplete file or LARGE walk in $file at $($walk.EndOffset) $($walk.Error)"
    }
    $pool = $walk.AssetList.Assets
    foreach ($slot in $pool) {
        if ($slot.Type -in 'GfxMap','XModel','Techset','Material' -and $slot.MissingFields.Count) {
            throw "$file unresolved $($slot.Type) field at $($slot.MissingFields[0].Offset)"
        }
    }
    $world = ($pool | Where-Object Type -eq GfxMap).XAssetPtr.Result.Header
    if (!$world -or $world.Surfaces.Count -ne $world.SurfaceCount -or
        $world.Placements.Count -ne $world.StaticModelCount -or
        ($world.Surfaces | Where-Object { !$_.Material.Result }) -or
        ($world.Placements | Where-Object { !$_.Model.Result })) {
        throw "Incomplete graphics world in $file"
    }
    $surfaces = @($walk.Models.Lods.Surfaces | Where-Object { $_ } | Sort-Object Offset -Unique)
    if (!$surfaces.Count -or ($surfaces | Where-Object {
        !$_.HasGeometry -or $_.UsesInferredGeometry -or $_.AttributeDataOffset -lt 0
    })) { throw "Incomplete surface streams in $file" }

    # Change one byte of a known packed position address in memory. The
    # serialized extent still matches, but this field must become unresolved.
    $shared = $surfaces | Where-Object SharedVertexOffset -ge 0 | Select-Object -First 1
    if ($shared) {
        $field = $shared.Offset + 24
        $data[$field + 3] = $data[$field + 3] -bxor 1
        $bad = [FastFileLib.Iw4.Iw4ZoneReader]::new($data).Read()
        if (!$bad.ReachedPayloadEnd -or $field -notin $bad.AssetList.Assets.MissingFields.Offset) {
            throw "Damaged shared position pointer was not reported at $field in $file"
        }
    }
    [pscustomobject]@{
        File = $file.Name
        WorldSurfaces = $world.SurfaceCount
        Placements = $world.StaticModelCount
        ModelSurfaces = $surfaces.Count
        SharedBuffers = $walk.Allocations.ResolvedLargeBuffers
        CheckedBadPointer = [bool]$shared
    }
}
