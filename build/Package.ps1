[CmdletBinding()]
param(
    [string] $SboxEngineDir = $env:FACEPUNCH_ENGINE
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SboxEngineDir)) {
    throw 'Set FACEPUNCH_ENGINE or pass -SboxEngineDir with the s&box installation folder.'
}
$engine = (Resolve-Path -LiteralPath $SboxEngineDir).Path
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Sandbox.Mounting.GtaV.csproj'
$artifacts = Join-Path $root 'artifacts'
$work = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
$output = Join-Path $work 'gtav'
$zip = Join-Path $artifacts 'gtav-mount.zip'
$null = New-Item -ItemType Directory -Path $work -Force
try {
    dotnet build $project -c Release "-p:SboxEngineDir=$engine" "-p:GtaVMountOutputPath=$output" -p:GtaVStockEngine=true -p:GtaVInEngine=false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Mount build failed.' }

    $files = @(
        'gtav/Sandbox.Mounting.GtaV.dll'
        'gtav/licenses/Facepunch-MIT.md'
        'gtav/licenses/ThirdPartyNotices.txt'
        '_libraries/NLayer/NLayer.dll'
    )
    $shaders = Join-Path $root 'Assets/shaders'
    $sources = @(Get-ChildItem -LiteralPath $shaders -File -Filter '*.shader')
    if (!$sources.Count) { throw 'Missing shader sources.' }
    foreach ($source in $sources) {
        $files += "gtav/Assets/shaders/$($source.Name)"
        $files += "gtav/Assets/shaders/$($source.Name)_c"
    }
    foreach ($include in Get-ChildItem -LiteralPath $shaders -File -Filter '*.hlsl') {
        $files += "gtav/Assets/shaders/$($include.Name)"
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $tempZip = Join-Path $work 'gtav-mount.zip'
    $archive = [IO.Compression.ZipFile]::Open($tempZip, 'Create')
    try {
        foreach ($name in $files) {
            $file = Get-Item -LiteralPath (Join-Path $work $name)
            if (!$file.Length) { throw "Empty file $name" }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name)
        }
    } finally {
        $archive.Dispose()
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($tempZip)
    try {
        if (Compare-Object $files $archive.Entries.FullName -CaseSensitive) { throw 'Unexpected ZIP contents.' }
        foreach ($entry in $archive.Entries) {
            $stream = $entry.Open()
            try {
                $expected = Get-FileHash -LiteralPath (Join-Path $work $entry.FullName)
                if ((Get-FileHash -InputStream $stream).Hash -ne $expected.Hash) {
                    throw "Checksum mismatch for $($entry.FullName)"
                }
            } finally {
                $stream.Dispose()
            }
        }
    } finally {
        $archive.Dispose()
    }
    Move-Item -LiteralPath $tempZip -Destination $zip -Force
    $hash = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$hash  gtav-mount.zip`n", [Text.Encoding]::ASCII)
    Write-Output "Verified $($files.Count) files in $zip"
} finally {
    if ((Split-Path -Parent (Resolve-Path -LiteralPath $work).Path) -eq $artifacts) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
