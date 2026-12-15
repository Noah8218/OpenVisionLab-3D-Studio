# OpenVisionLab 3D Studio

English | [한국어](README.ko.md)

Measure height, flatness, warpage and step height from 3D scans.

Set regions of interest (ROIs) and limits on a reference C3D scan and save the recipe.
Run the recipe on a batch of files. Select a failed step to compare the reading with its limits and locate the measurement in 3D.

[![CI](https://github.com/Noah8218/OpenVisionLab-3D-Studio/actions/workflows/ci.yml/badge.svg)](https://github.com/Noah8218/OpenVisionLab-3D-Studio/actions/workflows/ci.yml)
![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4) ![.NET](https://img.shields.io/badge/.NET-10-512BD4) [![License](https://img.shields.io/badge/license-Apache--2.0-green)](LICENSE)

![Batch inspection of eight PCBs with failed measurements and limits](docs/assets/openvisionlab-3d-pcb-lot-inspection-en.gif)

**Example · PCB warpage**

The same recipe checked eight boards. **Five passed and three failed.**
On PCB-A03, the peak-to-valley (PV) reading of **608.48** exceeded the limit of **296**. The results table shows each failed measurement and its limits.
The texture shows the components. The color map shows height differences.

## Quick start

1. Run `git clone https://github.com/Noah8218/OpenVisionLab-3D-Studio.git` and open the repository folder.
2. [Build and run 3D Studio](#build-from-source).
3. Press `Ctrl+O` to open the [Thickness Coupon recipe](3D/Samples/ThicknessCouponV1/inspection-recipe.ov3d-recipe.json), then `Ctrl+F5` to inspect all eight pads. Keep the [sample C3D file](3D/Samples/ThicknessCouponV1/README.md) in the recipe folder.

The [Windows package](docs/OPENVISIONLAB_3D_WINDOWS_PACKAGE_QUICK_START.md) includes the .NET runtime. Extract it and run `OpenVisionLab 3D Studio.exe`.

## What it does

- **Teaching** — Connect tool inputs and set ROIs. Each preparation step keeps the original height map intact.
- **Measurement** — Measure height relative to a reference plane, flatness, warpage, gap, flush and volume.
- **Viewer** — Switch between 3D, Height and Profile, or use Split to compare the same location in two views.
- **Run Records** — Reopen a run to review each file’s verdict, measurements and limits.

| Validate menu | Results |
| --- | --- |
| [Pad validation](#pad-validation) | False rejects, escapes and 3D location |
| [Package inspection](#package-inspection) | Bump height, diameter, pitch, bridges |
| [Profile](#profile) | A–B profiles and 3D coordinates |
| [ROI tracking](#roi-tracking) | Mark errors, translation, rotation |
| [Filter comparison](#filter-comparison) | False rejects and escapes by filter |
| [Measurement history](#measurement-history) | Calibration periods, GR&R and process capability |

## From teaching to batch inspection

![PCB texture and measurement regions for board thickness, IC height and warpage](docs/assets/openvisionlab-3d-pcb-teach-en.png)

1. Open a recipe or load a C3D scan into a new recipe.
2. Add a tool, connect its inputs and set the ROIs.
3. Apply the settings and press `F5` to run the selected tool.
4. Save the recipe and add files to the inspection list.
5. Run the inspection. The results table shows each file’s verdict, measurements and limits.
6. Open a Run Record to review the settings and results from an earlier inspection.

Opening a file, editing settings, restoring a recipe or changing views does not start an inspection or validation run.

![The result table for a failing board, with its failing value and limit](docs/assets/openvisionlab-3d-pcb-result-ng-en.png)

## Thickness Coupon example

The repository and Windows package include this example. Each pad has a reference ROI and a measurement ROI.

![Thickness Coupon with paired reference and measurement ROIs](3D/Samples/ThicknessCouponV1/source-height-preview.png)

| Item | Setting |
| --- | --- |
| Height map | 1280 × 840 |
| Pads | Eight in a 4 × 2 array |
| Recipe | Eight Thickness steps and 16 editable ROIs |
| ROI placement | Both ROIs on the same pad |
| Unit | `raw-height` |

Recipe path

```text
3D\Samples\ThicknessCouponV1\inspection-recipe.ov3d-recipe.json
```

If you move the example, keep the recipe and C3D file together.

## Tool sequence

Connect the output of a preparation tool to the input of a measurement tool. The recipe runs the steps in order.

| Task | Tool | Result |
| --- | --- | --- |
| Prepare a height map | Median filter, noise removal, leveling, nine-point surface compensation, ROI crop | Original and processed height maps |
| Surface warpage | Warpage | PV and RMS deviation within the ROI |
| Thickness | Thickness | Signed height difference from the reference plane |

Available tools depend on the input format and ROIs. Use C3D for height measurements. The Viewer can also display meshes and point clouds.

<details>
<summary>Inspection tools and input formats</summary>

## Supported inspection work

| Area | Supported operations |
| --- | --- |
| Input | Load C3D files, cancel loading, review Source Quality and set the sensor direction |
| Preparation | Filter, level or crop a height map. Each step produces a new map for the next tool |
| Height | Thickness, Warpage, Plane Flatness, Height Deviation, Gap/Flush, Volume and region statistics |
| Geometry | Point-to-point distance, profiles, lines, planes, edges, landmarks, nominal vs. actual meshes and saved Surface Match results |
| Teaching | Preview, apply, cancel or delete rectangular, circular and polygonal ROIs in 3D and on the full-resolution height image |
| Validation | Compare results with reference labels, investigate failures, tune thresholds and rerun test samples |
| Results | ROI overlays, measurements, reports, output comparisons, match results, Runner records and a support ZIP that excludes personal data |
| Recipes | Save and restore tool order, inputs, parameters, ROI roles, outputs and validation settings |

The recipe stores each polygon as an outline. Use **Grid Polygon Domain** to select the cells inside it.
Surface Match is available for reviewing saved results only.

Opening a `C3D` file in the Viewer sets the recipe input. Opening a `GLB`, `STL`, `LAS` or `LAZ` file leaves that input unchanged.
The general import command does not support `.gltf`, OBJ, PCD, XYZ, TIFF or RAW.

`raw-height` is the height value stored in the source. Calibrate it before applying tolerances in millimeters.

</details>

### Validation examples

The plots show results from example datasets. Heights use source units (`raw-height`) and planar distances use pixels (px).

#### Package inspection

**One bridge connects P4 and P5.** Select P4 and choose **Bridge → P5** to jump to the other bump.
P3 has no detected bump. P6 has two candidates.

![Six bump sites with P3 missing, a bridge between P4 and P5, and two candidates at P6](docs/assets/openvisionlab-3d-bump-map-en.png)

P1 and P2 have heights of 12 and 16, respectively. Both diameters are 11.97 px. The center-to-center pitch is 48 px.

#### Profile

Overlay the reference and comparison profiles along A–B. Select **Next gap** to jump to a missing reading.

![Of 121 samples, the comparison profile has a gap at sample 33 and both profiles have a gap at samples 59–63](docs/assets/openvisionlab-3d-profile-comparison-en.png)

At sample 32, the reference height is 93.29 and the comparison height is 96.29, a difference of **+3.00**.
Only the comparison trace breaks at sample 33. Both traces break at samples 59–63.

#### ROI tracking

Select **Check alignment** to see the position errors for reference mark A and verification mark B.
The dashed outline shows the original ROI. The orange outline follows the part as it shifts and rotates.

![The tracked ROI rotates and moves to include a point that has shifted outside the original ROI](docs/assets/openvisionlab-3d-roi-tracking-en.png)

The circled point moved from (74, 38) to (81, 34). The mean height across the 48 cells in the tracked ROI is **12.73**.

#### Filter comparison

The same six scans were checked for warpage before filtering, after median filtering and after noise removal.
The chart marks disagreements with the reference labels using `!`.

![Raw data produces false rejects on A03 and B03. Both filters miss the pits on A02 and B02.](docs/assets/openvisionlab-3d-filter-results-en.png)

Both filters reduced false rejects from two to zero. They also removed the one-cell-wide pits on **A02 and B02**, missing two of the four defective parts.

#### Pad validation

Filter results by lot or pad number. Pad P1 on S3 passed the thickness check with a mean of **8** within the **7–9** range.
The reference label identifies a scratch, so pad validation counts the result as an **escape**.
Select **3D** in that row to locate the measurement ROI.

#### Measurement history

In **Capability**, 60 baseline readings and 21 follow-up readings give **Cp 2.6884** and **Cpk 2.3043**.
If process stability is unknown, the report gives the reason it cannot calculate these indices.

## Warpage

Warpage fits a reference plane to the heights in the ROI and reports PV and RMS deviation.
PV is the difference between the highest and lowest deviations from that plane.

In the PCB example, the reference board measures **196.27** PV, below the **296** limit. The bowed and twisted boards exceed it.
Nine-point surface compensation creates a separate height map. This example uses the original map.

## Thickness

Thickness measures the height difference along the H axis between the plane fitted to the reference ROI and the measurement ROI.
The sign indicates which side of the plane the measurement lies on. This tool uses a single height map.

The PCB example uses two reference surfaces. Board thickness is measured from the table and IC height from the board surface next to the IC.

| Measurement | Reading | Limits |
| --- | ---: | ---: |
| Board thickness | 1709.92 | 1502–1913 |
| IC height | 1403.8 | 1234–1572 |

On the bowed board **PCB-A03**, the thickness reading of **2079.53** exceeds the upper limit of **1913**.

The wafer recipe checks nine points, one at the center, four at mid-radius and four on the diagonals.
Each point uses its own reference ROI on the vacuum chuck.

![Nine measurement points and their reference regions on the chuck in the wafer example](docs/assets/openvisionlab-3d-wafer-teach-en.png)

A good wafer passes all nine thickness checks and the Warpage check (PV ≤ 56).
Of the eight wafers, three exceed the warpage limit. Their thickness failures occur at different locations.

- Grinding pit — center only
- Local bulge — the point under the bulge
- Twist — two diagonally opposite points

Select **NG items only** to show failed steps. The first row of each step shows its verdict. The Minimum and Maximum rows show which values fell outside the limits.

![Inspection results for eight wafers with measurements at each failed point](docs/assets/openvisionlab-3d-wafer-lot-inspection-en.gif)

## 3D viewing and textures

Compare the input and tool results in 3D, Height or Profile. Orbit, pan or fit the view to check coordinates and ROI overlays.
In Split, right-click the height map and select **Pin point**. Switch between **X** and **Y** to compare the row and column through that point. Gaps mark missing readings.
The results table shows up to two decimal places. Calculations and saved values retain full precision.

For a C3D scan, choose **Color and height display → Choose image…** and select an image aligned with the height map.
Use **Show texture** to switch between the image and the height colors. **Remove** clears the texture.
When you reopen the same recipe and input, Studio checks the image file before restoring the texture.
Changing the texture leaves the height readings and inspection input unchanged.

<details>
<summary>Compact layout</summary>

![The failing-board result in the Compact layout](docs/assets/openvisionlab-3d-pcb-result-ng-compact-en.png)

</details>

The PCB and wafer examples use C3D files created to demonstrate different inspection conditions. The brightness of the PCB texture is independent of height.
The wafer scans contain no isolated noise pixels. Their height display range is 10650–10730.
The PCB and wafer GIFs show the pointer at its recorded positions.

The repository excludes the PCB and wafer demo scans and recipes.
Use the bundled [Thickness Coupon](3D/Samples/ThicknessCouponV1/README.md) to run an inspection.

## Build from source

Use Windows 10 build 19041 or later, or Windows 11 (x64), with Git and PowerShell 5.1 or later.
[global.json](global.json) selects the .NET SDK (`10.0.300`, `latestFeature`).
The Viewer requires a GPU and driver with OpenGL support.

In Visual Studio, open `OpenVisionLab.ThreeDStudio.slnx` or the corresponding `.sln` and set `OpenVisionLab.ThreeD.Shell` as the startup project.

```powershell
dotnet restore OpenVisionLab.ThreeDStudio.slnx
dotnet build OpenVisionLab.ThreeDStudio.slnx -c Release --no-restore
dotnet run --project src/OpenVisionLab.ThreeD.Shell/OpenVisionLab.ThreeD.Shell.csproj -c Release --no-build
```

The SDK packages in `third_party` let you build without a separate SDK checkout.
See [NuGet.Config](NuGet.Config) for package sources and [Build environment setup](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md) for installation steps.

The [full verification suite](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#local-paths-and-tests) requires Python 3.13. You can build and run 3D Studio without Python.

<details>
<summary>Check or install source-build prerequisites</summary>

Check installed prerequisites without making changes.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\setup-development-environment.ps1 -CheckOnly -Scope Build
```

Install missing utilities using the specified `winget` package IDs.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\setup-development-environment.ps1 -InstallMissing -Scope Build
```

Use a short local clone path to avoid Windows and NuGet path-length failures.
The setup guide also covers a short NuGet cache and post-reinstall recovery.

</details>

[Choosing a startup project](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#start-here) compares the main app with the Viewer-only host (`src/OpenVisionLab.ThreeDStudio`).

## Create the self-contained Windows package

Run this command from the repository root.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish-windows-app.ps1
```

The default output folder is `artifacts\release\openvisionlab-3d-studio-win-x64`.
It contains the app, .NET runtime, samples, recipes, user documentation, license notices and a SHA-256 manifest.
[Windows package quick start](docs/OPENVISIONLAB_3D_WINDOWS_PACKAGE_QUICK_START.md)

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+N` | New recipe |
| `Ctrl+O` | Open recipe |
| `Ctrl+Shift+O` | Open a C3D file |
| `Ctrl+S` | Save recipe |
| `Ctrl+Shift+S` | Save recipe as |
| `F5` | Run the selected tool |
| `Ctrl+F5` | Run the complete recipe |
| `Enter` | Apply the ROI |
| `Esc` | Cancel the ROI edit |
| `Delete` | Delete the selected ROI or recipe item |

## Documentation

**Operators** · [First inspection](docs/OPENVISIONLAB_3D_USER_TUTORIAL.md) · [Sample data](docs/OPENVISIONLAB_3D_SAMPLE_DATA.md)

**Developers** · [SDK integration](docs/OPENVISIONLAB_3D_VISION_SDK_PACKAGE_BOUNDARY_20260805.md) · [Startup projects and Viewer Host](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#start-here) · [Documentation index](docs/README.md)

- [Development and verification guide](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#local-paths-and-tests)
- [Contributor rules and versioning](AGENTS.md)
- [Sample data and attribution](3D/PublicSamples/README.md)
- [Source Quality and support ZIP export](docs/README.md)

Current version: `v0.10.0` · [Changelog](CHANGELOG.md)

## What’s new in 0.10.0

- **Teaching** — Export saved inspection steps, map their ROIs to another recipe and save a new copy.
- **Records** — For a failed Thickness or Warpage step, locate the recorded measurement ROI in the original C3D scan.
- **Profile** — Choose **Step Height** and drag the search range and the two fitting ranges on the A–B profile. Save the settings for that line and direction.
- **ROI tracking** — Check whether alignment stopped because of a mark error or because the target cell fell outside the ROI.
- **Filter comparison** — Select the original C3D files to check the height and filter exclusions at each labeled location.
- **Pad validation** — Label pads with the inspection results hidden. Save a draft and resume it later.

## Status and limitations

- Verify accuracy and limits on your own parts before production use.
- When switching SDK versions, recheck the reference angle and rotation limits for SIFT recipes.
- Measurements use the input file’s units. The `raw-height` values in the examples are not calibrated sensor measurements.
- Selecting a tool can briefly pause the interface. Recovery in some dialogs, floating panels and press-and-hold behavior still need testing.

## Part of OpenVisionLab

| Project | What it does |
| --- | --- |
| [2D Workbench](https://github.com/Noah8218/OpenVisionLab) | Rule-based 2D inspection recipes |
| [3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) | 3D inspection setup, dimensional measurements, geometry checks and batch inspection |
| [Labeling Studio](https://github.com/Noah8218/OpenVisionLab-Labeling-Studio) | Labeling, training and model comparison |
| [Machine Studio](https://github.com/Noah8218/OpenVisionLab-Machine-Studio) | Machine simulation before hardware setup |
| [Vision SDK](https://github.com/Noah8218/OpenVisionLab-Vision-SDK) | Shared C# inspection library |

## License

OpenVisionLab 3D Studio is licensed under the
[Apache License 2.0](LICENSE). Commercial use, modification, and redistribution
are permitted under its terms. Distributions must retain the `LICENSE`,
[NOTICE](NOTICE), copyright, and required attribution notices. Third-party components
remain subject to their respective licenses.

```text
This project includes software developed by Noah Choi.
Copyright (c) 2026 Noah Choi.
```
