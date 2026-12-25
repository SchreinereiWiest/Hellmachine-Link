#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $Version = '0.6.0',

    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = 'win-x64'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifacts = Join-Path $root 'artifacts'
$archive = Join-Path $artifacts "Hellmachine-Link-$Version-$Runtime.zip"
if (Test-Path -LiteralPath $archive) {
    throw "Paket existiert bereits. Bitte eine neue Version angeben."
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) "hellmachine-publish-$([guid]::NewGuid().ToString('N'))"
$source = Join-Path $work 'source'
$bundle = Join-Path $work 'bundle'
New-Item -ItemType Directory -Path $source, $bundle -Force | Out-Null

try {
    Copy-Item -LiteralPath (Join-Path $root 'global.json'), (Join-Path $root 'Directory.Build.props') -Destination $source
    foreach ($project in Get-ChildItem -LiteralPath (Join-Path $root 'src') -Directory) {
        $destination = Join-Path $source "src/$($project.Name)"
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        Get-ChildItem -LiteralPath $project.FullName -Force |
            Where-Object { $_.Name -notin @('bin', 'obj') } |
            Copy-Item -Destination $destination -Recurse -Force
    }

    Push-Location $source
    try {
        foreach ($component in 'Agent', 'Desktop') {
            $project = "src/Hellmachine.Link.$component/Hellmachine.Link.$component.csproj"
            dotnet publish $project -c Release -r $Runtime --self-contained true `
                -p:Version=$Version -o (Join-Path $bundle $component)
            if ($LASTEXITCODE -ne 0) {
                throw "Publish fuer $component fehlgeschlagen."
            }
        }
    }
    finally {
        Pop-Location
    }

    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Setup.ps1'),
        (Join-Path $PSScriptRoot 'INSTALL.md'), (Join-Path $PSScriptRoot 'HARNESS-DRAFT.md'),
        (Join-Path $root 'examples') -Destination $bundle -Recurse
    Set-Content -LiteralPath (Join-Path $bundle 'version.txt') -Value $Version -Encoding ascii
    New-Item -ItemType Directory -Path $artifacts -Force | Out-Null

    $temporaryArchive = Join-Path $work 'package.zip'
    [System.IO.Compression.ZipFile]::CreateFromDirectory($bundle, $temporaryArchive)
    Move-Item -LiteralPath $temporaryArchive -Destination $archive
    $checksum = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$archive.sha256" -Value "$checksum  $([IO.Path]::GetFileName($archive))" -Encoding ascii
    Write-Output $archive
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
