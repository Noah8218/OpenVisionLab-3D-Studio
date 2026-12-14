# OpenVisionLab Integration Contracts

The active package versions are pinned in
[the Reporting project](../../src/OpenVisionLab.ThreeD.Reporting/OpenVisionLab.ThreeD.Reporting.csproj).
Every vendored package has an adjacent `.sha256` file. License, notices,
protocol documentation, and contract fixtures remain inside the immutable
packages. A source checkout needs no adjacent integration repository.

This fixed local package owns the shared Handoff, Acknowledgement, Result,
validation, correlation, error, and JSON fixture contracts. Schema `2.0` is
the current generic 2D/3D/AI contract and schema `1.0` remains readable for
existing Machine-to-3D transactions. Do not replace it without updating all
OpenVisionLab consumers to the same exact package hash.

The TCP package synchronizes immutable transaction bytes between peer-local
exchange roots. It never acknowledges, opens, previews, or runs a Handoff.

The package check verifies both archives, checksums and metadata. It does not certify a cross-application transaction or the source working tree.
