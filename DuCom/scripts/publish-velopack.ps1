# Publishes DuCom and packs it with Velopack (installer + portable zip + update packages).
# Usage:  .\publish-velopack.ps1 [-Configuration Release]
# Upload EVERYTHING from artifacts\velopack-releases to the SAME GitHub release (tag V<Version>):
#   - DuCom-win-Setup.exe          guided installer for new users
#   - DuCom-win-portable.zip       portable archive for new users
#   - DuCom-win-full-<v>.nupkg     REQUIRED - the in-app Velopack updater downloads this
#   - (optional) DuCom-win-delta-<v>.nupkg, assets.{channel}.json
# Velopack requires a three-part semver. The four-part product version V a.b.c.d is mapped
# to a.b.(c*1000+d) so ordering always matches the full version.
param(
    [string]$Configuration = "Release",
    [string]$BesPluginPackage,
    [switch]$WithoutBesPlugin,
    [switch]$IsolatedInstallerTest,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*$')][string]$ArtifactSuffix
)

$ErrorActionPreference = "Stop"
$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$solutionRoot = Resolve-Path (Join-Path $scriptDirectory "..")
$csproj = Join-Path $solutionRoot "src\DuCom\DuCom.csproj"
$publishDirectory = Join-Path $solutionRoot $(if ($IsolatedInstallerTest) { "artifacts\velopack-test-publish" } else { "artifacts\velopack-publish" })
$outputDirectory = Join-Path $solutionRoot $(if ($IsolatedInstallerTest) { "artifacts\velopack-test-releases" } else { "artifacts\velopack-releases" })
if ($ArtifactSuffix) {
    $publishDirectory += "-$ArtifactSuffix"
    $outputDirectory += "-$ArtifactSuffix"
}
$packId = if ($IsolatedInstallerTest) { "DuCom.InstallerTest" } else { "DuCom" }
$packTitle = if ($IsolatedInstallerTest) { "DuCom Installer Test" } else { "DuCom" }
$setupWizardProject = Join-Path $solutionRoot "tools\DuCom.SetupWizard\DuCom.SetupWizard.csproj"
$iconPath = Join-Path $solutionRoot "..\Image\DuCom_256x256.ico"

[xml]$project = Get-Content -LiteralPath $csproj
$version = @($project.Project.PropertyGroup | Where-Object { $_.Version })[0].Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not read <Version> from $csproj"
}

$parts = $version.Split('.')
$major = [int]$parts[0]
$minor = [int]$parts[1]
$patch = [int]$parts[2]
$revision = if ($parts.Count -gt 3) { [int]$parts[3] } else { 0 }
$packVersion = "$major.$minor.$($patch * 1000 + $revision)"

if ($WithoutBesPlugin -and $BesPluginPackage) { throw "Choose either -BesPluginPackage or -WithoutBesPlugin." }
$privateRoot = if ($WithoutBesPlugin) { "" } else {
    & (Join-Path $scriptDirectory "prepare-bundled-bes.ps1") -Configuration $Configuration -PackagePath $BesPluginPackage
}

Write-Host "DuCom version: $version (Velopack pack version: $packVersion)"
Write-Host "Publishing self-contained single-file build..."

dotnet publish $csproj `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:DuComDistribution=Installed `
    "-p:BundledPrivatePluginsRoot=$privateRoot" `
    "-p:RequireBundledBes=$(-not $WithoutBesPlugin)" `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $publishDirectory

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    Write-Host "vpk tool not found; installing globally..."
    dotnet tool install -g vpk
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to install the vpk dotnet tool"
    }
}

# A tool installed during this same session is not on the session PATH; fall back to
# the well-known dotnet global tools location so a first run works without a restart.
$vpkTool = (Get-Command vpk -ErrorAction SilentlyContinue).Source
if (-not $vpkTool) {
    $vpkTool = Join-Path $env:USERPROFILE ".dotnet\tools\vpk.exe"
}
if (-not (Test-Path -LiteralPath $vpkTool)) {
    throw "vpk tool was not found on PATH or in $env:USERPROFILE\.dotnet\tools"
}

if (Test-Path -LiteralPath $outputDirectory) {
    $archive = "$outputDirectory.previous-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
    Move-Item -LiteralPath $outputDirectory -Destination $archive
}

Write-Host "Building the installed uninstall wizard..."
dotnet publish $setupWizardProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:Version=$version `
    -p:AssemblyName=DuCom.Uninstall `
    "-p:DuComPackId=$packId" `
    -o $publishDirectory
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $publishDirectory "DuCom.Uninstall.exe"))) {
    throw "Uninstall wizard publish failed."
}

Write-Host "Packing with Velopack..."
& $vpkTool pack `
    --packId $packId `
    --packVersion $packVersion `
    --packTitle $packTitle `
    --packAuthors "DuCom" `
    --packDir $publishDirectory `
    --mainExe DuCom.exe `
    --icon $iconPath `
    --outputDir $outputDirectory

if ($LASTEXITCODE -ne 0) {
    throw "vpk pack failed with exit code $LASTEXITCODE"
}

$velopackSetup = Join-Path $outputDirectory "$packId-win-Setup.exe"
if (-not (Test-Path -LiteralPath $velopackSetup)) {
    throw "Velopack setup engine was not created at $velopackSetup"
}
$setupEngine = Join-Path $outputDirectory "$packId-win-Setup.engine.exe"
Move-Item -LiteralPath $velopackSetup -Destination $setupEngine -Force

# Exact final installed byte count (packages nupkg + extracted app files/root stubs),
# used by the guided installer to render a real-time determinate progress bar.
$fullPackage = Get-ChildItem -LiteralPath $outputDirectory -Filter "$packId-*-full.nupkg" | Select-Object -First 1
if ($null -eq $fullPackage) {
    throw "Velopack full package was not created in $outputDirectory"
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$installBytes = [long]$fullPackage.Length
$packageArchive = [System.IO.Compression.ZipFile]::OpenRead($fullPackage.FullName)
try {
    foreach ($entry in $packageArchive.Entries) {
        if ($entry.FullName.StartsWith('lib/app/', [System.StringComparison]::Ordinal) -and $entry.Length -gt 0) {
            $installBytes += [long]$entry.Length
        }
    }
}
finally {
    $packageArchive.Dispose()
}
if ($installBytes -le $fullPackage.Length) {
    throw "Velopack package contains no app files for install progress."
}

Write-Host "Building guided Setup.exe..."
dotnet publish $setupWizardProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:Version=$version `
    "-p:DuComPackId=$packId" `
    "-p:DuComInstallBytes=$installBytes" `
    "-p:AssemblyName=$packId-win-Setup" `
    "-p:InstallerEnginePath=$setupEngine" `
    -o $outputDirectory

if ($LASTEXITCODE -ne 0) {
    throw "guided setup publish failed with exit code $LASTEXITCODE"
}
Remove-Item -LiteralPath $setupEngine -Force

$verification = Start-Process -FilePath $velopackSetup -ArgumentList "--verify-package" -Wait -PassThru
if ($verification.ExitCode -ne 0) {
    throw "guided setup package verification failed with exit code $($verification.ExitCode)"
}

Write-Host ""
Write-Host "Velopack outputs created in: $outputDirectory"
Get-ChildItem -LiteralPath $outputDirectory | ForEach-Object { Write-Host "  $($_.Name)" }
Write-Host ""
Write-Host "Next steps:"
Write-Host "  1. Create a GitHub release with tag V$version"
Write-Host "  2. Upload ALL files from $outputDirectory to that release"
Write-Host "     (the in-app Velopack updater needs the -full- nupkg asset)"
Write-Host "  3. Upload the portable DuCom.exe asset too so portable users can update"
