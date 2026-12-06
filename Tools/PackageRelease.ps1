<#
.SYNOPSIS
    Packages Mono and/or IL2CPP Release builds of Improved Character Creation into Nexus/GitHub release .zip archives.

.EXAMPLE
    .\Tools\PackageRelease.ps1 -Version b0.8.1
    .\Tools\PackageRelease.ps1 -Version b0.8.1 -Variant IL2CPP -OutputDir dist
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidateSet('Both', 'Mono', 'IL2CPP')]
    [string]$Variant = 'Both',
    [string]$OutputDir = '',
    [string]$MonoDll = '',
    [string]$Il2CppDll = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Version)) {
    $csprojPath = Join-Path $repoRoot 'src\RacemenuAvalon\RacemenuAvalon.csproj'
    [xml]$csproj = Get-Content -LiteralPath $csprojPath -Raw
    $infoVer = ($csproj.Project.PropertyGroup | ForEach-Object { $_.InformationalVersion } | Where-Object { $_ } | Select-Object -First 1)
    $numVer  = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    $Version = if ($infoVer) { $infoVer.Trim() } elseif ($numVer) { $numVer.Trim() } else { 'dev' }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'Release'
} elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $repoRoot $OutputDir
}

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

if ([string]::IsNullOrWhiteSpace($MonoDll)) {
    $MonoDll = Join-Path $repoRoot 'src\RacemenuAvalon\bin\Release\RacemenuAvalon.dll'
}
if ([string]::IsNullOrWhiteSpace($Il2CppDll)) {
    $Il2CppDll = Join-Path $repoRoot 'src\RacemenuAvalon.IL2CPP\bin\Release\RacemenuAvalon.dll'
}

$prefix = 'BepInEx/plugins/RacemenuAvalon'
$emptyDirs = @(
    "$prefix/Assets/Hairs/",
    "$prefix/Assets/Beards/",
    "$prefix/Assets/Eyes/",
    "$prefix/Assets/Eyebrows/",
    "$prefix/Assets/FaceTattoos/",
    "$prefix/Assets/BodyTattoos/",
    "$prefix/Assets/FaceSkins/",
    "$prefix/Assets/BodySkins/",
    "$prefix/Assets/Overlays/Face/",
    "$prefix/Assets/Overlays/Body/",
    "$prefix/Packs/",
    "$prefix/Presets/",
    "$prefix/Sculpts/",
    "$prefix/CoSaves/"
)

$sharedFiles = @(
    @{ Src = (Join-Path $repoRoot 'README.md'); Entry = "$prefix/README.md" },
    @{ Src = (Join-Path $repoRoot 'MODDER_GUIDE.md'); Entry = "$prefix/MODDER_GUIDE.md" },
    @{ Src = (Join-Path $repoRoot 'Tools\PackCreator.ps1'); Entry = "$prefix/Tools/PackCreator.ps1" },
    @{ Src = (Join-Path $repoRoot 'Tools\RaceMenuPackCreator.cmd'); Entry = "$prefix/Tools/RaceMenuPackCreator.cmd" }
)

foreach ($f in $sharedFiles) {
    if (-not (Test-Path -LiteralPath $f.Src)) {
        throw "Required release file missing: $($f.Src)"
    }
}

$targets = @()
if ($Variant -eq 'Both' -or $Variant -eq 'Mono') {
    $targets += @{
        Name = 'Mono'
        Dll  = $MonoDll
        Zip  = (Join-Path $OutputDir "Improved-Character-Creation-$Version-Mono.zip")
    }
}
if ($Variant -eq 'Both' -or $Variant -eq 'IL2CPP') {
    $targets += @{
        Name = 'IL2CPP'
        Dll  = $Il2CppDll
        Zip  = (Join-Path $OutputDir "Improved-Character-Creation-$Version-IL2CPP.zip")
    }
}

$checksumLines = @()

foreach ($t in $targets) {
    if (-not (Test-Path -LiteralPath $t.Dll)) {
        throw "Built $($t.Name) DLL not found: $($t.Dll)"
    }
    if (Test-Path -LiteralPath $t.Zip) {
        Remove-Item -LiteralPath $t.Zip -Force
    }

    $zip = [System.IO.Compression.ZipFile]::Open($t.Zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $t.Dll, "$prefix/RacemenuAvalon.dll", [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null

        foreach ($f in $sharedFiles) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $f.Src, $f.Entry, [System.IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }

        foreach ($d in $emptyDirs) {
            $zip.CreateEntry($d) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }

    $fi = Get-Item -LiteralPath $t.Zip
    $hash = (Get-FileHash -LiteralPath $t.Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines += "$hash  $($fi.Name)"
    Write-Host "Packaged $($fi.Name) ($([math]::Round($fi.Length / 1KB, 1)) KB, SHA256: $hash)"
}

$checksumPath = Join-Path $OutputDir "Improved-Character-Creation-$Version-SHA256.txt"
Set-Content -LiteralPath $checksumPath -Value $checksumLines -Encoding UTF8
Write-Host "Wrote checksums: $checksumPath"
