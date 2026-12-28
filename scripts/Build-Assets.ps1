# Shared by both compilers and package builders. The build root may itself be
# staged under .work. Prune matching members *below* each input, before descent.
function Get-BridgeBuildItems {
    param([Parameter(Mandatory=$true)][string]$Root, [switch]$Code, [switch]$RequireClean)
    $folder = Get-Item -LiteralPath $Root -Force -ErrorAction Stop
    if (-not $folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Invalid or linked build directory: $Root"
    }
    foreach ($item in Get-ChildItem -LiteralPath $folder.FullName -Force -ErrorAction Stop) {
        if ($item.Name -eq '.work') {
            if ($RequireClean) { throw "Package contains a reserved .work entry: $($item.FullName)" }
            continue
        }
        if ($Code -and $item.Name -in @('bin','obj')) { continue }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing linked build input: $($item.FullName)"
        }
        if ($item.PSIsContainer) {
            if (-not $Code) { $item }
            Get-BridgeBuildItems -Root $item.FullName -Code:$Code -RequireClean:$RequireClean
        } elseif (-not $Code -or $item.Extension -eq '.cs') {
            $item
        }
    }
}

function Copy-BridgeAssetTree {
    param([Parameter(Mandatory=$true)][string]$Source, [Parameter(Mandatory=$true)][string]$Destination)
    $prefix = (Get-Item -LiteralPath $Source -Force -ErrorAction Stop).FullName.TrimEnd('\') + '\'
    $target = [IO.Path]::GetFullPath($Destination)
    if (($target.TrimEnd('\') + '\').StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Build destination cannot overlap source: $target"
    }
    [void][IO.Directory]::CreateDirectory($target)
    if ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing linked build destination: $target"
    }
    foreach ($item in Get-BridgeBuildItems -Root $Source) {
        $path = Join-Path $target $item.FullName.Substring($prefix.Length)
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing linked build destination: $path"
        }
        if ($item.PSIsContainer) { [void][IO.Directory]::CreateDirectory($path) }
        else { Copy-Item -LiteralPath $item.FullName -Destination $path -Force -ErrorAction Stop }
    }
}

function Assert-BridgePayload {
    param([Parameter(Mandatory=$true)][string]$Root)
    Get-BridgeBuildItems -Root $Root -RequireClean | Out-Null
}

function Assert-BridgeArchiveEntries {
    param([Parameter(Mandatory=$true)][string[]]$Names)
    if ($Names -match '(^|[\\/])\.work([\\/]|$)') { throw 'Portable ZIP contains a reserved .work entry.' }
}
