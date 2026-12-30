# SPDX-License-Identifier: LicenseRef-MITNC-1.1
# Does not start sing-box, change routes, or open a remote SSH connection.
[CmdletBinding()]
param([string]$TestRoot)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'src'
if (!$TestRoot) { $TestRoot = Join-Path $root 'build\tests' }
$dir = Join-Path $TestRoot ([Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $dir)
$exe = Join-Path $dir 'SwitcherTests.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$files = @(Get-ChildItem -LiteralPath $src -Filter '*.cs' -File | ForEach-Object FullName)
$compilerArgs = @(
    '/nologo','/target:exe','/platform:x64','/codepage:65001','/define:QA','/main:SwitchUITests',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    "/resource:$src\Switcher.ico,SSH-Switcher.ico","/resource:$src\route.json.in,route.json","/out:$exe"
)
& $csc @compilerArgs "$PSScriptRoot\SwitchUITests.cs" @files
if ($LASTEXITCODE -ne 0) { throw 'Tests did not compile.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw "Smoke tests failed: $LASTEXITCODE" }
