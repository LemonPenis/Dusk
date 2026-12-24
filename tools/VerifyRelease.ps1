param([switch]$Stage)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath "$fx\csc.exe")) { $fx = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319' }
$exe = if ($Stage) { 'build\release\Dusk.exe' } else { 'dist\Dusk.exe' }
if (-not (Test-Path -LiteralPath $exe)) {throw 'Build the executable first.'}
New-Item -ItemType Directory -Force -Path 'build' | Out-Null
& "$fx\csc.exe" /nologo /codepage:65001 /r:System.Runtime.Serialization.dll /r:System.Net.Http.dll /out:build\VerifyRelease.exe tools\VerifyRelease.cs src\ReleaseClient.cs
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
& .\build\VerifyRelease.exe $exe
if ($LASTEXITCODE -ne 0) { throw 'Release verification failed.' }
