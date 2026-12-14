# OpenVisionLab Vision SDK package

- Current package: `OpenVisionLab.Vision3D` `3.6.0`
- Source version: `3.6.0`
- Source repository: https://github.com/Noah8218/OpenVisionLab-Vision-SDK
- Source commit: `aaff82a0564cbf6de49e78daac99866edc280466`
- Target framework: `netstandard2.0`
- SHA-256: `323C18B5D61F6A8910108B5FFF894BB980E46664C68430B9BAB86532CEA8DB05`

Required managed dependency: `OpenVisionLab.Compute` exactly `3.6.0`, from the same clean committed source.
SHA-256: `E1D6232018A67480FF89CC13C2970DA06149C9B7F584C60FD4E38B383E9E19A0`.
This immutable integration package is built locally from that source commit; it does not assert a NuGet registry release.
These release packages omit PDBs. Data and Tools pin both versions because Vision3D declares a minimum Compute version.
Tools also pins OpenVisionLab.Vision2D and OpenVisionLab.Core to 3.6.0 from the same source commit.
Core contains OpenCvSharp.dll and win-x64 OpenCvSharpExtern.dll. Keep the third-party notices and provenance with the package. Redistribution review remains open.

The packages are vendored so a clean Studio clone restores without an adjacent
SDK checkout. `scripts/verify-vision-sdk-package.ps1` verifies the Vision3D
package; `scripts/verify-vision2d-package.ps1` verifies the Vision2D/Core
identity, checksum, license/notice, documentation, assemblies, source commit,
target framework, and native OpenCV asset.
