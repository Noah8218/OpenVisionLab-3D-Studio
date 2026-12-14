[CmdletBinding()]
param([string]$ReportPath)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Test-IntegrationPackage([string]$Id, [string]$Version, [string[]]$Contents) {
    $package = Join-Path $PSScriptRoot "../third_party/OpenVisionLabIntegrationContracts/$Id.$Version.nupkg"
    $checksum = "$package.sha256"
    $expectedHash = ([regex]::Match(
        (Get-Content -LiteralPath $checksum -Raw),
        "(?im)\b([A-F0-9]{64})\b")).Groups[1].Value.ToUpperInvariant()
    $actualHash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "$Id package SHA-256 mismatch. Expected $expectedHash, actual $actualHash."
    }
    $expectedSourceCommit = "f4743f3307d20a963b2197f2019713320b9859b9"

    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $package).Path)
    try {
        $entries = @($archive.Entries.FullName)
        foreach ($required in @("$Id.nuspec", "LICENSE", "NOTICE", "lib/net8.0/$Id.dll") + $Contents) {
            if ($entries -notcontains $required) {
                throw "$Id package is missing: $required"
            }
        }

        $entry = $archive.GetEntry("$Id.nuspec")
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $ns = [System.Xml.XmlNamespaceManager]::new($nuspec.NameTable)
        $ns.AddNamespace("n", $nuspec.DocumentElement.NamespaceURI)
        $metadata = $nuspec.SelectSingleNode("/n:package/n:metadata", $ns)
        $repository = $metadata.SelectSingleNode("n:repository", $ns)
        $packageId = [string]$metadata.id
        $packageVersion = [string]$metadata.version
        $sourceCommit = [string]$repository.commit
        if ($packageId -ne $Id -or $packageVersion -ne $Version -or $sourceCommit -ne $expectedSourceCommit) {
            throw "$Id package metadata mismatch."
        }
    }
    finally {
        $archive.Dispose()
    }
    return $actualHash
}

$contractsHash = Test-IntegrationPackage "OpenVisionLab.Integration.Contracts" "0.2.0-alpha.4" @(
    "README.md",
    "docs/PROTOCOL.md",
    "fixtures/v1/valid/handoff.json",
    "fixtures/v1/valid/acknowledgement.json",
    "fixtures/v1/valid/result.json",
    "fixtures/v2/valid/handoff.json",
    "fixtures/v2/valid/acknowledgement.json",
    "fixtures/v2/valid/result.json"
)
$tcpHash = Test-IntegrationPackage "OpenVisionLab.Integration.Transport.Tcp" "0.1.0-alpha.4" @("docs/TCP_TRANSPORT.md")
$result = "IntegrationContractsPackage|pass=True|version=0.2.0-alpha.4|schemas=1.0,2.0|sha256=$contractsHash|tcpVersion=0.1.0-alpha.4|tcpSha256=$tcpHash|target=net8.0"
if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ReportPath) | Out-Null
    Set-Content -LiteralPath $ReportPath -Value $result -Encoding utf8
}
$result
