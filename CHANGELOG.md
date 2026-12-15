# Changelog

## [Unreleased]

## [0.10.0] - 2026-12-15

### Added

- Export saved inspection steps and import them into another recipe. Assign the target ROIs and save a new recipe file.
- Open the original C3D scan at the recorded measurement ROI for a failed Thickness or Warpage step in Records.
- Set the search and fitting ranges for Step Height directly on an A–B profile and save them with the line direction.
- Link original C3D scans to filter comparisons to review source heights and excluded cells at labeled locations.
- Create pad labels with inspection results hidden and resume a saved draft.

### Changed

- Distinguish alignment failures caused by mark errors from those caused by a target cell outside the tracked ROI.
- Use Profile for the A–B view and validation menu in both languages. Adjust the initial 3D view and height range controls for small windows.
- Reduce repeated C3D reads when switching validation samples and memory use during repeated inspections.

### Fixed

- Hide the alignment setup prompt once a file is selected. Canceling the file dialog keeps the previous selection.
- Press Esc during a Step Height drag to cancel the drag and keep the current settings.
- Record the Runner build commit and working tree state independently of the recipe location.
- Restore focus to the height map after pinning a point from the context menu so Esc releases the pin.
- Center isolated readings on their original X or Y index in pinned profiles.

## [0.9.1] - 2026-12-14

### Fixed

- Restored the original PCB inspection GIFs and screenshots. Updated the English and Korean captions and measurements to match.

## [0.9.0] - 2026-12-14

### Added

- Track a measurement ROI against two marks and inspect the position errors.
- Compare A–B profiles, locate crossings and review gaps in the height data.
- Review pad decisions against labels and locate the measurement in 3D.
- Inspect bump height, diameter, pitch, missing sites, duplicate candidates and bridges.
- Compare filtered and unfiltered results and review calibration, GR&R and process capability in Measurement history.

### Changed

- Run the Windows app with `OpenVisionLab 3D Studio.exe`. Review the new measurement examples in English or Korean.
- Use Vision SDK 3.6.0. For SIFT recipes, recheck angle limits before reuse. An unrotated match now reports near 0° instead of 90°, with positive angles counterclockwise.
- Reduce repeated reads and temporary buffers when switching C3D files.

## [0.8.2] - 2026-11-29

### Changed

- First release with a plain version number. The source is the same as `0.8.2-dev` below.

## 0.8.2-dev - 2026-11-23

- Report validation with no expected decisions separately from matched results, and keep the actual preparation error and pending samples when validation cannot start.
- Clarify input and calculated-result displays in the Tool Labs, localize the related diagnostics and parameter errors, and keep required first-recipe inputs visible.
- Use neutral gray surfaces and the UI font for numerals, stop showing the internal `raw` / `raw-height` unit text, and replace notices that listed what the product does not do with plain wording.
- Teach-and-inspect Results table: Warpage shows P–V and RMS as separate rows with each output's own OK/NG, the allowed range reads as `≤ limit`, the status tooltip names the exceeded limits, and the "Valid samples" column is removed. All remaining columns fit the Compact layout without a horizontal scrollbar, and values that round to zero read `<0.01`.
- Applying an edited limit starts judgement in the same step, the Judgment tab stays open after a run, and the 3D result label no longer shows the internal `raw-height` unit.
- `OpenVisionLab.ThreeD.Runner --tool-recipe` accepts `--status-exit-codes` (a Fail result exits with 6; the default is unchanged), writes an `InputError` report when the recipe or input cannot be read, and adds a `cause=` field to failed Thickness and Warpage steps.
- Height-measurement parameter names and tool IDs now live in one Core contract used by the recipe validator and the measurement executor. Added a Warpage demo recipe to the Thickness Coupon sample.
- Korean wording follows machine-vision field usage: over-detection and miss read 과검 and 미검, the expected judgement reads 정답, unverified states read 검증 전 and 검사 전, and limits read 기준값 and 공차.
- The Korean UI shows the judgement as OK/NG instead of 통과/실패, and the status bar and the Records screen no longer show the internal `Pass` and `Error` names. Stored statuses, Run Records and the English UI are unchanged.
- ROI review candidates use the same role colors as applied ROIs (reference cyan, measurement amber); other candidates and ROIs being edited use the theme accent.
- Thickness takes an optional reference-surface limit, `MaximumReferenceFitRms` (Korean label `기준면 최대 RMS`). Without it nothing changes and saved recipes keep their results. With it, a reference ROI whose plane-fit RMS is above the limit gives an Error result with the measured RMS and the limit instead of a thickness value; an RMS equal to the limit is accepted. The recipe validator rejects a repeated, unknown or non-positive value, and clearing the editor field removes the parameter.
- Validation samples: `보이는 샘플 OK` and `보이는 샘플 NG` set the expected result of the samples the current filter shows. They leave held-out marks and hidden samples unchanged, are disabled while a validation runs, and never start one.
- The cause shown for a failed Validation sample names the tool and the exceeded output (for example `Warpage: P–V 7.93 > 5 · RMS 2.11 > 2`), and Warpage P–V and RMS appear in the Validation result table, value distribution and mismatch evidence. Tool results and stored verdicts are unchanged.
- A newly added Thickness starts with `MinimumValidSampleCount` 3000 and a newly added Warpage with 1000 (they were 1 and 3); opened and saved recipes keep their stored values. The first time an unnamed recipe is saved, the chosen file name becomes the recipe name.
- The `--tool-recipe` report has a `RecipeSource|pinnedSha256=…|executedSha256=…|match=true|false` line that shows whether the executed C3D is the file the recipe was taught on (`match=unknown` when the recipe stores no SHA-256). The verdict and exit codes are unchanged.
- Korean UI: `정답 없음` reads `—`, `검증 전` reads `대기`, `조정 샘플` and `보류 샘플` read `Tuning` and `Test`, and the explanatory sentence in the samples panel is removed. The viewer footer lists X column, Y row and Z height, with the Z scale (`Z ×N`) on the right.
- Switching workspace tabs is faster: an already decoded C3D file is reused, the legend sorts only when needed, viewer renders within one action are batched, and height colouring runs in parallel chunks. With a loaded wafer recipe at 1920 × 1040 (median of 8 runs) switching took 502 to 201 ms for Teach, 2042 to 238 for Inspect, 780 to 202 for Validate and 973 to 195 for Review. Opening a recipe still takes about 4 s.

This is a development source update; it is not a binary release, deployment or production qualification. Wide and Compact screenshots of the final binary, English wording and native 125% scaling are not qualified by this batch.

## 0.8.1-dev - 2026-11-03

- Improve cancellation and stale-result handling, input/resource cleanup, and bounded log, Run Record and threshold-analysis processing without changing established measurement formulas.
- Update the pinned SDK integration and its verifier contracts; preserve public Viewer/Host boundaries and existing failure checks.
- Refresh the synthetic inspection media. Dock-menu return and four distinct large-origin LAS picks remain unconfirmed. This development source delivery does not claim full audit, installation compatibility or physical measurement acceptance.

## 0.8.0-dev — 2026-10-30

- Added nine-point surface compensation and exact downstream Warpage/Thickness height-map inputs.
- Restored linked results, textures and command state across run, cancellation/retry and save/reopen.
- Added browse actions and compact path display for recipe and Exchange inputs while preserving full saved paths.
- Corrected recipe-load and save/reopen recovery, signed-height result persistence, and recorded step reasons in reports.
- Updated the English/Korean user documentation and included required Shell dependency notices.

This is a development source update; it is not a binary release, deployment or production qualification.


## 0.7.1-dev — 2026-10-17

- Reduced repeated C3D measurement readiness preparation and unnecessary teaching
  selection list updates.
- Corrected selected-ROI redraws, parameter validation and nested display popups.
- Preserved Graphite resources in floating panels and corrected verification
  failure exit codes.

## 0.7.0-dev — 2026-10-16

- Reorganized recipe teaching, settings, viewer panes, validation, and records;
  improved recipe-open and per-file result-save recovery.
- Added aligned 2D appearance images on C3D surfaces with source-bound display
  preferences, visibility control, validation on restore, and GPU cleanup.
- Limited numeric presentation to two decimal places while preserving raw
  calculation and storage precision. Viewer Host API adds optional display
  operations in version `1.2`.

This is a development source update. It does not publish a binary release or
qualify a production installation.

## 0.6.0-dev — 2026-10-03

- Updated Graphite controls, tool settings, input/output nodes, viewer and height
  profiles, results, recipe management, and tool labs.
- Improved invalid numeric-draft handling, non-finite height-cursor rejection,
  and small-panel access to required coordinate and profile controls.
- Included the current pinned integration package pair and refreshed public
  source-build and usage documentation.

This is a development source update. Viewer Host API `1.1` remains unchanged.
Native mouse/keyboard, popup, OpenGL, 100%/125% scaling, and complete operational
verification remain separate. No binary release or deployment is implied.

## 0.5.7-dev — 2026-09-16

- Improved C3D coordinate/crop/axis/grid identity, source stability, memory
  admission, and Height Measurement/Run Record evidence.
- Added focused host lifetime and independent Viewer consumer checks.

## 0.5.6-dev — 2026-09-14

- Consolidated Shell, Workbench and Viewer command, state, event and resource
  ownership while preserving inspection and save/reopen behavior.
- Connected height-map and projection data to V2 exchange and result records.

## 0.5.5-dev — 2026-09-10

- Moved viewer display and teaching coordination to the Workbench module while
  preserving viewer and recipe contracts.

## 0.5.4-dev — 2026-09-09

- Added Nominal/Actual comparison snapshots for readiness, progress, evidence
  and deviation summaries.
- Updated Viewer Host API to `1.1` and retained existing construction paths.

## 0.5.3-dev — 2026-09-05

- Limited the LAS/LAZ sample cache to the three most recently used entries.
- Prevented outdated asynchronous scene and status updates.

## 0.5.2-dev — 2026-09-05

- Restored Verification sources required for clean public builds.
- Preserved recipe, inspection record and Viewer Host API contracts.

## 0.5.1-dev — 2026-09-05

- Consolidated Shell workflow, dialog, persistence, startup and smoke-test
  resource ownership.
- Separated viewer loading, rendering resources, caches, transforms and colors.

## Earlier versions

Earlier source changes remain traceable in the repository's Git history.
