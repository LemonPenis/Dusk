# Run only after building and testing the tag on GitHub's Windows runner.
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:GITHUB_EVENT_NAME -ne 'push' -or
    $env:GITHUB_REF_TYPE -ne 'tag' -or $env:GITHUB_REPOSITORY -ne 'LemonPenis/Dusk' -or !$env:GH_TOKEN) {
    throw 'Publishing is restricted to a Dusk tag workflow.'
}
$tag = $env:GITHUB_REF_NAME
$version = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path 'dist/Dusk.exe').Path).Version
if ("v$($version.ToString(3))" -cne $tag -or $version.Revision -ne 0 -or (git rev-parse HEAD) -cne $env:GITHUB_SHA) {
    throw 'The source commit, release tag and compiled version must match.'
}
$notes = Get-Content -LiteralPath "docs/releases/$tag.md" -Raw -Encoding utf8
$api = 'https://api.github.com/repos/LemonPenis/Dusk'
$auth = @{Authorization="Bearer $env:GH_TOKEN"; Accept='application/vnd.github+json'; 'User-Agent'='Dusk-Release'}
function Invoke-DuskApi([string]$Url,[string]$Method='Get',$Payload=$null) {
    $options = @{Uri=$Url; Headers=$auth; Method=$Method; TimeoutSec=60; MaximumRedirection=0}
    if ($null -ne $Payload) {
        $options.ContentType='application/json; charset=utf-8'
        $options.Body=[Text.Encoding]::UTF8.GetBytes(($Payload | ConvertTo-Json -Depth 6))
    }
    Invoke-RestMethod @options
}
$latest = Invoke-DuskApi "$api/releases/latest"
if ($latest.tag_name -notmatch '^v\d+\.\d+\.\d+$' -or [version]$version.ToString(3) -le [version]$latest.tag_name.Substring(1)) {
    throw 'Refusing a duplicate release or downgrade.'
}
$files = @('Dusk.exe','Dusk-Windows.zip','Dusk-Source.zip','SHA256SUMS.txt')
$sum = Get-Content -LiteralPath 'dist/SHA256SUMS.txt'
foreach($name in $files[0..2]) {
    if ($sum -cnotcontains ((Get-FileHash -LiteralPath "dist/$name").Hash + '  ' + $name)) { throw "Incorrect digest for $name" }
}
$draft = Invoke-DuskApi "$api/releases" Post @{
    tag_name=$tag; name="Dusk $tag"; target_commitish=$env:GITHUB_SHA; draft=$true; prerelease=$false; body=$notes
}
if (!$draft.draft -or $draft.tag_name -cne $tag -or !$draft.id) {throw 'Draft creation failed.'}
foreach($name in $files) {
    $file = Get-Item -LiteralPath "dist/$name"
    $url = "https://uploads.github.com/repos/LemonPenis/Dusk/releases/$($draft.id)/assets?name=$name"
    $asset = Invoke-RestMethod -Uri $url -Headers $auth -Method Post -InFile $file.FullName -ContentType 'application/octet-stream' -TimeoutSec 90 -MaximumRedirection 0
    $digest = (Get-FileHash -LiteralPath $file.FullName).Hash
    if ($asset.state -ne 'uploaded' -or $asset.name -cne $name -or $asset.size -ne $file.Length -or $asset.digest -ne "sha256:$digest") {
        throw "Failed to verify GitHub asset $name. Draft left unpublished."
    }
    Write-Host "Verified $name $digest"
}
$ready = Invoke-DuskApi "$api/releases/$($draft.id)"
if (!$ready.draft -or $ready.assets.Count -ne 4 -or (Compare-Object $files $ready.assets.name)) {throw 'Incomplete release.'}
$published = Invoke-DuskApi "$api/releases/$($draft.id)" Patch @{draft=$false; make_latest='true'}
if ($published.draft -or $published.prerelease -or $published.tag_name -cne $tag) {throw 'Publication failed.'}
Write-Host $published.html_url
