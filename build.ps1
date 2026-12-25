param([switch]$Test, [switch]$Package, [switch]$TestOnly, [switch]$Stage)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath "$fx\csc.exe")) { $fx = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319' }
$compiler = Join-Path $fx 'csc.exe'
function Invoke-Compiler([string[]]$Options) {
    & $compiler /nologo /codepage:65001 /optimize+ /warn:4 @Options
    if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed' }
}
$out = if ($Stage) { 'build\release' } else { 'dist' }
New-Item -Path 'build',$out -ItemType Directory -Force | Out-Null
Invoke-Compiler @('/out:build\Icon.exe','/r:System.Drawing.dll','tools\Icon.cs')
& .\build\Icon.exe 'build\Dusk.ico'
if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed' }
$common = @('/platform:anycpu','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Xaml.dll','/r:System.Runtime.Serialization.dll','/r:System.Net.Http.dll',
  "/r:$fx\WPF\WindowsBase.dll","/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll",
  '/win32manifest:src\Dusk.manifest','/win32icon:build\Dusk.ico','/resource:build\Dusk.ico,Dusk.ico')
foreach($file in Get-ChildItem -Path 'assets\*.xaml') { $common += "/resource:assets\$($file.Name),$($file.Name)" }
$common += @(Get-ChildItem -Path 'src\*.cs' | ForEach-Object { $_.FullName })
if (!$TestOnly) { Invoke-Compiler (@('/target:winexe',"/out:$out\Dusk.exe",'/main:Dusk.Program') + $common) }
if ($Test -or $TestOnly) {
    Invoke-Compiler @('/out:build\VerifyUpgrade.exe','tools\VerifyUpgrade.cs')
    Invoke-Compiler (@('/target:exe','/out:build\Checks.exe','/main:Dusk.Checks') + $common + @(Get-ChildItem -Path 'tests\*.cs' | ForEach-Object { $_.FullName }))
    & .\build\Checks.exe
    if ($LASTEXITCODE -ne 0) { throw 'Dusk checks failed' }
    Invoke-Compiler (@('/target:exe','/out:build\RuntimeChecks.exe','/main:Dusk.RuntimeChecks') + $common + @('tests\RuntimeChecks.cs'))
    & .\build\RuntimeChecks.exe
    if ($LASTEXITCODE -ne 0) { throw 'Dusk runtime checks failed' }
    $isolated = Join-Path 'build' ('update test-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path "$isolated\old","$isolated\new" | Out-Null
    $fixture = @('/target:exe','/define:FIXTURE','/r:System.Net.Http.dll','/r:System.Runtime.Serialization.dll','/r:System.Xaml.dll',"/r:$fx\WPF\PresentationCore.dll",
        "/r:$fx\WPF\WindowsBase.dll","/r:$fx\WPF\PresentationFramework.dll",'src\ReleaseClient.cs','src\Upgrade.cs','tests\UpgradeFixture.cs')
    Invoke-Compiler (@("/out:$isolated\old\Dusk.exe") + $fixture)
    Invoke-Compiler (@("/out:$isolated\new\Dusk.exe",'/define:NEXT') + $fixture)
    & ".\$isolated\old\Dusk.exe" (Resolve-Path -LiteralPath "$isolated\new\Dusk.exe").Path
    if ($LASTEXITCODE -ne 0) { throw 'Upgrade integration failed' }
}
if ($Package) {
    if ($TestOnly) { throw 'Use -Test with -Package to create a fresh executable' }
    $binary = (Resolve-Path -LiteralPath "$out\Dusk.exe").Path
    $version = [Reflection.AssemblyName]::GetAssemblyName($binary).Version.ToString()
    $manifest = [xml](Get-Content -LiteralPath 'src\Dusk.manifest' -Raw)
    if ($version -ne $manifest.assembly.assemblyIdentity.version -or $version -ne [Diagnostics.FileVersionInfo]::GetVersionInfo($binary).FileVersion) {
        throw 'Assembly, manifest and file versions must match'
    }
    Copy-Item -LiteralPath 'README.md' -Destination "$out\README.md"
    Compress-Archive -LiteralPath "$out\Dusk.exe","$out\README.md",'docs' -DestinationPath "$out\Dusk-Windows.zip" -Force
    $sources = @('src','tests','assets','tools','docs','build.ps1','README.md')
    if (Test-Path -LiteralPath '.github') { $sources += '.github' }
    Compress-Archive -LiteralPath $sources -DestinationPath "$out\Dusk-Source.zip" -Force
    Get-FileHash -LiteralPath "$out\Dusk.exe","$out\Dusk-Windows.zip","$out\Dusk-Source.zip" | ForEach-Object {
        $_.Hash + '  ' + (Split-Path -Leaf $_.Path)
    } | Set-Content -LiteralPath "$out\SHA256SUMS.txt" -Encoding ascii
}
