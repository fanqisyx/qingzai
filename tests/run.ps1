# Local tests use the embedded yt-dlp, Deno and FFmpeg. -Online also runs a real engine upgrade in isolation.
[CmdletBinding()]
param([switch]$Online, [switch]$Browser)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
. "$root\build.ps1" -CodeOnly
$test = Ensure-Directory "$root\.work\test"
$tag = (Get-Content -LiteralPath "$out\bundled.txt" -Raw).Trim()
if ($tag -notmatch '^\d{4}\.\d{2}\.\d{2}(\.\d+)?$') { throw 'Bad bundled version' }
$null = Ensure-Directory "$test\engines\$tag"
$null = Ensure-Directory "$test\tools"
Copy-Item -LiteralPath "$out\bundled.txt" -Destination $test -Force
Copy-Item -LiteralPath "$out\engines\$tag\yt-dlp.exe","$out\engines\$tag\sha256.txt" -Destination "$test\engines\$tag" -Force
Get-ChildItem -LiteralPath "$out\tools" -File | ForEach-Object {
    $dest = Join-Path "$test\tools" $_.Name
    if (!(Test-Path -LiteralPath $dest) -or $_.Length -ne (Get-Item -LiteralPath $dest).Length) {
        Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
    }
}
if ($Online) {
    $previous = Invoke-RestMethod 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/tags/2026.12.06'
    $old = Get-VerifiedAsset $previous 'yt-dlp.exe'
    $oldPath = Ensure-Directory "$test\engines\2026.12.06"
    Copy-Item -LiteralPath $old -Destination "$oldPath\yt-dlp.exe" -Force
    (Get-FileHash -LiteralPath $old).Hash | Set-Content -LiteralPath "$oldPath\sha256.txt" -Encoding ascii
}

& "$test\tools\ffmpeg.exe" -nostdin -loglevel error -y -f lavfi -i 'testsrc2=duration=5:size=320x180:rate=25' -an -t 5 -c:v mpeg4 -q:v 4 "$test\v.mp4"
if ($LASTEXITCODE) {throw 'Video fixture failed'}
& "$test\tools\ffmpeg.exe" -nostdin -loglevel error -y -f lavfi -i 'anullsrc=r=44100:cl=stereo' -vn -t 5 -c:a aac "$test\a.m4a"
if ($LASTEXITCODE) {throw 'Audio fixture failed'}
& "$test\tools\ffmpeg.exe" -nostdin -loglevel error -y -i "$test\v.mp4" -i "$test\a.m4a" -vf 'scale=160:90' -c:v mpeg4 -c:a copy "$test\small.mp4"
if ($LASTEXITCODE) {throw 'Second resolution fixture failed'}

$testFlags = $flags | Where-Object { $_ -notmatch '^/out:|^/target:' }
& $compiler @testFlags '/target:exe' '/main:Qingzai.Tests' "/out:$test\Tests.exe" @files "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE) {throw 'Tests failed to build'}
Copy-Item -LiteralPath "$root\src\App.config" -Destination "$test\Tests.exe.config" -Force
if ($Browser) {
    $v = (Get-Content -LiteralPath "$out\browser\version.txt" -Raw).Trim()
    if ($v -notmatch '^\d+(\.\d+){1,3}$') { throw 'Unknown browser version' }
    & "$test\Tests.exe" $Online.IsPresent "$out\browser\$v\core\firefox.exe"
} else {
    & "$test\Tests.exe" $Online.IsPresent
}
if ($LASTEXITCODE) { throw 'Test failure' }
