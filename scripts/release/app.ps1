# app.ps1 - Release a new version of the Android app on its own: test, build, sign, publish
# on GitHub as app-v<version>, and point the website's download link to it.
# The server, client and the rest are released together with release.ps1; they are untouched.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File scripts\release\app.ps1 -Version 0.2.1 -Changes '- Fixed the lost connection'
#
# Steps (stops at the first failure; nothing is public before step 4):
#   1. checks: this repository and ..\galdrun-webpage are on main, clean and not behind
#      GitHub; gh is logged in; the version is above the last published app
#   2. writes the version to the Android and iOS projects (Android's version code + 1), runs the app's tests
#   3. builds the APK from scratch, signs it with the release key and checks key and version;
#      if 2 or 3 fails, the projects get their old version back
#   4. commits "Release app v<version>", pushes, publishes the release app-v<version>
#   5. sets appRelease.version in the website's downloads.json, pushes, and checks the download
# Step 3 also leaves the signed app bundle (.aab) for the Google Play Console beside the APK, on this computer only:
# upload it there by hand (docs/play-store/README.md).
# Run again with the same version after a failure in step 4 or 5: what is already done is skipped.
#
# Needs: the .NET android workload, the Android SDK in %LOCALAPPDATA%\Android\Sdk, a JDK 21, and the release
# key in %USERPROFILE%\.galdrun-signing (never in the repository). Every release needs that same key: with
# another one, Android refuses the update until the app is uninstalled.
param(
    [Parameter(Mandatory)] [ValidatePattern('^v?\d+\.\d+\.\d+$')] [string] $Version,
    [Parameter(Mandatory)] [string] $Changes
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\setup\windows.ps1')
$root = $repositoryRoot
$web = Join-Path (Split-Path $root -Parent) 'galdrun-webpage'
$repo = 'Galdrun/galdrun-audio'
$Version = $Version.TrimStart('v')
$tag = "app-v$Version"
$apkName = "galdrun-app-v$Version-android.apk"
$bundleName = "galdrun-app-v$Version-play.aab"
$keyDigest = 'd6430f7a3c723ec58e086f410f46c4be78a962a8bbdb6b543934d1fe9f27c2c8' # CN=Galdrun, since v0.2.0
$utf8 = New-Object Text.UTF8Encoding $false

function Assert-Ready([string] $Path) {
    if ((git -C $Path branch --show-current) -ne 'main') { throw "$Path is not on main." }
    if (git -C $Path status --porcelain) { throw "$Path has changes; commit them first." }
    & git -C $Path fetch --quiet origin main
    Invoke-Checked "git fetch in $Path"
    & git -C $Path merge-base --is-ancestor origin/main HEAD
    if ($LASTEXITCODE -ne 0) { throw "$Path is behind origin/main; pull first." }
}

# 1. Checks
Assert-Ready $root
Assert-Ready $web
& gh auth status | Out-Null
Invoke-Checked 'gh auth status'
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$tools = Get-ChildItem (Join-Path $sdk 'build-tools') -Directory | Sort-Object { [version] $_.Name } | Select-Object -Last 1
$jdk = Get-ChildItem (Join-Path $env:ProgramFiles 'Microsoft') -Directory -Filter 'jdk-21*' | Sort-Object Name | Select-Object -Last 1
$keys = Join-Path $env:USERPROFILE '.galdrun-signing'
if (-not $tools) { throw "No Android build tools in $sdk." }
if (-not $jdk) { throw 'No JDK 21 in Program Files\Microsoft.' }
foreach ($file in 'galdrun-release.p12', 'password.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $keys $file))) { throw "The release key is incomplete: $file is missing in $keys." }
}
$releases = (& gh api "repos/$repo/releases?per_page=100" | Out-String) | ConvertFrom-Json
Invoke-Checked 'Listing releases'
$released = [bool] ($releases | Where-Object { $_.tag_name -eq $tag })
$last = $releases | Where-Object { -not $_.draft } | ForEach-Object { $_.assets } |
    ForEach-Object { if ($_.name -match '^galdrun-app-v(\d+\.\d+\.\d+)-android\.apk$') { [version] $Matches[1] } } |
    Sort-Object | Select-Object -Last 1
Write-Host "Last published app: $last"
if (-not $released -and $last -and [version] $Version -le $last) { throw "Version $Version is not above the last published app v$last." }

if (-not $released) {
    # 2. Version and tests
    $projects = 'Android', 'iOS' | ForEach-Object { Join-Path $root "mobile-gui\src\Multiroom.App.$_\Multiroom.App.$_.csproj" }
    $before = @{}
    foreach ($project in $projects) { $before[$project] = [IO.File]::ReadAllText($project) }
    $current = [regex]::Match($before[$projects[0]], '<ApplicationDisplayVersion>(.+?)<').Groups[1].Value
    $code = [int] [regex]::Match($before[$projects[0]], '<ApplicationVersion>(\d+)<').Groups[1].Value
    if ($current -ne $Version) {
        $code++
        foreach ($project in $projects) {
            $text = $before[$project] -replace '(<ApplicationVersion>)\d+', "`${1}$code" -replace '(<ApplicationDisplayVersion>)[^<]+', "`${1}$Version"
            [IO.File]::WriteAllText($project, $text, $utf8)
        }
    }
    $out = Join-Path $root "releases\github\$tag"
    $apk = Join-Path $out $apkName
    $javaHome = $env:JAVA_HOME
    Push-Location (Join-Path $root 'mobile-gui')
    try {
        Initialize-DotNet
        & dotnet.exe test --project tests\Multiroom.App.Tests
        Invoke-Checked 'The app tests'

        # 3. Build and sign. From scratch: an incremental build keeps stale native glue after a version change.
        $android = 'src\Multiroom.App.Android'
        foreach ($folder in "$android\bin\Release", "$android\obj\Release") {
            if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
        }
        & dotnet.exe publish $android -f net10.0-android -c Release "-p:AndroidPackageFormats=aab%3Bapk" "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$($jdk.FullName)" -v q
        Invoke-Checked 'Building the APK and the bundle'
        $env:JAVA_HOME = $jdk.FullName
        $signer = Join-Path $tools.FullName 'apksigner.bat'
        New-Item -ItemType Directory -Force $out | Out-Null
        & $signer sign --ks (Join-Path $keys 'galdrun-release.p12') --ks-key-alias galdrun --ks-pass "file:$keys\password.txt" `
            --v4-signing-enabled false --out $apk "$android\bin\Release\net10.0-android\audio.galdrun.controller-Signed.apk"
        Invoke-Checked 'Signing'
        $certificate = (& $signer verify --print-certs $apk | Out-String)
        Invoke-Checked 'Verifying the signature'
        if (-not $certificate.Contains($keyDigest)) { throw "The APK is not signed with the release key:`n$certificate" }
        $badging = (& (Join-Path $tools.FullName 'aapt2.exe') dump badging $apk | Select-Object -First 1)
        if (-not $badging.Contains("versionCode='$code' versionName='$Version'")) { throw "The APK has another version: $badging" }
        Write-Host "Built $apk (version code $code)"

        # The bundle for Google Play: the same build and key. Play signs what it delivers with the key it was given.
        $bundle = Join-Path $out $bundleName
        & (Join-Path $jdk.FullName 'bin\jarsigner.exe') -keystore (Join-Path $keys 'galdrun-release.p12') -storetype PKCS12 -storepass:file (Join-Path $keys 'password.txt') `
            -signedjar $bundle "$android\bin\Release\net10.0-android\audio.galdrun.controller.aab" galdrun | Out-Null
        Invoke-Checked 'Signing the bundle'
        $certificate = (& (Join-Path $jdk.FullName 'bin\keytool.exe') -J'-Duser.language=en' -printcert -jarfile $bundle | Out-String).Replace(':', '')
        if (-not $certificate.Contains($keyDigest.ToUpper())) { throw "The bundle is not signed with the release key:`n$certificate" }
        Write-Host "Built $bundle"
    }
    catch {
        foreach ($project in $projects) { [IO.File]::WriteAllText($project, $before[$project], $utf8) }
        throw
    }
    finally { $env:JAVA_HOME = $javaHome; Pop-Location }

    # 4. Publish
    if (git -C $root status --porcelain) {
        & git -C $root add -- @($projects)
        Invoke-Checked 'git add'
        & git -C $root commit --quiet -m "Release app v$Version"
        Invoke-Checked 'git commit'
    }
    & git -C $root push --quiet origin main
    Invoke-Checked 'git push'
    $notes = Join-Path $out 'notes.md'
    [IO.File]::WriteAllText($notes, "The Galdrun app for Android 6.0 or newer, released on its own. Server and clients stay as they are.`n`n## Changes`n`n$Changes`n`nDownload ``$apkName`` on the phone and open it; it updates an installed v0.2.0 or later and keeps its settings.`n", $utf8)
    & gh release create $tag $apk --repo $repo --target (git -C $root rev-parse HEAD) --prerelease --latest=false --title "Galdrun app v$Version" --notes-file $notes
    Invoke-Checked 'Publishing the release'
}
else { Write-Host "$tag is already on GitHub; only the website is updated." }

# 5. Website
$url = "https://github.com/$repo/releases/download/$tag/$apkName"
$response = Invoke-WebRequest -Uri $url -Method Head -UseBasicParsing
if ($response.StatusCode -ne 200) { throw "$url answers $($response.StatusCode)." }
$downloads = Join-Path $web 'downloads.json'
$text = [IO.File]::ReadAllText($downloads)
$pattern = [regex] '("appRelease":\s*\{\s*"version":\s*")[^"]+'
if (-not $pattern.IsMatch($text)) { throw "No appRelease.version in $downloads." }
[IO.File]::WriteAllText($downloads, $pattern.Replace($text, "`${1}v$Version", 1), $utf8)
if (git -C $web status --porcelain) {
    & git -C $web add -- downloads.json
    Invoke-Checked 'git add (website)'
    & git -C $web commit --quiet -m "App download points to v$Version"
    Invoke-Checked 'git commit (website)'
}
& git -C $web push --quiet origin main
Invoke-Checked 'git push (website)'
Write-Host "Released $tag. The website shows it in a minute or two: $url"
