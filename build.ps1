# SPDX-License-Identifier: LicenseRef-MITNC-1.1
# Build on Windows x64. The default uses one pinned official sing-box archive.
[CmdletBinding()]
param(
    [string]$EngineFile,
    [string]$Destination = (Join-Path $PSScriptRoot 'dist'),
    [string]$Intermediate = (Join-Path $PSScriptRoot 'build')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$src = Join-Path $PSScriptRoot 'src'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not [Environment]::Is64BitOperatingSystem -or !(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'Use Windows x64 with .NET Framework 4.8 and the Framework64 C# compiler.'
}
$version = '1.14.11'
$archiveDigest = '8cccfc8e6c8f1fe5c52095f62140b86c0b507a94b94010db4281b7dec7c27405'
$engineDigest = '221a7ecb4e3caa723f77976ed4e085d625f54d776d1425492aeef4a90cb814d6'
$stem = "sing-box-$version-windows-amd64"
$url = "https://github.com/SagerNet/sing-box/releases/download/v$version/$stem.zip"

foreach ($dir in $Destination,$Intermediate) {
    if (!(Test-Path -LiteralPath $dir -PathType Container)) { [void](New-Item -ItemType Directory -Path $dir) }
    if ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $dir" }
}
$Destination = (Resolve-Path -LiteralPath $Destination).ProviderPath
$Intermediate = (Resolve-Path -LiteralPath $Intermediate).ProviderPath
$payload = Join-Path $Intermediate 'network-engine.gz'
$dest = Join-Path $Destination 'SSH-Switcher.exe'

function Compress-OfficialEngine([IO.Stream]$InputStream) {
    $output = [IO.File]::Open($payload,[IO.FileMode]::Create,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $gzip = [IO.Compression.GZipStream]::new($output,[IO.Compression.CompressionLevel]::Optimal,$true)
        try { $InputStream.CopyTo($gzip) } finally { $gzip.Dispose() }
    } finally { $output.Dispose() }
}

if ($EngineFile) {
    $local = (Resolve-Path -LiteralPath $EngineFile).ProviderPath
    if ((Get-FileHash -LiteralPath $local -Algorithm SHA256).Hash -ne $engineDigest) { throw 'Unexpected sing-box.exe SHA-256' }
    $inputFile = [IO.File]::OpenRead($local)
    try { Compress-OfficialEngine $inputFile } finally { $inputFile.Dispose() }
} else {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = Join-Path $Intermediate "$stem.zip"
    if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
        Write-Host "Downloading $url"
        $download = Join-Path $Intermediate "$stem.download"
        Invoke-WebRequest -Uri $url -OutFile $download -UseBasicParsing -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $archiveDigest) {
            throw 'Downloaded sing-box archive did not match the pinned SHA-256.'
        }
        [IO.File]::Move($download,$archive)
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $archiveDigest) {
        throw "Bad cache SHA-256. Check the archive at $archive or use -EngineFile."
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $file = $zip.GetEntry("$stem/sing-box.exe")
        if (!$file) { throw 'Missing sing-box.exe in the release archive.' }
        $stream = $file.Open()
        try { Compress-OfficialEngine $stream } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
}

$compressed = [IO.File]::OpenRead($payload)
try {
    $unpacked = [IO.Compression.GZipStream]::new($compressed,[IO.Compression.CompressionMode]::Decompress)
    try {
        if ((Get-FileHash -InputStream $unpacked -Algorithm SHA256).Hash -ne $engineDigest) {
            throw 'Embedded sing-box payload did not match the pinned SHA-256.'
        }
    } finally { $unpacked.Dispose() }
} finally { $compressed.Dispose() }

$compilerArgs = @(
    '/nologo','/target:winexe','/platform:x64','/codepage:65001','/optimize+','/warn:4',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    "/win32icon:$src\Switcher.ico","/resource:$src\Switcher.ico,SSH-Switcher.ico",
    "/resource:$src\route.json.in,route.json","/resource:$payload,network-engine.gz",
    "/resource:$PSScriptRoot\third-party\sing-box-LICENSE.txt,sing-box-LICENSE.txt",
    "/resource:$PSScriptRoot\third-party\NOTICES.txt,third-party-NOTICES.txt",
    "/resource:$PSScriptRoot\third-party\GPL-3.0.txt,GPL-3.0.txt",
    "/resource:$PSScriptRoot\LICENSE,MITNC-1.1.txt","/out:$dest"
)
$sourceFiles = @(Get-ChildItem -LiteralPath $src -File -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
& $compiler @compilerArgs @sourceFiles
if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed.' }
$test = Start-Process -FilePath $dest -ArgumentList '--check-package' -WorkingDirectory $Destination -PassThru -Wait -WindowStyle Hidden
if ($test.ExitCode -ne 0) { throw 'Packaged engine self-check failed.' }
Write-Host "Built and verified $dest"
