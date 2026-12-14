[CmdletBinding()]
param(
    [string]$Vision2DPackagePath,
    [string]$Vision2DChecksumPath,
    [string]$CorePackagePath,
    [string]$CoreChecksumPath,
    [string]$ReportPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$packageRoot = Join-Path $PSScriptRoot "..\third_party\OpenVisionLabVisionSdk"
if ([string]::IsNullOrWhiteSpace($Vision2DPackagePath)) {
    $Vision2DPackagePath = Join-Path $packageRoot "OpenVisionLab.Vision2D.3.6.0.nupkg"
}
if ([string]::IsNullOrWhiteSpace($Vision2DChecksumPath)) {
    $Vision2DChecksumPath = "$Vision2DPackagePath.sha256"
}
if ([string]::IsNullOrWhiteSpace($CorePackagePath)) {
    $CorePackagePath = Join-Path $packageRoot "OpenVisionLab.Core.3.6.0.nupkg"
}
if ([string]::IsNullOrWhiteSpace($CoreChecksumPath)) {
    $CoreChecksumPath = "$CorePackagePath.sha256"
}

function Resolve-Existing([string]$Path) {
    return (Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
}

function Read-ExpectedHash([string]$ChecksumPath) {
    $text = Get-Content -LiteralPath (Resolve-Existing $ChecksumPath) -Raw
    $match = [regex]::Match($text, "(?im)\b([A-F0-9]{64})\b")
    if (-not $match.Success) {
        throw "Vision2D/Core checksum manifest does not contain a SHA-256 value: $ChecksumPath"
    }
    return $match.Groups[1].Value.ToUpperInvariant()
}

function Verify-Archive([string]$PackagePath, [string]$ChecksumPath, [string[]]$RequiredEntries, [string]$ExpectedId, [string]$ExpectedVersion, [string]$ExpectedCommit) {
    $resolvedPackagePath = Resolve-Existing $PackagePath
    $resolvedChecksumPath = Resolve-Existing $ChecksumPath
    $actualHash = (Get-FileHash -LiteralPath $resolvedPackagePath -Algorithm SHA256).Hash.ToUpperInvariant()
    $expectedHash = Read-ExpectedHash $resolvedChecksumPath
    if ($actualHash -ne $expectedHash) {
        throw "Package SHA-256 mismatch. package=$resolvedPackagePath expected=$expectedHash actual=$actualHash"
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($resolvedPackagePath)
    try {
        $entries = @($archive.Entries | ForEach-Object FullName)
        foreach ($requiredEntry in $RequiredEntries) {
            if ($entries -notcontains $requiredEntry) {
                throw "Package is missing required entry: $requiredEntry"
            }
        }
        $nuspecName = $entries | Where-Object { $_ -like "*.nuspec" } | Select-Object -First 1
        $nuspecEntry = $archive.Entries | Where-Object FullName -eq $nuspecName | Select-Object -First 1
        $reader = [System.IO.StreamReader]::new($nuspecEntry.Open())
        try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $namespaceManager = [System.Xml.XmlNamespaceManager]::new($nuspec.NameTable)
        $namespaceManager.AddNamespace("n13", "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd")
        $namespaceManager.AddNamespace("n12", "http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd")
        $metadata = $nuspec.SelectSingleNode("/n13:package/n13:metadata", $namespaceManager)
        if ($null -eq $metadata) { $metadata = $nuspec.SelectSingleNode("/n12:package/n12:metadata", $namespaceManager) }
        $repository = $metadata.SelectSingleNode("n13:repository", $namespaceManager)
        if ($null -eq $repository) { $repository = $metadata.SelectSingleNode("n12:repository", $namespaceManager) }
        $id = [string]$metadata.id
        $version = [string]$metadata.version
        $commit = [string]$repository.commit
        if ($id -ne $ExpectedId -or $version -ne $ExpectedVersion -or $commit -ne $ExpectedCommit -or $repository.url -ne "https://github.com/Noah8218/OpenVisionLab-Vision-SDK") {
            throw "Package metadata mismatch. id=$id version=$version sourceCommit=$commit"
        }
        return [pscustomobject]@{ Id = $id; Version = $version; Commit = $commit; Sha256 = $actualHash }
    }
    finally { $archive.Dispose() }
}

$vision2D = Verify-Archive $Vision2DPackagePath $Vision2DChecksumPath @(
    "OpenVisionLab.Vision2D.nuspec",
    "LICENSE",
    "NOTICE",
    "README.md",
    "lib/netstandard2.0/OpenVisionLab.Vision2D.dll",
    "lib/netstandard2.0/OpenVisionLab.Vision2D.xml"
) "OpenVisionLab.Vision2D" "3.6.0" "aaff82a0564cbf6de49e78daac99866edc280466"
$core = Verify-Archive $CorePackagePath $CoreChecksumPath @(
    "OpenVisionLab.Core.nuspec",
    "LICENSE",
    "NOTICE",
    "README.md",
    "buildTransitive/OpenVisionLab.Core.targets",
    "lib/netstandard2.0/OpenVisionLab.Core.dll",
    "lib/netstandard2.0/OpenCvSharp.dll",
    "lib/netstandard2.0/OpenVisionLab.Core.xml",
    "third-party/NOTICE.md",
    "third-party/provenance.json",
    "runtimes/win-x64/native/OpenCvSharpExtern.dll"
) "OpenVisionLab.Core" "3.6.0" "aaff82a0564cbf6de49e78daac99866edc280466"

[xml]$tools = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\OpenVisionLab.ThreeD.Tools\OpenVisionLab.ThreeD.Tools.csproj') -Raw
foreach ($package in @($vision2D, $core)) {
    $pin = $tools.SelectSingleNode("/Project/ItemGroup/PackageReference[@Include='$($package.Id)']")
    if ($null -eq $pin -or $pin.Version -ne "[$($package.Version)]") {
        throw "Tools must pin $($package.Id) to [$($package.Version)]."
    }
}

$line = "VisionSdkVision2DPackage|pass=True|vision2d=$($vision2D.Id)|vision2dVersion=$($vision2D.Version)|vision2dCommit=$($vision2D.Commit)|vision2dSha256=$($vision2D.Sha256)|core=$($core.Id)|coreVersion=$($core.Version)|coreCommit=$($core.Commit)|coreSha256=$($core.Sha256)|target=netstandard2.0|native=win-x64"
Write-Output $line
if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
    $reportDirectory = Split-Path -Parent $ReportPath
    if (-not [string]::IsNullOrWhiteSpace($reportDirectory)) { New-Item -ItemType Directory -Force -Path $reportDirectory | Out-Null }
    Set-Content -LiteralPath $ReportPath -Value $line -Encoding utf8
}
