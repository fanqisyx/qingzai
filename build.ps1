# Run from Windows PowerShell 5.1 or PowerShell 7 on Windows x64.
[CmdletBinding()]
param([switch]$CodeOnly, [switch]$Package, [switch]$PrepareOnly, [switch]$WithBrowser)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
function Ensure-Directory([string]$Path) {
    return [IO.Directory]::CreateDirectory($Path).FullName
}
$out = Ensure-Directory "$root\dist\Qingzai"
$cache = Ensure-Directory "$root\.work\assets"
$env:TMP = $env:TEMP = Ensure-Directory "$root\.work\temp"
$env:DENO_DIR = Ensure-Directory "$root\.work\deno"
$env:DENO_NO_UPDATE_CHECK = '1'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-VerifiedAsset($Release, [string]$Name) {
    $asset = @($Release.assets | Where-Object { $_.name -ceq $Name })
    if ($asset.Count -ne 1 -or $asset[0].digest -notmatch '^sha256:([0-9a-f]{64})$') {
        throw "Missing asset or SHA-256 for $Name"
    }
    $hash = $Matches[1]
    $dest = Join-Path $cache "$hash-$Name"
    if (!(Test-Path -LiteralPath $dest) -or (Get-FileHash -LiteralPath $dest).Hash -ne $hash) {
        Write-Host "Fetching $Name"
        Invoke-WebRequest -UseBasicParsing -Uri $asset[0].browser_download_url -OutFile "$dest.part" -TimeoutSec 360
        if ((Get-FileHash -LiteralPath "$dest.part").Hash -ne $hash) { throw "Bad SHA-256 for $Name" }
        Move-Item -LiteralPath "$dest.part" -Destination $dest -Force
    }
    return $dest
}

function Expand-Tools([string]$Path) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($item in $archive.Entries) {
            if ($item.FullName -match '(^deno\.exe$|/bin/(ffmpeg\.exe|ffprobe\.exe|[\w-]+\.dll)$)') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($item, "$out\tools\$($item.Name)", $true)
            } elseif ($item.FullName -match '/LICENSE.txt$') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($item, "$out\licenses\ffmpeg.txt", $true)
            }
        }
    } finally { $archive.Dispose() }
}

function Get-Notice([string]$Uri, [string]$Name) {
    $path = Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile "$path.part" -TimeoutSec 60
        Move-Item -LiteralPath "$path.part" -Destination $path
    }
    Copy-Item -LiteralPath $path -Destination "$out\licenses\$Name" -Force
}

if (!$CodeOnly) {
    $null = Ensure-Directory "$out\tools"
    $null = Ensure-Directory "$out\licenses"
    $yt = Invoke-RestMethod 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest' -TimeoutSec 30
    $deno = Invoke-RestMethod 'https://api.github.com/repos/denoland/deno/releases/latest' -TimeoutSec 30
    $ff = Invoke-RestMethod 'https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases/latest' -TimeoutSec 30
    $tag = $yt.tag_name
    if ($tag -notmatch '^\d{4}\.\d{2}\.\d{2}(\.\d+)?$' -or $yt.draft -or $yt.prerelease) { throw 'Bad yt-dlp release' }
    $engine = Get-VerifiedAsset $yt 'yt-dlp.exe'
    $js = Get-VerifiedAsset $deno 'deno-x86_64-pc-windows-msvc.zip'
    $media = Get-VerifiedAsset $ff 'ffmpeg-master-latest-win64-lgpl-shared.zip'
    $dir = Ensure-Directory "$out\engines\$tag"
    Copy-Item -LiteralPath $engine -Destination "$dir\yt-dlp.exe" -Force
    (Get-FileHash -LiteralPath $engine).Hash | Set-Content -LiteralPath "$dir\sha256.txt" -Encoding ascii
    if ((& "$dir\yt-dlp.exe" --ignore-config --no-plugin-dirs --version) -ne $tag -or $LASTEXITCODE) { throw 'Bad engine version' }
    Set-Content -LiteralPath "$out\bundled.txt" -Value $tag -Encoding ascii
    Expand-Tools $js
    Expand-Tools $media
    Get-Notice "https://raw.githubusercontent.com/yt-dlp/yt-dlp/$tag/LICENSE" "yt-dlp-$tag.txt"
    Get-Notice "https://raw.githubusercontent.com/yt-dlp/yt-dlp/$tag/THIRD_PARTY_LICENSES.txt" "yt-dlp-third-party-$tag.txt"
    Get-Notice "https://raw.githubusercontent.com/denoland/deno/$($deno.tag_name)/LICENSE.md" "deno-$($deno.tag_name).md"
    foreach ($exe in 'deno','ffmpeg','ffprobe') {
        $arg = if ($exe -eq 'deno') { '--version' } else { '-version' }
        $lines = & "$out\tools\$exe.exe" $arg
        if ($LASTEXITCODE) { throw "$exe failed" }
        Write-Host $lines[0]
    }
    @($yt.assets + $deno.assets + $ff.assets) |
        Where-Object { $_.name -in 'yt-dlp.exe','deno-x86_64-pc-windows-msvc.zip','ffmpeg-master-latest-win64-lgpl-shared.zip' } |
        Select-Object name,browser_download_url,digest | ConvertTo-Json |
        Set-Content -LiteralPath "$out\licenses\sources.json" -Encoding utf8
    Write-Host "Verified yt-dlp $tag"
}
if ($WithBrowser) {
    # Extract the signed Mozilla distribution without invoking its installer.
    # Keep the runtime separate from the user-owned verification profile.
    $seven = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    if (!(Test-Path -LiteralPath $seven)) {
        $seven = (Get-Command '7z.exe' -ErrorAction Stop).Source
    }
    $version = (Invoke-RestMethod 'https://product-details.mozilla.org/1.0/firefox_versions.json' -TimeoutSec 30).LATEST_FIREFOX_VERSION
    if ($version -notmatch '^\d+(\.\d+){1,3}$') { throw 'Unknown Firefox release' }
    $base = "https://archive.mozilla.org/pub/firefox/releases/$version"
    $name = "win64/zh-CN/Firefox Setup $version.exe"
    $checks = (Invoke-WebRequest -UseBasicParsing "$base/SHA512SUMS" -TimeoutSec 60).Content
    if ($checks -is [byte[]]) { $checks = [Text.Encoding]::UTF8.GetString($checks) }
    $hash = [regex]::Match($checks, '(?m)^([0-9a-f]{128})[ \t]+' + [regex]::Escape($name) + '\r?$').Groups[1].Value
    if (!$hash) { throw 'Missing Firefox digest' }
    $archive = Join-Path $cache "Firefox-$version.exe"
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -UseBasicParsing -Uri "$base/$name" -OutFile "$archive.part" -TimeoutSec 360
        if ((Get-FileHash -Algorithm SHA512 -LiteralPath "$archive.part").Hash -ne $hash) { throw 'Bad Firefox download' }
        Move-Item -LiteralPath "$archive.part" -Destination $archive
    }
    if ((Get-FileHash -Algorithm SHA512 -LiteralPath $archive).Hash -ne $hash) { throw 'Bad Firefox digest' }
    $signature = Get-AuthenticodeSignature -LiteralPath $archive
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Mozilla Corporation,') { throw 'Invalid Mozilla signature' }
    $browser = Ensure-Directory "$out\browser\$version"
    & $seven x -t7z -y "-o$browser" $archive 'core\*' | Out-Null
    if ($LASTEXITCODE -gt 1 -or !(Test-Path -LiteralPath "$browser\core\firefox.exe")) { throw 'Firefox extraction failed' }
    $sig = Get-AuthenticodeSignature -LiteralPath "$browser\core\firefox.exe"
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=Mozilla Corporation,') { throw 'Invalid browser signature' }
    Set-Content -LiteralPath "$out\browser\version.txt" -Value $version -Encoding ascii
    Write-Host "Verified Firefox $version"
}
if ($PrepareOnly) { return }

$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$compiler = "$framework\csc.exe"
$flags = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
    '/r:System.Web.Extensions.dll','/r:System.Web.dll','/r:System.Xaml.dll','/r:System.Net.Http.dll','/r:System.Windows.Forms.dll',
    "/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\WindowsBase.dll",
    "/resource:$root\src\Main.xaml,Main.xaml","/out:$out\Qingzai.exe")
$files = (Get-ChildItem -LiteralPath "$root\src" -Filter '*.cs').FullName
& $compiler @flags @files
if ($LASTEXITCODE) { throw 'Build failed' }
Copy-Item -LiteralPath "$root\src\App.config" -Destination "$out\Qingzai.exe.config" -Force
Write-Host "Built $out\Qingzai.exe"

if ($Package) {
    $tag = (Get-Content -LiteralPath "$out\bundled.txt" -Raw).Trim()
    if ($tag -notmatch '^\d{4}\.\d{2}\.\d{2}(\.\d+)?$') { throw 'Bad bundled version' }
    $zipPath = "$root\dist\Qingzai-win-x64.zip"
    $stream = [IO.File]::Create("$zipPath.part")
    $zip = New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create)
    try {
        $paths = @('Qingzai.exe','Qingzai.exe.config','bundled.txt',"engines\$tag\yt-dlp.exe","engines\$tag\sha256.txt")
        $paths += @('tools\deno.exe','tools\ffmpeg.exe','tools\ffprobe.exe','licenses\ffmpeg.txt',
            "licenses\yt-dlp-$tag.txt","licenses\yt-dlp-third-party-$tag.txt",'licenses\sources.json')
        $paths += (Get-ChildItem -LiteralPath "$out\tools" -File |
            Where-Object { $_.Name -match '^(avcodec|avdevice|avfilter|avformat|avutil|swresample|swscale)-[0-9]+\.dll$' } |
            ForEach-Object { "tools\$($_.Name)" })
        $paths += (Get-ChildItem -LiteralPath "$out\licenses" -Filter 'deno-v*.md' -File |
            ForEach-Object { "licenses\$($_.Name)" })
        if ($WithBrowser) {
            $paths += 'browser\version.txt'
            $paths += (Get-ChildItem -LiteralPath "$browser\core" -File -Recurse |
                ForEach-Object { $_.FullName.Substring($out.Length+1) })
        }
        foreach ($file in $paths) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$out\$file", "Qingzai/$($file.Replace('\','/'))")
        }
    } finally { $zip.Dispose(); $stream.Dispose() }
    Move-Item -LiteralPath "$zipPath.part" -Destination $zipPath -Force
    Write-Host "Packaged $zipPath"
}
