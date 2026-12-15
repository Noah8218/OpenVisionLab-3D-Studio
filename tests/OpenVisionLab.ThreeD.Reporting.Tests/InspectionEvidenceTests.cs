using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class InspectionEvidenceTests : IDisposable
{
    private const string SourceId = "private-height-source";
    private const string Secret = @"C:\private-name\private.OV3D.recipe.json";
    private static readonly string Hash = new('A', 64);
    private readonly string _root = ReportingTestRoot.Create(nameof(InspectionEvidenceTests));

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void RmsOnlyKeepsPvSeparateAndNeverDisclosesStoredNamesOrPaths()
    {
        var warp = Step(0, "warpage", ResultStatus.Fail,
            Deviation("PeakToValley", 4), Deviation("MaximumPeakToValley", 5),
            Deviation("Rms", 2.0000004), Deviation("MaximumRms", 2), Deviation(Secret, 42),
            new("MinimumResidualRow", MetricKind.Count, 8, "cell", null),
            new("MinimumResidualColumn", MetricKind.Count, 16, "cell", null),
            new("MaximumResidualRow", MetricKind.Count, 4, "cell", null),
            new("MaximumResidualColumn", MetricKind.Count, 23, "cell", null),
            new("Reference fit H RMS", MetricKind.Deviation, 8, Secret, null))
            with { ToolName = new string('한', 500) + Secret, Message = "<script>private-script</script>" };
        var section = Step(1, "cross-section-dimensions", ResultStatus.Pass,
            new InspectionRunMetric("Section width", MetricKind.Length, 9, "mm", ResultStatus.Pass))
            with { Overlays = [new("overlay.c3d-cross-section-plane", OverlayKind.Plane, "Source row 12", ResultStatus.Pass, SourceId)] };
        var independent = section with { Id = "other", RecipeIndex = 2, InputEntityIds = ["other-input"], OutputEntityId = "other-output" };
        var html = Export(Record(warp, section, independent));

        Assert.Contains("PV</td><td>4 mm</td><td>상한 5</td><td>—", html);
        Assert.Contains("RMS</td><td>2.0000004 mm</td><td>상한 2</td><td class=\"fault\">상한 초과", html);
        Assert.Contains("불량 지점 미기록", html);
        Assert.DoesNotContain("최소 X", html);
        Assert.Contains("href=\"#step-2\">같은 입력의 Profile", html);
        Assert.DoesNotContain("href=\"#step-3\">같은 입력의 Profile", html);
        Assert.Contains("Profile · Y 12", html);
        Assert.Contains("Profile 폭</td><td>9 mm", html);
        Assert.DoesNotContain("private", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OV3D", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("json", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Hash, html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain(new string('한', 10), html);
    }

    [Fact]
    public void IndependentFailuresKeepTheirOwnLimitsAndErrorHasNoBorrowedLocation()
    {
        var low = Step(0, "thickness", ResultStatus.Fail, Deviation("Minimum", 80), Deviation("LowerLimit", 95));
        var high = Step(1, "thickness", ResultStatus.Fail, Deviation("Maximum", 240), Deviation("UpperLimit", 215));
        var missing = Step(2, "warpage", ResultStatus.Error,
            new("ValidSampleCount", MetricKind.Count, 0, "count", null),
            new("MinimumValidSamples", MetricKind.Count, 10, "count", null),
            new("MissingSampleCount", MetricKind.Count, 10, "count", null));
        var html = Export(Record(low, high, missing) with { Status = ResultStatus.Error });

        Assert.Contains("1. 두께 · NG", html);
        Assert.Contains("80 mm</td><td>하한 95</td><td class=\"fault\">하한 미달", html);
        Assert.Contains("2. 두께 · NG", html);
        Assert.Contains("240 mm</td><td>상한 215</td><td class=\"fault\">상한 초과", html);
        Assert.Contains("3. 휨 · 오류", html);
        Assert.Contains("사용 샘플 수</td><td>0</td><td>하한 10</td><td class=\"fault\">하한 미달", html);
        Assert.Contains("값 없음 (샘플 수)</td><td>10", html);
        Assert.Contains("불량 지점 미기록", html);
    }

    [Fact]
    public void OnlyVerifiedPvExtremaLocateTheFailure()
    {
        var step = Step(0, "datum-plane-raw-height-deviation", ResultStatus.Fail,
            Deviation("PeakToValleyRawHeight", 20), Deviation("MaximumPeakToValleyRawHeight", 15),
            new("MinimumResidualRow", MetricKind.Count, 8, "cell", null),
            new("MinimumResidualColumn", MetricKind.Count, 16, "cell", null),
            new("MaximumResidualRow", MetricKind.Count, 4, "cell", null),
            new("MaximumResidualColumn", MetricKind.Count, 23, "cell", null));
        var html = Export(Record(step));
        Assert.Contains("PV · 최소 X 16, Y 8 · 최대 X 23, Y 4", html);

        var incomplete = Export(Record(step with { Metrics = step.Metrics.SkipLast(1).ToArray() }));
        Assert.DoesNotContain("최소 X", incomplete);
        Assert.Contains("불량 지점 미기록", incomplete);
    }

    [Fact]
    public void CellsUseRecordedReasonsAndRefuseAnotherSource()
    {
        var step = Step(0, "completeness-grid", ResultStatus.Fail);
        var grid = new C3DCompletenessGridMetricOutput(
            step.OutputEntityId, SourceId, SourceId, Hash, "mm", "grid", "ref", new(0, 0, 2, 2), 4, 10, "grid",
            new(10, 20, 2, 4), new(1, 2, 2, 2, 2, 2, C3DCompletenessCellShape.GridRectangle),
            [
                new("r001.c001", 0, 0, new(10, 20, 2, 2), 4, 0, 4, 0, null, 10, null,
                    ResultStatus.Fail, "Fail: coverage below minimum; finite mean missing."),
                new("r001.c002", 0, 1, new(10, 22, 2, 2), 4, 4, 0, 1, 19, 10, 9,
                    ResultStatus.Fail, "Fail: coverage accepted; relative mean above maximum.")
            ],
            Hash, new(0.8, 1, 7), 0, 2, ResultStatus.Fail);
        step = step with { OutputContentSha256 = Hash, CompletenessGrid = grid };
        var html = Export(Record(step));

        Assert.Contains("X 20, Y 10", html);
        Assert.Contains("href=\"#step-1-cell-1\"", html);
        Assert.Contains("id=\"step-1-cell-1\"", html);
        Assert.Contains("값이 있는 샘플 비율 미달 · 평균값 없음", html);
        Assert.Contains("X 22, Y 10", html);
        Assert.Contains("href=\"#step-1-cell-2\"", html);
        Assert.Contains("id=\"step-1-cell-2\"", html);
        Assert.Contains("평균 상한 초과", html);
        Assert.Contains("기준면 대비 평균 높이 1 ~ 7 mm", html);
        var mismatch = step with { CompletenessGrid = grid with { InputContentSha256 = new string('B', 64) } };
        Assert.Throws<InvalidDataException>(() => Export(Record(mismatch)));
    }

    [Fact]
    public void MissingLimitsAndConflictingUnitsDoNotImplyAnExceedance()
    {
        var step = Step(0, "warpage", ResultStatus.Fail,
            Deviation("PeakToValley", 50), Deviation("Rms", 10), Deviation("MaximumRms", 1) with { Unit = "µm" });
        var html = Export(Record(step));
        Assert.Contains("세부 원인 미확인", html);
        Assert.DoesNotContain("상한 초과", html);
    }

    [Fact]
    public void OmittingAValueCannotCreateAZeroAndTheNextValidRecordStillOpens()
    {
        var input = Path.Combine(_root, "record.json");
        var output = Path.Combine(_root, "report.html");
        var record = Record(Step(0, "thickness", ResultStatus.Fail, Deviation("Minimum", 80), Deviation("LowerLimit", 95)));
        InspectionRunRecordJson.Write(input, record);
        var incomplete = File.ReadAllText(input).Replace("\"Value\": 80,", "", StringComparison.Ordinal);
        File.WriteAllText(input, incomplete);
        Assert.Throws<System.Text.Json.JsonException>(() => InspectionRunRecordJson.ReadEvidence(input));
        Assert.False(File.Exists(output));
        Assert.Contains("하한 미달", Export(record));
    }

    [Fact]
    public void ConflictingStepVerdictDoesNotProduceAnOkReport()
    {
        var step = Step(0, "thickness", ResultStatus.Pass,
            Deviation("Minimum", 80) with { Status = ResultStatus.Fail }, Deviation("LowerLimit", 95));
        Assert.Throws<InvalidDataException>(() => Export(Record(step) with { Status = ResultStatus.Pass }));
    }

    [Fact]
    public void SavedDomainRequiresTheRecordedProducerInputAndSuccessfulMaskConsumer()
    {
        var domain = C3DGridDomainArtifact.Create("private-output-0", Secret, SourceId, Hash, Hash, "private-selection",
            Hash, "mm", "grid", 6, 4, [new(0, 0), new(0, 1), new(0, 3), new(2, 4)]);
        var count = new InspectionRunMetric("Domain cell count", MetricKind.Count, 4, "cells", null);
        var producer = Step(0, "grid-polygon-domain", ResultStatus.Pass, count) with
        {
            InputEntityIds = [SourceId, domain.SelectionId],
            OutputContentSha256 = domain.ContentSha256
        };
        var consumer = Step(1, "domain-mask", ResultStatus.Pass, count,
            new("Reduced to missing cell count", MetricKind.Count, 18, "count", null)) with
        {
            InputEntityIds = [SourceId, domain.ArtifactId],
            OutputContentSha256 = new string('D', 64)
        };
        var record = Record(producer, consumer) with { Status = ResultStatus.Pass };
        Assert.Contains("제외 마스크 · Profile 이미지 미기록", Export(record));
        Assert.Throws<InvalidDataException>(() => Export(record with { Source = record.Source with { Sha256 = new string('C', 64) } }, domain));
        Assert.Throws<InvalidDataException>(() => Export(record with { Source = record.Source with { FrameId = "other" } }, domain));
        Assert.Throws<InvalidDataException>(() => Export(Record(producer with { OutputContentSha256 = Hash }, consumer), domain));
        Assert.Throws<InvalidDataException>(() => Export(Record(producer, consumer with { InputEntityIds = ["other", domain.ArtifactId] }), domain));
        Assert.Throws<InvalidDataException>(() => Export(Record(producer, consumer with { Status = ResultStatus.Error }), domain));
        Assert.Throws<InvalidDataException>(() => Export(Record(producer, consumer with { Metrics = [count with { Value = 8 }] }), domain));
        Assert.Throws<InvalidDataException>(() => Export(record, domain with { Cells = [new(0, 1)] }));
        Assert.Throws<InvalidDataException>(() => Export(record, domain with { GridWidth = 500_000_000 }));
        var html = Export(record, domain);
        Assert.Contains("<p>4셀 · 전체 6열 × 4행</p>", html);
        Assert.Contains("aria-label=\"마스크 포함 영역\"", html);
        Assert.Contains("M0 0H2v1H0ZM3 0H4v1H3ZM4 2H5v1H4Z", html);
        Assert.Contains("href=\"#step-1\">마스크 포함 영역</a> · 1단계", html);
        Assert.Contains("마스크 제외 셀 수 · 18", html);
        Assert.Contains("제외 위치 및 Profile 이미지 미기록", html);
        Assert.DoesNotContain("private", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(domain.ContentSha256, html);
    }

    [Fact]
    public void OnlyVerifiedMaskOutputIdentifiesNewlyMissingCells()
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(SourceId, 3, 2, [0, 1, 2, 3, 4, 0], "mm", "grid");
        var sourcePath = Path.Combine(_root, "explicit.c3d");
        source.SaveC3D(sourcePath);
        var domain = C3DGridDomainArtifact.Create("private-output-0", Secret, SourceId, source.ContentSha256,
            source.RootSourceSha256, "private-selection", Hash, "mm", "grid", 3, 2, [new(0, 1), new(1, 1), new(1, 2)]);
        var output = source.CreateDerived("private-output-1", [double.NaN, 1, double.NaN, double.NaN, 4, double.NaN], "fixture");
        var count = new InspectionRunMetric("Domain cell count", MetricKind.Count, 3, "cells", null);
        var producer = Step(0, "grid-polygon-domain", ResultStatus.Pass, count) with
        {
            InputEntityIds = [SourceId, domain.SelectionId],
            OutputContentSha256 = domain.ContentSha256
        };
        var consumer = Step(1, "domain-mask", ResultStatus.Pass, count,
            new("Domain region count", MetricKind.Count, 1, "count", null),
            new("Preserved valid sample count", MetricKind.Count, 2, "count", null),
            new("Preserved missing sample count", MetricKind.Count, 1, "count", null),
            new("Output valid sample count", MetricKind.Count, 2, "count", null),
            new("Output missing sample count", MetricKind.Count, 4, "count", null),
            new("Reduced to missing cell count", MetricKind.Count, 2, "count", null)) with
        {
            InputEntityIds = [SourceId, domain.ArtifactId],
            OutputContentSha256 = output.ContentSha256
        };
        var record = Record(producer, consumer) with
        {
            Source = new(SourceId, Secret, source.ContentSha256, source.ByteLength, "mm") { FrameId = "grid" }
        };
        var wrongHash = consumer with { OutputContentSha256 = Hash };
        var wrongCount = consumer with { Metrics = [.. consumer.Metrics.SkipLast(1), consumer.Metrics.Last() with { Value = 3 }] };
        var second = consumer with { Id = "second", RecipeIndex = 2, OutputEntityId = "other-mask" };
        Assert.Throws<InvalidDataException>(() => Export(record with { Steps = [producer, wrongHash] }, domain, sourcePath));
        Assert.Throws<InvalidDataException>(() => Export(record with { Steps = [producer, wrongCount] }, domain, sourcePath));
        Assert.Throws<InvalidDataException>(() => Export(record with { Steps = [producer, consumer, second] }, domain, sourcePath));
        var other = Path.Combine(_root, "other.c3d");
        output.SaveC3D(other);
        Assert.Throws<InvalidDataException>(() => Export(record, domain, other));
        var html = Export(record, domain, sourcePath);
        Assert.Contains("color:#b53b13\">■</span> 마스크 제외 2셀", html);
        Assert.Contains("color:#354758\">■</span> 원본 값 없음 2셀", html);
        Assert.DoesNotContain("마스크 제외 셀 수", html);
        Assert.Contains("aria-label=\"마스크 제외\" d=\"M2 0H3v1H2ZM0 1H1v1H0Z\"", html);
        Assert.Contains("aria-label=\"원본 값 없음\" d=\"M0 0H1v1H0ZM2 1H3v1H2Z\"", html);
        Assert.DoesNotContain("제외 위치 및 Profile 이미지 미기록", html);
        Assert.DoesNotContain("private", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(source.ContentSha256, html);
    }

    [Fact]
    public void SectionLimitsComeFromTheMatchingRecipeAndKeepTheMetricVerdicts()
    {
        var (record, section) = InspectionSectionEvidenceTests.Fixture();
        const double maximum = 9.0000000001;
        section.Samples[^1] = section.Samples[^1] with { Height = maximum };
        var step = record.Steps![1];
        var metrics = step.Metrics.Select(metric => metric.Name switch
        {
            "H maximum" => metric with { Value = maximum },
            "H range" => metric with { Value = maximum - 1 },
            _ => metric
        }).ToArray();
        record = record with
        {
            Source = record.Source with { FrameId = "grid" },
            Steps = [record.Steps[0], step with { Metrics = metrics }]
        };
        var parameters = new ToolRecipeParameter[]
        {
            new("ExpectedWidth", "7.75"), new("WidthTolerance", "0.5"),
            new("ExpectedHeightRange", "7"), new("HeightTolerance", "1")
        };
        var steps = record.Steps!.Select(step => new ToolRecipeStep(step.Id, step.ToolId, Secret, step.InputEntityIds.Count,
            step.InputEntityIds, step.OutputEntityId, step.RecipeIndex == section.RecipeIndex ? parameters : [])).ToArray();
        var selection = new ToolRecipeSelection(section.SelectionId, Secret, ToolRecipeSelectionKinds.GridRectangle, record.Source.EntityId,
            section.FrameId, new("C3D", section.InputSha256, 4, 10, section.InputEntityId, Hash, section.Unit, section.FrameId),
            section.Rectangle, null, null);
        var recipe = new ToolRecipeDocument(record.Recipe.Version, Secret,
            new(record.Source.EntityId, Secret, "C3D", record.Source.Unit, "grid", Secret), [], steps, [selection]);
        var path = Path.Combine(_root, "section.json");
        InspectionSectionEvidence.Write(path, record, recipe, [section]);
        var evidence = InspectionSectionEvidence.Read(path);
        var report = Path.Combine(_root, "limits.html");
        Assert.Throws<InvalidDataException>(() => InspectionRunRecordReports.WriteInspectionEvidence(
            report, record, recipe, section.InputSha256, sectionEvidence: evidence));
        InspectionRunRecordReports.WriteInspectionEvidence(report, record, recipe, record.Recipe.Sha256, sectionEvidence: evidence);
        var html = File.ReadAllText(report);
        Assert.Contains("Profile 폭</td><td>8 mm</td><td>기준 7.75 ± 0.5 mm</td><td>OK", html);
        Assert.Contains("최대 높이</td><td title=\"9.0000000001\">9 mm", html);
        Assert.Contains("높이 범위</td><td>8.0000000001 mm</td><td>기준 7 ± 1 mm</td><td class=\"fault\">공차 초과", html);
        Assert.DoesNotContain("불량 지점 미기록", html);
        Assert.DoesNotContain("세부 원인 미확인", html);
        var noRecipe = Path.Combine(_root, "no-recipe.html");
        InspectionRunRecordReports.WriteInspectionEvidence(noRecipe, record, sectionEvidence: evidence);
        Assert.DoesNotContain("±", File.ReadAllText(noRecipe));
    }

    [Theory]
    [InlineData(0, false, ResultStatus.Pass)]
    [InlineData(2, false, ResultStatus.Fail)]
    [InlineData(0, true, ResultStatus.Pass)]
    public void OrderedReplayKeepsEightMeasuredRectanglesOnTheActualFile(int lift, bool changeOutside, ResultStatus verdict)
    {
        var (recipe, record) = RunPads(lift, changeOutside);
        Assert.Equal(verdict, record.Status);
        Assert.Equal(lift == 0 && !changeOutside, record.Source.Sha256 == recipe.Source.ContentSha256);
        Assert.Equal(8, record.Steps!.Count);
        var report = Path.Combine(_root, "ordered.html");
        InspectionRunRecordReports.WriteInspectionEvidence(report, record, recipe, record.Recipe.Sha256);
        var html = File.ReadAllText(report);
        Assert.Equal(8, html.Split("측정 ROI · ").Length - 1);
        var standalone = Export(record);
        Assert.Equal(8, standalone.Split("측정 ROI · ").Length - 1);
        for (int pad = 0; pad < 8; pad++)
        {
            var section = html.Split($"<section id=\"step-{pad + 1}\">")[1].Split("</section>")[0];
            Assert.Contains($"측정 ROI · X {8 * pad + 2}, Y 7 · 5 × 6", section);
            Assert.Contains($"<rect x=\"{8 * pad + 2}\" y=\"7\" width=\"5\" height=\"6\"", section);
            var step = record.Steps![pad];
            var applied = Assert.IsType<InspectionAppliedMeasurementRoi>(step.AppliedMeasurementRoi);
            Assert.Equal(record.Source.Sha256, applied.SourceSha256);
            Assert.Equal(record.Source.EntityId, applied.SourceEntityId);
            Assert.Equal(record.Source.FrameId, applied.FrameId);
            Assert.Equal(record.Source.Unit, applied.Unit);
            Assert.Equal(64, applied.GridWidth);
            Assert.Equal(16, applied.GridHeight);
            Assert.Equal(step.InputEntityIds[2], applied.SelectionId);
            Assert.Equal(new ToolRecipeGridRectangle(7, 8 * pad + 2, 6, 5), applied.Rectangle);
            Assert.Contains($"측정 ROI · X {8 * pad + 2}, Y 7 · 5 × 6", standalone);
            Assert.Equal(pad == 0 ? verdict : ResultStatus.Pass, step.Status);
            Assert.Equal(8d + (pad == 0 ? lift : 0), step.Metrics.Single(m => m.Name == "Mean").Value, 7);
        }
        if (verdict == ResultStatus.Fail)
        {
            Assert.Contains("href=\"#step-1\"", html);
            Assert.Contains("상한 초과", html);
            Assert.Contains("불량 지점 미기록", html);
        }
        Assert.DoesNotContain("private", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(record.Source.Sha256, html);
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 0)]
    public void LegacyRecordsNeverBorrowTeachingRegionsFromAnotherInput(bool changed, int withRecipe)
    {
        var (recipe, record) = RunPads(0, changed);
        var legacy = record with { Steps = record.Steps!.Select(s => s with { AppliedMeasurementRoi = null }).ToArray() };
        var standalone = Export(legacy);
        Assert.DoesNotContain("측정 ROI · ", standalone);
        var path = Path.Combine(_root, "legacy.html");
        InspectionRunRecordReports.WriteInspectionEvidence(path, legacy, recipe, legacy.Recipe.Sha256);
        Assert.Equal(withRecipe, File.ReadAllText(path).Split("측정 ROI · ").Length - 1);
    }

    [Fact]
    public void AppliedRegionTamperingFailsBeforeExportAndAllowsCleanRetry()
    {
        var (recipe, record) = RunPads(2, false);
        var path = Path.Combine(_root, "checked.html");
        var step = record.Steps![0];
        var original = Assert.IsType<InspectionAppliedMeasurementRoi>(step.AppliedMeasurementRoi);
        void Reject(InspectionRunStepResult edited)
        {
            var steps = record.Steps!.ToArray();
            steps[0] = edited;
            var invalid = record with { Steps = steps };
            Assert.Throws<InvalidDataException>(() => InspectionRunRecordJson.Validate(invalid));
            Assert.Throws<InvalidDataException>(() => InspectionRunRecordReports.WriteInspectionEvidence(path, invalid));
            Assert.False(File.Exists(path));
        }

        foreach (var altered in new[]
        {
            original with { SourceSha256 = recipe.Source.ContentSha256! },
            original with { SourceEntityId = "other" },
            original with { FrameId = "different" },
            original with { Unit = "mm" },
            original with { GridWidth = 65 },
            original with { GridHeight = 17 },
            original with { SelectionId = step.InputEntityIds[1] },
            original with { Rectangle = original.Rectangle with { Row = 8 } },
            original with { Rectangle = original.Rectangle with { Column = int.MaxValue } },
            original with { EvidenceSha256 = Hash }
        })
            Reject(step with { AppliedMeasurementRoi = altered });
        Reject(step with { AppliedMeasurementRoi = record.Steps![1].AppliedMeasurementRoi });
        Reject(step with { Id = "other" });
        Assert.Throws<InvalidDataException>(() => InspectionRunRecordReports.WriteInspectionEvidence(path, record, recipe, Hash));
        Assert.False(File.Exists(path));
        InspectionRunRecordReports.WriteInspectionEvidence(path, record, recipe, record.Recipe.Sha256);
        Assert.Equal(8, File.ReadAllText(path).Split("측정 ROI · ").Length - 1);
    }

    [Fact]
    public void RecomputedDigestCannotOverrideTheBoundRecipeRectangle()
    {
        var (recipe, record) = RunPads(2, false);
        var steps = record.Steps!.ToArray();
        var step = steps[0];
        var original = step.AppliedMeasurementRoi!;
        var edited = original with { Rectangle = original.Rectangle with { Row = 8 } };
        steps[0] = step with { AppliedMeasurementRoi = edited with
        {
            EvidenceSha256 = edited.ComputeDigest(step.Id, step.ToolId, step.OutputEntityId, step.SemanticFingerprint!)
        } };
        var path = Path.Combine(_root, "changed.html");
        Assert.Throws<InvalidDataException>(() => InspectionRunRecordReports.WriteInspectionEvidence(
            path, record with { Steps = steps }, recipe, record.Recipe.Sha256));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void DisplayRetainsAnOverLimitValueEvenWhenShortFormattingWouldShowEquality()
    {
        var (_, record) = RunPads(2, false);
        var steps = record.Steps!.ToArray();
        steps[0] = steps[0] with
        {
            Metrics = steps[0].Metrics.Select(m => m.Name switch
            {
                "Maximum" => m with { Value = 9.0000004 },
                "Mean" => m with { Value = 8.999999986566898 },
                "Minimum" => m with { Value = 8.0000004 },
                _ => m
            }).ToArray()
        };
        var html = Export(record with { Steps = steps });
        Assert.Contains("9.0000004</td><td>상한 9</td><td class=\"fault\">상한 초과", html);
        Assert.Contains("8.999999986566898</td>", html);
        Assert.Contains("title=\"8.0000004\">8</td>", html);
        Assert.Contains("원본 단위", html);
        Assert.DoesNotContain("raw-height", html);
    }

    private (ToolRecipeDocument Recipe, InspectionRunRecord Record) RunPads(int lift, bool changeOutside)
    {
        const int width = 64, height = 16;
        var values = Enumerable.Repeat(10d, width * height).ToArray();
        for (int y = 7; y < 13; y++)
            for (int x = 0; x < width; x++)
                values[y * width + x] = 18;
        var taught = C3DHeightFieldSnapshot.CreateForVerification(SourceId, width, height, values);
        var taughtPath = Path.Combine(_root, "private-teaching.C3D");
        taught.SaveC3D(taughtPath);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", taught.ContentSha256, width, height);
        var selections = Enumerable.Range(0, 16).Select(i => new ToolRecipeSelection($"private-roi-{i}", "private",
            ToolRecipeSelectionKinds.GridRectangle, SourceId, taught.FrameId, binding,
            i < 8 ? new(1, i * 8 + 1, 4, 6) : new(7, (i - 8) * 8 + 2, 6, 5), null, null)).ToArray();
        var steps = Enumerable.Range(0, 8).Select(i => new ToolRecipeStep($"private-step-{i}", "thickness", "private", 3,
            [SourceId, selections[i].Id, selections[i + 8].Id], $"private-out-{i}",
            [new("MinimumThickness", "7"), new("MaximumThickness", "9"), new("MinimumValidSampleCount", "10")],
            new(selections[i].Id, selections[i + 8].Id))).ToArray();
        var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
            new(SourceId, "private", "C3D", taught.Unit, taught.FrameId, taughtPath, taught.ByteLength, taught.ContentSha256, width, height),
            [], steps, selections);
        var recipePath = Path.Combine(_root, "private-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, recipe);
        if (changeOutside) values[0]++;
        for (int y = 7; y < 13; y++)
            for (int x = 2; x < 7; x++)
                values[y * width + x] += lift;
        var sourcePath = Path.Combine(_root, "private-input.C3D");
        C3DHeightFieldSnapshot.CreateForVerification(SourceId, width, height, values).SaveC3D(sourcePath);
        var identity = OrderedRunRecordIdentity.Create(recipePath, sourcePath);
        var execution = ToolRecipeOrderedGraphExecution.Execute(recipe, sourcePath, cancellationToken: TestContext.Current.CancellationToken);
        var run = OrderedRunRecordFactory.Create(identity, recipe, execution, "NotCompared", new("private", null, null, null, null, null));
        var path = Path.Combine(_root, "private-record.json");
        InspectionRunRecordJson.Write(path, run);
        // Reopening a report must not reload today's input or recompute yesterday's measurements.
        File.Delete(sourcePath);
        File.Delete(taughtPath);
        return (recipe, InspectionRunRecordJson.ReadEvidence(path));
    }

    private string Export(InspectionRunRecord record, C3DGridDomainArtifact? domain = null, string? sourcePath = null)
    {
        var input = Path.Combine(_root, "record.json");
        var output = Path.Combine(_root, Guid.NewGuid() + ".html");
        InspectionRunRecordJson.Write(input, record);
        var bytes = File.ReadAllBytes(input);
        var stored = InspectionRunRecordJson.ReadEvidence(input);
        var evidence = sourcePath is null ? null : InspectionMaskEvidence.Read(sourcePath, stored, domain!);
        InspectionRunRecordReports.WriteInspectionEvidence(output, stored, gridDomain: domain, maskEvidence: evidence);
        var html = File.ReadAllText(output);
        Assert.Throws<IOException>(() => InspectionRunRecordReports.WriteInspectionEvidence(output, stored));
        Assert.Equal(html, File.ReadAllText(output));
        Assert.Equal(bytes, File.ReadAllBytes(input));
        return html;
    }

    private static InspectionRunMetric Deviation(string name, double value) => new(name, MetricKind.Deviation, value, "mm", null);

    private static InspectionRunStepResult Step(int index, string tool, ResultStatus status, params InspectionRunMetric[] metrics) =>
        new(index, $"private-step-{index}", tool, Secret, [SourceId], $"private-output-{index}", status, Secret, 0, metrics, []);

    private static InspectionRunRecord Record(params InspectionRunStepResult[] steps) =>
        new(InspectionRunRecord.CurrentSchemaVersion, "private-run", DateTimeOffset.UnixEpoch,
            new("tool-recipe", "1.11", Secret, Hash), new(SourceId, Secret, Hash, 42, "mm") { FrameId = "grid" },
            Secret, ResultStatus.Fail, Secret, 0, [], [], Secret, new(Secret, null, Secret, Secret, Secret, Secret))
        { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = steps };
}
