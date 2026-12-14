using System.ComponentModel;
using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.PropertyGrid;

internal static class LocalizedPropertyGridObject
{
    internal static readonly IReadOnlyDictionary<string, string> OptionTranslations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OrderedPointsDefineSegment"] = "두 점을 순서대로 연결",
        ["OrderedPointsDefineOrientedPlane"] = "세 점의 순서로 평면 방향 결정",
        ["RawHeightMinusDatumPlanePredictedRawHeight"] = "원본 높이 − 기준면 높이",
        ["Median"] = "중앙값",
        ["PreserveMask"] = "값 없는 위치 유지",
        ["AvailableNeighbors"] = "경계 안의 주변 셀",
        ["KeepAtOrAboveThreshold"] = "임계값 이상 유지",
        ["KeepAtOrBelowThreshold"] = "임계값 이하 유지",
        ["LocalMedianAbsoluteDeviation"] = "주변 중앙값과의 절대 편차",
        ["SetMissing"] = "값 없음으로 처리",
        ["Four"] = "4방향 연결",
        ["Eight"] = "8방향 연결",
        ["LeastSquaresHeightPlane"] = "최소제곱 평면 피팅",
        ["HeightDetrendToReferenceMean"] = "기준 평균 높이로 기울기 보정",
        ["PreserveSourceGrid"] = "원본 Grid 유지",
        ["Unspecified"] = "미설정",
        ["AcrossColumns"] = "열 방향",
        ["AcrossRows"] = "행 방향",
        ["Rising"] = "상승 Edge",
        ["Falling"] = "하강 Edge",
        ["Absolute"] = "높이 차의 절댓값",
        ["StrongestPerScanline"] = "스캔선별 최대 높이 차",
        ["PairMidpoint"] = "두 셀의 중점",
        ["SkipPair"] = "값 없는 셀이 포함된 쌍 제외",
        ["WithinSelection"] = "선택 영역 안에서만 처리",
        ["DeterministicConsensusOrthogonalTls"] = "Consensus + TLS 피팅",
        ["Sha256PairSchedule"] = "순서대로 두 점 선택",
        ["OrthogonalTlsUntilStable10"] = "TLS 재피팅 최대 10회",
        ["PositiveScanlineAxis"] = "스캔 축의 양의 방향",
        ["InlierProjectionExtents"] = "Inlier 투영 범위",
        ["MidpointOfClosestPoints"] = "최근접 두 점의 중점",
        ["RejectBelowMinimumAcuteAngle"] = "최소 예각 미만 제외",
        ["WithinInlierProjectionExtentsWithMaximumExtension"] = "Inlier 투영 범위와 최대 연장 거리",
        ["ExactlyFour"] = "4쌍",
        ["CurrentPublishedCornerAnchor"] = "적용된 교점(Corner Anchor)",
        ["RequireNonDegenerateTetrahedra"] = "네 점이 한 평면에 있으면 제외",
        ["ExactFourPartialPivot"] = "4쌍으로 변환 계산",
        ["PlanarNearestCellCenter"] = "평면에서 가장 가까운 셀 중심",
        ["NearestCenterThenSourceLocator"] = "셀 중심까지의 거리순 · 동률은 원본 행·열 순",
        ["RejectPreview"] = "미리보기 중단",
        ["PreserveMissing"] = "값 없는 셀 유지",
        ["InclusiveFiniteSamplePredicate"] = "임계값 포함 비교",
        ["PreserveExistingMissing"] = "기존의 값 없는 셀 유지",
        ["FailPredicateToMissing"] = "조건 밖 셀은 값 없음으로 처리",
        ["CurrentMinusSavedBackground"] = "현재 높이 − 배경 높이",
        ["MissingIfEitherInputMissing"] = "두 입력 중 한쪽이라도 값이 없으면 제외",
        ["PreserveFiniteZeroInSignedDeltaArtifact"] = "높이 차가 0인 셀 유지",
        ["GridRectangle"] = "사각형 셀",
        ["Presence"] = "존재 검사",
        ["FillHeight"] = "충전 높이 검사",
        ["Raw source + Published A1"] = "원본 데이터와 적용된 변환 행렬",
        ["No re-grid / no measurement"] = "Re-grid 및 측정 안 함",
        ["Complete Published ConnectedRegionArtifact"] = "적용된 전체 연결 영역",
        ["Selected Published ConnectedRegionArtifact region"] = "적용된 연결 영역 중 선택한 영역",
        ["v1: selected HeightField; v2: recipe raw C3D"] = "v1: 선택한 높이 데이터 / v2: 원본 높이 데이터",
        ["v2: exact Published FilteredHeightField"] = "v2: 검출에 사용한 필터 결과",
        ["Outside → missing; inside → preserve"] = "영역 밖은 값 없음 · 안은 유지",
        ["Explicit Preview → Publish → Run"] = "미리보기 → 결과 적용 → 검사",
        ["First"] = "첫 번째 면",
        ["Second"] = "두 번째 면",
        ["MeanInlierPairs"] = "Inlier 쌍의 평균",
        ["RejectNearTie"] = "비슷한 후보가 있으면 제외",
        ["Enabled"] = "사용",
        ["Disabled"] = "사용 안 함",
        ["true"] = "허용",
        ["false"] = "허용 안 함",
    };

    internal static string LocalizeOption(string value) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
        ? value == "Raw source + Published A1" ? "Raw source + applied transform matrix" : value
        : OptionTranslations.GetValueOrDefault(value, value);


    public static object Create(object source, bool includeAdvanced = true, bool? acceptanceOnly = null) =>
        Activator.CreateInstance(
            typeof(LocalizedPropertyGridObject<>).MakeGenericType(source.GetType()),
            source, includeAdvanced, acceptanceOnly)!;
}

public sealed class PropertyGridOptionTextConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? string.Empty : LocalizedPropertyGridObject.LocalizeOption(value.ToString()!);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}

internal sealed class LocalizedPropertyGridObject<T>(T source, bool includeAdvanced, bool? acceptanceOnly) : CustomTypeDescriptor
    where T : class
{
    internal T Source => source;

    public override AttributeCollection GetAttributes() =>
        TypeDescriptor.GetAttributes(source, noCustomTypeDesc: true);

    public override string? GetClassName() =>
        TypeDescriptor.GetClassName(source, noCustomTypeDesc: true);

    public override string? GetComponentName() =>
        TypeDescriptor.GetComponentName(source, noCustomTypeDesc: true);

    public override TypeConverter GetConverter() =>
        TypeDescriptor.GetConverter(source, noCustomTypeDesc: true);

    public override EventDescriptor? GetDefaultEvent() =>
        TypeDescriptor.GetDefaultEvent(source, noCustomTypeDesc: true);

    public override PropertyDescriptor? GetDefaultProperty() =>
        TypeDescriptor.GetDefaultProperty(source, noCustomTypeDesc: true);

    public override object? GetEditor(Type editorBaseType) =>
        TypeDescriptor.GetEditor(source, editorBaseType, noCustomTypeDesc: true);

    public override EventDescriptorCollection GetEvents() =>
        TypeDescriptor.GetEvents(source, noCustomTypeDesc: true);

    public override EventDescriptorCollection GetEvents(Attribute[]? attributes) =>
        TypeDescriptor.GetEvents(source, attributes, noCustomTypeDesc: true);

    public override PropertyDescriptorCollection GetProperties() =>
        GetProperties(null);

    public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes)
    {
        var properties = TypeDescriptor.GetProperties(source, noCustomTypeDesc: true)
            .Cast<PropertyDescriptor>()
            .Where(property => property.Name != "UnmappedParameters"
                || !Equals(property.GetValue(source), "(none)"))
            .Where(property => includeAdvanced || property.Name is not ("MinimumReferenceSampleCount" or "MinimumMeasurementSampleCount" or "MinimumValidSampleCount" or "MinimumCoverageRatio"))
            .Where(property => acceptanceOnly is null || acceptanceOnly == (property.Category is "Acceptance" or "Surface acceptance" or "Edge acceptance" or "Gate"))
            .Select(property => new LocalizedPropertyDescriptor(property))
            .ToArray();
        return new PropertyDescriptorCollection(properties, readOnly: true);
    }

    public override object GetPropertyOwner(PropertyDescriptor? propertyDescriptor) => this;

    private sealed class LocalizedPropertyDescriptor(PropertyDescriptor property)
        : PropertyDescriptor(property.Name, property.Attributes.Cast<Attribute>().ToArray())
    {
        private readonly TypeConverter numericConverter = property.PropertyType == typeof(double) ? new DisplayDoubleConverter() : property.Converter;
        public override Type ComponentType => property.ComponentType;
        public override bool IsReadOnly => property.IsReadOnly;
        public override Type PropertyType => property.PropertyType;
        public override string DisplayName => LocalizePropertyName(property.ComponentType, property.Name, property.DisplayName);
        public override string Category => LocalizeCategory(property.Category);
        public override string Description => LocalizeDescription(property.ComponentType, property.Name, property.Description);
        public override AttributeCollection Attributes => AttributeCollection.FromExisting(base.Attributes, new DescriptionAttribute(Description));
        public override TypeConverter Converter => property.PropertyType.IsEnum ? new LocalizedEnumConverter(property.PropertyType)
            : property.PropertyType == typeof(string) && (property.IsReadOnly || property.Name is "ComparisonAxis" or "FirstSurfaceSide" or "SecondSurfaceSide" or "SurfaceAggregation" or "AmbiguityPolicy" or "ContactAllowed" or "ToleranceMode")
                ? new LocalizedStringConverter() : numericConverter;
        public override bool SupportsChangeEvents => property.SupportsChangeEvents;

        public override bool CanResetValue(object component) => property.CanResetValue(GetSource(component));

        public override object? GetValue(object? component)
        {
            var value = property.GetValue(GetSource(component));
            return property.Name == "UnmappedParameters" && Equals(value, "(none)")
                ? L("(없음)", "(none)")
                : value;
        }

        public override void ResetValue(object component) => property.ResetValue(GetSource(component));

        public override void SetValue(object? component, object? value) => property.SetValue(GetSource(component), value);

        public override bool ShouldSerializeValue(object component) => property.ShouldSerializeValue(GetSource(component));

        public override void AddValueChanged(object component, EventHandler handler) =>
            property.AddValueChanged(GetSource(component), handler);

        public override void RemoveValueChanged(object component, EventHandler handler) =>
            property.RemoveValueChanged(GetSource(component), handler);

        private static T GetSource(object? component) =>
            ((LocalizedPropertyGridObject<T>)component!).Source;
    }

    private sealed class DisplayDoubleConverter : DoubleConverter
    {
        private double? displayedValue;
        private string? displayedText;

        public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
        {
            if (destinationType != typeof(string) || value is not double number) return base.ConvertTo(context, culture, value, destinationType);
            displayedValue = number;
            displayedText = number.ToString("0.##", culture ?? CultureInfo.CurrentCulture);
            return displayedText;
        }

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            // WPG flushes every editor on Apply, including untouched rounded display text.
            if (value is string text && displayedValue is { } original && string.Equals(text, displayedText, StringComparison.Ordinal)) return original;
            return base.ConvertFrom(context, culture, value);
        }
    }

    private sealed class LocalizedEnumConverter(Type enumType) : EnumConverter(enumType)
    {
        public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
            destinationType == typeof(string) && value is not null ? LocalizedPropertyGridObject.LocalizeOption(value.ToString()!) : base.ConvertTo(context, culture, value, destinationType);

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            if (value is string text)
            {
                foreach (var option in GetStandardValues(context)!)
                    if (string.Equals(LocalizedPropertyGridObject.LocalizeOption(option!.ToString()!), text, StringComparison.Ordinal)) return option;
            }
            return base.ConvertFrom(context, culture, value);
        }
    }

    private sealed class LocalizedStringConverter : StringConverter
    {
        public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
            destinationType == typeof(string) && value is string text ? LocalizedPropertyGridObject.LocalizeOption(text) : base.ConvertTo(context, culture, value, destinationType);

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            if (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.Korean && value is string text)
            {
                foreach (var option in LocalizedPropertyGridObject.OptionTranslations)
                    if (string.Equals(option.Value, text, StringComparison.Ordinal)) return option.Key;
            }
            return base.ConvertFrom(context, culture, value);
        }
    }

    private static string LocalizeDescription(Type componentType, string name, string fallback)
    {
        var description = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
            ? string.IsNullOrWhiteSpace(fallback) && name.EndsWith("Tolerance", StringComparison.Ordinal) ? "Allowed difference from the expected value in the declared unit; finite and non-negative." : fallback : name switch
        {
            "UnmappedParameters" when !string.IsNullOrWhiteSpace(fallback) => "설정 적용 시 미등록 파라미터의 기존 값 유지",
            "Threshold" when componentType == typeof(HeightThresholdBackgroundRemovalStepProperties) => "원본 높이 단위의 임계값. 경계값 포함",
            "Mode" when componentType == typeof(HeightThresholdBackgroundRemovalStepProperties) => "임계값 이상 또는 이하에서 값이 있는 셀만 유지",
            "ComparisonPolicy" when componentType == typeof(HeightThresholdBackgroundRemovalStepProperties) => "높이값이 있는 셀만 비교. 임계값을 포함하는 v1 규칙으로 저장",
            "MissingValuePolicy" when componentType == typeof(HeightThresholdBackgroundRemovalStepProperties) => "높이값이 없는 셀은 그대로 유지",
            "BackgroundPolicy" when componentType == typeof(HeightThresholdBackgroundRemovalStepProperties) => "조건 밖의 셀은 출력에서만 제외",
            "BackgroundPath" when componentType == typeof(SignedDeltaBackgroundSubtractionStepProperties) => "배경 C3D 파일의 레시피 기준 상대 경로 또는 절대 경로. 미리보기 전 파일 내용 확인",
            "BackgroundEntityId" when componentType == typeof(SignedDeltaBackgroundSubtractionStepProperties) => "저장한 배경 데이터의 고유 ID. 현재 입력과 다른 ID 사용",
            "BackgroundByteLength" when componentType == typeof(SignedDeltaBackgroundSubtractionStepProperties) => "기록된 배경 파일 크기(바이트). 실제 크기와 다르면 중단",
            "BackgroundContentSha256" when componentType == typeof(SignedDeltaBackgroundSubtractionStepProperties) => "저장된 배경 C3D의 SHA-256. 실제 파일과 다르면 중단",
            "Connectivity" when componentType == typeof(ConnectedRegionStepProperties) => "적용된 원본 Grid의 이상값 마스크에서 4방향 또는 8방향으로 연결합니다. 8방향은 대각선을 포함합니다.",
            "OriginX" when componentType == typeof(ConnectedRegionStepProperties) => "원본 Grid의 첫 셀 중심 X 좌표. 유한한 수만 허용",
            "OriginY" when componentType == typeof(ConnectedRegionStepProperties) => "원본 Grid의 첫 셀 중심 Y 좌표. 유한한 수만 허용",
            "ColumnPitch" when componentType == typeof(ConnectedRegionStepProperties) => "원본 Grid의 열 피치(X). 인접한 열의 중심 간 거리로 0 초과",
            "RowPitch" when componentType == typeof(ConnectedRegionStepProperties) => "원본 Grid의 행 피치(Y). 인접한 행의 중심 간 거리로 0 초과",
            "AreaUnit" when componentType == typeof(ConnectedRegionStepProperties) => "영역 면적에 기록할 단위 표기. Calibration 여부와 별개",
            "DomainPolicy" when componentType == typeof(DomainMaskStepProperties) => "같은 Grid에서 v1은 모든 연결 영역을 병합하고 v2는 선택한 영역만 사용",
            "RawSourcePolicy" when componentType == typeof(DomainMaskStepProperties) => "v2 출력 높이는 레시피의 원본 C3D에서 추출. 필터 결과는 검출 영역 확인에만 사용",
            "DetectionSourcePolicy" when componentType == typeof(DomainMaskStepProperties) => "v2에서는 연결 영역 검출에 사용한 동일한 필터 적용 결과 필요",
            "MissingValuePolicy" when componentType == typeof(DomainMaskStepProperties) => "영역 밖은 제외하고 내부는 원본 유지",
            "ExecutionPolicy" when componentType == typeof(DomainMaskStepProperties) => "선택·편집 시 실행하지 않음. 미리보기·적용·실행·저장은 별도",
            "ReferenceFitPolicy" when componentType == typeof(LevelSurfaceStepProperties) => "모든 기준 ROI에서 높이값이 있는 셀로 최소제곱 기준면 하나를 피팅. 겹친 셀은 한 번만 반영",
            "LevelingPolicy" when componentType == typeof(LevelSurfaceStepProperties) => "기준 ROI의 평균 높이를 유지하며 피팅한 기준면의 X·Z 방향 기울기 제거",
            "MaximumReferenceRmsResidual" when componentType == typeof(LevelSurfaceStepProperties) => "원본 높이 단위의 기준면 수직 잔차 RMS 상한. 0 초과, 상한을 넘으면 미리보기 출력 없음",
            "MissingValuePolicy" when componentType == typeof(LevelSurfaceStepProperties) => "높이값이 없는 셀은 보정 후에도 그대로 유지",
            "GridPolicy" when componentType == typeof(LevelSurfaceStepProperties) => "보간이나 Re-grid 없이 원본 행·열 좌표 유지",
            "Polarity" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "인접 셀의 높이 차 방향. 상승·하강 또는 양쪽",
            "MinimumDelta" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "검출에 필요한 최소 높이 차. 원본 높이 단위, 0 초과",
            "CandidatePolicy" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "스캔선마다 조건을 만족하는 인접 셀 쌍 중 높이 차의 절댓값이 가장 큰 한 쌍 선택",
            "PointPolicy" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "선택한 두 셀의 중점을 Edge 검출점으로 사용",
            "MissingValuePolicy" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "높이값이 없는 셀이 포함된 쌍은 제외",
            "BoundaryPolicy" when componentType == typeof(HeightDifferenceEdgeStepProperties) => "레시피에 지정한 사각형 ROI 안에서만 검색",
            "FitMethod" when componentType == typeof(LineFitStepProperties) => "XYZ 좌표에서 고정된 Consensus 규칙으로 Inlier를 선택하고 TLS로 직선을 피팅합니다.",
            "MaximumOrthogonalResidual" when componentType == typeof(LineFitStepProperties) => "환산 전 XYZ 좌표에서 직선까지의 직교 거리 상한. 경계값 포함",
            "MinimumInlierCount" when componentType == typeof(LineFitStepProperties) => "직선 피팅에 필요한 Edge 검출점 중 Inlier 수. 최소 3개",
            "HypothesisPolicy" when componentType == typeof(LineFitStepProperties) => "점 쌍이 256개 이하면 전체 사용. 초과 시 SHA-256을 기준으로 중복 없이 선택",
            "MaximumHypotheses" when componentType == typeof(LineFitStepProperties) => "v1 직선 피팅 후보는 최대 256개로 고정",
            "RefinementPolicy" when componentType == typeof(LineFitStepProperties) => "Inlier 구성이 바뀌지 않을 때까지 재피팅과 재분류를 최대 10회 반복",
            "DirectionPolicy" when componentType == typeof(LineFitStepProperties) => "원본 스캔 축의 양의 방향으로 직선 방향 고정. 열 방향 비교는 +Z, 행 방향 비교는 +X",
            "EndpointPolicy" when componentType == typeof(LineFitStepProperties) => "최종 Inlier를 직선에 투영한 두 끝점 사이의 선분만 표시",
            "PairCountPolicy" when componentType == typeof(LandmarkCorrespondenceStepProperties) => "v1은 직접 지정한 대응점 4쌍만 허용",
            "SourceArtifactPolicy" when componentType == typeof(LandmarkCorrespondenceStepProperties) => "현재 적용된 교점(CornerAnchor) 출력만 입력으로 허용",
            "AffineIndependencePolicy" when componentType == typeof(LandmarkCorrespondenceStepProperties) => "원본 또는 기준의 네 점이 모두 한 평면에 있으면 제외합니다. 이 단계에서는 Affine 행렬을 계산하지 않습니다.",
            "SolvePolicy" when componentType == typeof(XYZAffineSolveStepProperties) => "A1은 양쪽 네 점이 각각 한 평면에 놓이지 않는 대응점 4쌍만 적용. 행별 크기를 반영한 부분 피벗법 사용. 최소제곱법·자동 매칭 제외",
            "ExecutionPolicy" when componentType == typeof(XYZAffineApplyStepProperties) => "v1은 레시피 원본 C3D와 적용된 3D Affine 행렬을 확인한 뒤 좌표가 모두 유한한 점을 한 번씩 변환합니다. 별도 수치 설정 없음",
            "PitchU" when componentType == typeof(RegridHeightMapStepProperties) => "기준 좌표계의 U축 Grid 피치. 0 초과",
            "PitchV" when componentType == typeof(RegridHeightMapStepProperties) => "기준 좌표계의 V축 Grid 피치. 0 초과",
            "MaximumInlierRmse" when componentType == typeof(SurfaceMatchStepProperties) => "표면 Inlier RMSE 상한. 모델·장면 단위로 0 이상. 검색 시 대응 거리는 바뀌지 않습니다.",
            "MinimumEdgeCoverageRatio" when componentType == typeof(SurfaceMatchStepProperties) => "3D Edge Coverage 하한. 표면 Coverage와 자세 검색에는 영향 없음",
            "MaximumEdgeInlierRmse" when componentType == typeof(SurfaceMatchStepProperties) => "3D Edge Inlier RMSE 상한. 모델·장면 단위로 0 이상. 표면 점수와 가중 합산하지 않습니다.",
            "MaximumCorrespondenceDistance" when componentType == typeof(SurfaceMatchStepProperties) => "자세 점수 계산에 쓰는 최근접 샘플의 최대 대응 거리. 모델·장면 단위로 0 초과. 판정용 RMSE 상한과 별개",
            "MaximumCandidateCount" when componentType == typeof(SurfaceMatchStepProperties) => "회전 검색 후보 수의 상한. 초과 시 검색 시작 전 중단",
            "KernelSize" when componentType == typeof(FilterStepProperties) => "3·5·7 셀, 기본 3. 커널이 클수록 노이즈가 줄고 작은 형상이 흐려집니다.",
            "WindowSize" when componentType == typeof(RemoveOutlierPixelsStepProperties) => "3·5·7 셀, 기본값: 3. 중심 셀을 빼고 중앙값을 구합니다.",
            "MaximumAbsoluteDeviation" when componentType == typeof(RemoveOutlierPixelsStepProperties) => "0 초과 · 기본 25(raw-height).\n중앙값 편차가 임계값을 넘으면 제외합니다.",
            "MinimumValidNeighbors" when componentType == typeof(RemoveOutlierPixelsStepProperties) => "1~(커널 크기²−1) 셀, 기본 3. 값이 있는 주변 셀이 이보다 적으면 중심값을 유지합니다.",
            "Method" when componentType == typeof(FilterStepProperties) => "주변 높이의 중앙값으로 노이즈를 줄입니다.",
            "MissingValuePolicy" when componentType == typeof(FilterStepProperties) || componentType == typeof(RemoveOutlierPixelsStepProperties) => "높이값이 없는 셀은 그대로 유지",
            "BoundaryPolicy" when componentType == typeof(FilterStepProperties) || componentType == typeof(RemoveOutlierPixelsStepProperties) => "원본 안에서 값이 있는 주변 셀만 사용합니다.",
            "OutlierPolicy" when componentType == typeof(RemoveOutlierPixelsStepProperties) => "출력에서 이상값 제외",
            "Rule" when componentType == typeof(RemoveOutlierPixelsStepProperties) => "중심 높이와 주변 높이값의 중앙값을 비교합니다.",
            "MinimumThickness" => "입력 높이 단위, 유한한 수. 하한을 포함하며 상한보다 클 수 없습니다.",
            "MaximumThickness" => "입력 높이 단위, 유한한 수. 상한을 포함하며 하한보다 작을 수 없습니다.",
            "MinimumReferenceSampleCount" => "3 이상 정수. 기준면 피팅에 필요한 높이값의 최소 개수입니다.",
            "MinimumMeasurementSampleCount" => "3 이상 정수. 측정 영역에 필요한 높이값의 최소 개수입니다.",
            "MinimumValidSampleCount" => componentType == typeof(ThicknessStepProperties) ? "1 이상 정수. 영역에 필요한 높이값의 최소 개수입니다." : "3 이상 정수. 영역 계산에 필요한 높이값의 최소 개수입니다.",
            "MaximumReferenceFitRms" => "입력 높이 단위, 0.001 이상 · 기본 없음(검사 안 함). 기준 영역이 평면에서 벗어나면 두께 대신 오류를 냅니다.",
            "ExpectedGap" when componentType == typeof(PhysicalEdgeGapFlushStepProperties) => "지정한 비교축의 양의 방향을 기준으로 부호를 정한 간격의 기준값",
            "ExpectedGap" => "첫 영역에서 둘째 영역으로 향하는 간격의 기준값입니다.",
            "GapTolerance" when componentType == typeof(PhysicalEdgeGapFlushStepProperties) => "공차 판정 시 허용 범위는 기준 간격 ± 공차입니다. 경계값 포함",
            "GapTolerance" => "기준 간격 ± 공차. 경계값 포함",
            "ExpectedFlush" when componentType == typeof(PhysicalEdgeGapFlushStepProperties) => "대응 스캔선에서 구한 둘째 표면 높이 − 첫째 표면 높이의 기준값",
            "ExpectedFlush" => "둘째 영역 평균 높이 − 첫 영역 평균 높이의 기준값입니다.",
            "FlushTolerance" when componentType == typeof(PhysicalEdgeGapFlushStepProperties) => "공차 판정 시 허용 범위는 기준 단차 ± 공차입니다. 경계값 포함",
            "FlushTolerance" => "기준 단차 ± 공차. 경계값 포함",
            "ConstructionPolicy" => "지정한 점의 순서로 직선이나 기준면을 정의합니다. 피팅·스냅·보간은 하지 않습니다.",
            "Rows" => "검사 Grid의 셀 행 수. 1 이상 정수",
            "Columns" => "검사 Grid의 셀 열 수. 1 이상 정수",
            "XPitchColumns" => "셀 시작점 사이의 X 피치. 원본 열 수로 입력하며 1 이상 정수입니다.",
            "ZPitchRows" => "셀 시작점 사이의 Z 피치. 원본 행 수로 입력하며 1 이상 정수입니다.",
            "CellWidthColumns" => "셀 하나의 너비. 원본 열 수로 입력하며 1 이상 정수입니다.",
            "CellHeightRows" => "셀 하나의 높이. 원본 행 수로 입력하며 1 이상 정수입니다.",
            "CellShape" => "저장된 검사 ROI 안에 직사각형 Grid 셀을 생성합니다.",
            "MinimumFiniteCoverageRatio" => "0~1 비율, 경계 포함. 값이 있는 셀의 비율이 이 값보다 작으면 기준을 충족하지 않습니다.",
            "MinimumReferenceRelativeMeanRawHeight" => "입력 높이 단위, 유한한 수. 기준 영역 평균을 뺀 셀 평균 높이의 하한입니다.",
            "MaximumReferenceRelativeMeanRawHeight" => "입력 높이 단위, 유한한 수. 기준 영역 평균을 뺀 셀 평균 높이의 상한입니다.",
            "GateMode" => "존재 검사는 값이 있는 셀의 비율과 평균 높이를 확인하고, 충전 높이 검사는 저장된 기준면 조건도 확인합니다.",
            "SelectedRegionIndex" => "0 이상 정수. 적용된 연결 영역 목록의 인덱스입니다.",
            "MinimumMeanHeight" => "입력 높이 단위, 유한한 수. 영역 평균 높이가 하한과 같아도 허용합니다.",
            "MaximumMeanHeight" => "입력 높이 단위, 유한한 수. 영역 평균 높이가 상한과 같아도 허용합니다.",
            "ReferenceSlopeX" => "유한한 수. X 방향의 입력 높이 기울기입니다.",
            "ReferenceSlopeZ" => "유한한 수. Z 방향의 입력 높이 기울기입니다.",
            "ReferenceIntercept" => "입력 높이 단위, 유한한 수. 저장한 기준면의 높이 절편입니다.",
            "MaximumPeakToValley" => "입력 높이 단위, 0 초과. 피팅한 기준면 대비 잔차의 P2V(최대−최소) 상한입니다.",
            "MaximumRms" => "입력 높이 단위, 0 초과. 피팅 기준면에 대한 잔차 RMS 허용값입니다.",
            "MaximumFlatness" => "변환 맵 기준 단위, 0 초과. 기준면까지의 부호 있는 거리에서 P2V(최대−최소)의 상한입니다.",
            "ExpectedDistance" => "변환 맵의 기준 단위, 0 이상. 두 점 사이 XYZ 거리의 기준값입니다.",
            "DistanceTolerance" => "변환 맵 기준 단위, 0 이상. 허용 범위는 기준 XYZ 거리 ± 공차입니다.",
            "ExpectedPlanarWidth" => "변환 맵의 기준 단위, 0 이상. 높이 축 성분을 제외한 두 점 사이 거리의 기준값입니다.",
            "PlanarWidthTolerance" => "변환 맵 기준 단위, 0 이상. 허용 범위는 기준 평면 거리 ± 공차입니다.",
            "ExpectedElevationAngleDegrees" => "도 단위, 유한한 수. 기준 평면에서 높이 축 방향으로 향하는 부호 있는 각도의 기준값입니다.",
            "ElevationAngleToleranceDegrees" => "단위 °, 0 이상. 허용 범위는 기준 높이각 ± 공차입니다.",
            "ExpectedNetVolume" => "기준 좌표계 단위의 세제곱, 유한한 수. 피팅 기준면에 대한 부호 있는 순체적의 기준값입니다.",
            "VolumeTolerance" => "기준 좌표계 단위의 세제곱, 0 이상. 허용 범위는 기준 순체적 ± 공차입니다.",
            "ExpectedWidth" => "변환 맵의 기준 단위, 0 이상. 지정한 행에서 높이값이 있는 첫 셀과 마지막 셀 사이의 폭입니다.",
            "WidthTolerance" => "변환 맵 기준 단위, 0 이상. 허용 범위는 기준 단면 폭 ± 공차입니다.",
            "ExpectedHeightRange" => "변환 맵의 기준 단위, 0 이상. 지정한 행 단면 높이의 최대−최소 기준값입니다.",
            "HeightTolerance" => "변환 맵 기준 단위, 0 이상. 허용 범위는 기준 단면 높이 범위 ± 공차입니다.",
            "MaximumClosestApproachDistance" => "원본 좌표 단위, 0 이상. 두 직선의 XYZ 최근접 거리가 이 값 이하여야 합니다. 실측 환산 전 값입니다.",
            "MinimumAcuteAngleDegrees" => "도 단위, 0~90. 두 직선의 예각이 이 값보다 작으면 제외합니다.",
            "MaximumSupportExtension" => "원본 좌표 단위, 0 이상. 피팅 구간 밖으로 연장할 수 있는 거리이며 0이면 연장하지 않습니다.",
            "MaximumConditionEstimate" => "유한한 상한값을 입력합니다. 원본 확장 행렬의 조건수 추정값(∞ 노름 기준)이 상한을 넘으면 계산을 중단합니다.",
            "ArithmeticResidualWarning" => "기준 좌표 단위의 잔차 경고값. 초과해도 계산 근거로 남기며 검사 OK/NG로 판정하지 않습니다.",
            "MaximumPeakToValleyRawHeight" => "수동 기준면 대비 높이 편차의 P2V(최대−최소) 상한. 입력 높이 단위, 0 초과",
            "OutputRole" => "공백이 아닌 결과 역할 이름. 출력의 의미를 식별합니다.",
            "ResidualPolicy" => "같은 셀의 입력 높이에서 기준면 예측 높이를 뺀 잔차를 사용합니다.",
            "MinimumAbsoluteNormalY" => "0 초과~1. 기준면 법선의 Y 성분이 작으면 높이를 안전하게 예측할 수 없어 제외합니다.",
            "SectionId" => "두 Edge 입력이 공유하는 단면 ID입니다. 서로 다른 단면의 데이터는 함께 쓰지 않습니다.",
            "ComparisonAxis" => "열 또는 행 방향. 지정한 양의 축 방향을 간격의 부호 기준으로 사용합니다.",
            "FirstSurfaceSide" => "첫 번째 Edge에서 측정에 사용할 표면이 있는 쪽을 선택합니다.",
            "SecondSurfaceSide" => "두 번째 Edge에서 측정에 사용할 표면이 있는 쪽을 선택합니다.",
            "SurfaceAggregation" => "양쪽에 높이값이 있는 대응 쌍의 평균으로 단차를 구합니다.",
            "MinimumValidPairCount" => "1 이상 정수. 측정에 필요한 대응 스캔선 쌍의 최소 개수입니다.",
            "MinimumCoverageRatio" when componentType == typeof(RegridHeightMapStepProperties) =>
                "0~1 비율, 경계 포함. 값이 있는 셀의 비율이 이 값보다 작으면 미리보기 결과를 적용할 수 없습니다.",
            "MinimumCoverageRatio" when componentType == typeof(SurfaceMatchStepProperties) =>
                "0~1, 경계 포함. 모델 표면의 Coverage를 판정합니다. 정합 위치는 바뀌지 않습니다.",
            "MinimumCoverageRatio" => "0~1 비율, 경계 포함. 양쪽에 높이값이 있는 스캔선 쌍의 최소 비율입니다.",
            "MaximumResidual" => "입력 단위의 유한한 허용값. 피팅한 Edge의 잔차가 이 값을 넘으면 해당 Edge를 사용할 수 없습니다.",
            "MinimumInlierRatio" => "0~1, 경계 포함. 각 Edge에 필요한 최소 Inlier 비율입니다.",
            "MinimumInlierScanlineSpan" => "피팅한 각 Edge의 Inlier가 걸쳐 있어야 하는 최소 스캔 범위. 단위는 스캔선 수입니다.",
            "AmbiguityPolicy" => "검출 후보가 같거나 비슷하면 모호한 결과로 제외합니다.",
            "AmbiguityEpsilon" => "0 이상 유한한 수. 두 후보를 동률 또는 유사 후보로 판단하는 허용 차이입니다.",
            "ContactAllowed" => "접촉 허용 여부. 허용하지 않으면 간격 0의 접촉 결과를 제외합니다.",
            "ToleranceMode" => "사용하면 기준값±공차로 판정하고, 사용하지 않으면 측정값만 표시합니다.",
            _ => fallback
        };
        var toolId = componentType.Name switch
        {
            nameof(ThicknessStepProperties) => "thickness", nameof(CompletenessGridStepProperties) => "completeness-grid",
            nameof(ConnectedRegionGateStepProperties) => "connected-region-gate", nameof(WarpageStepProperties) => "warpage",
            nameof(PlaneFlatnessStepProperties) => "plane-flatness", nameof(PointPairDimensionsStepProperties) => "point-pair-dimensions",
            nameof(GapFlushStepProperties) => "gap-flush", nameof(VolumeStepProperties) => "volume",
            nameof(CrossSectionDimensionsStepProperties) => "cross-section-dimensions", nameof(DatumPlaneDeviationStepProperties) => "datum-plane-raw-height-deviation",
            nameof(PhysicalEdgeGapFlushStepProperties) => "physical-edge-gap-flush", _ => null
        };
        var defaultValue = toolId is null ? null : ToolWorkbenchToolCatalog.Create().FirstOrDefault(tool => tool.Id == toolId)?.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.DefaultValue;
        return defaultValue is null ? description : description + (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.Korean
            ? $" 기본값: {(defaultValue == "Set explicitly" ? "직접 설정" : defaultValue)}." : $" Default: {defaultValue}.");
    }

    private static string LocalizePropertyName(Type componentType, string name, string fallback) =>
        OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
            ? name switch
            {
                "MinimumAcuteAngleDegrees" => $"{fallback} (°)",
                _ => fallback
            }
            : name switch
            {
                "MiddleRow" => "가운데 행",
                "MiddleColumn" => "가운데 열",
                "TargetHeight" => "보정 기준 높이",
                "AffineIndependencePolicy" => "네 대응점의 평면 여부",
                "ArithmeticResidualWarning" => "계산 잔차 경고 기준",
                "BoundaryPolicy" => "경계 처리",
                "CellAssignment" => "셀 할당",
                "CandidatePolicy" => "검출점 선택",
                "CollisionPolicy" => "같은 셀에 들어온 점 선택",
                "ColumnCount" => "열 수",
                "ClosestApproachPolicy" => "최근접점 처리",
                "ComparisonAxis" => "비교 축",
                "ConstructionPolicy" => "생성 방법",
                "DirectionPolicy" => "직선 방향",
                "DistanceTolerance" => "거리 공차",
                "ElevationAngleToleranceDegrees" => "높이각 공차(°)",
                "EndpointPolicy" => "끝점 결정 방식",
                "ExcludedOperations" => "제외 항목",
                "ExecutionPolicy" => "실행 방식",
                "ExpectedDistance" => "기준 거리",
                "ExpectedElevationAngleDegrees" => "기준 높이각(°)",
                "ExpectedFlush" => "기준 단차",
                "ExpectedGap" => "기준 간격",
                "ExpectedHeightRange" => "기준 높이 범위",
                "ExpectedNetVolume" => "기준 순체적",
                "ExpectedPlanarWidth" => "기준 평면 거리",
                "ExpectedWidth" => "기준 폭",
                "FitMethod" => "피팅 방법",
                "FlushTolerance" => "단차 공차",
                "GapTolerance" => "간격 공차",
                "HeightTolerance" => "높이 범위 공차",
                "HAxisX" => "높이축 X 성분",
                "HAxisY" => "높이축 Y 성분",
                "HAxisZ" => "높이축 Z 성분",
                "HolePolicy" => "값 없는 셀 처리",
                "HypothesisPolicy" => "피팅 후보 선택",
                "KernelSize" => "필터 크기",
                "MaximumClosestApproachDistance" => "최대 최근접 거리",
                "MaximumConditionEstimate" => "조건수 추정값 상한",
                "MaximumFlatness" => "최대 평탄도",
                "MaximumHypotheses" => "최대 피팅 후보 수",
                "MaximumOrthogonalResidual" => "최대 직교 잔차",
                "MaximumPeakToValley" => "최대 P2V",
                "MaximumPeakToValleyRawHeight" => "원본 높이 P2V 상한",
                "MaximumReferenceFitRms" => "기준면 RMS 상한",
                "MaximumRms" => "최대 RMS",
                "MaximumSupportExtension" => "최대 직선 연장 거리",
                "MaximumThickness" => "최대 두께",
                "Method" => "방법",
                "MinimumAbsoluteNormalY" => "법선 Y 성분의 최소 절댓값",
                "MinimumAcuteAngleDegrees" => "최소 예각(°)",
                "MinimumDelta" => "최소 높이 차",
                "MinimumInlierCount" => "최소 Inlier 수",
                "MinimumInlierRatio" => "최소 Inlier 비율",
                "MinimumInlierScanlineSpan" => "최소 Inlier 스캔 범위",
                "MinimumMeasurementSampleCount" => "최소 측정 샘플 수",
                "MinimumReferenceSampleCount" => "최소 기준 샘플 수",
                "MinimumThickness" => "최소 두께",
                "MinimumCoverageRatio" when componentType == typeof(PhysicalEdgeGapFlushStepProperties) => "최소 스캔선 매칭 비율",
                "MinimumCoverageRatio" when componentType == typeof(SurfaceMatchStepProperties) => "최소 표면 Coverage",
                "MinimumCoverageRatio" => "최소 셀 Coverage",
                "MinimumValidSampleCount" => "최소 샘플 수",
                "MissingValuePolicy" => "값 없는 셀 처리",
                "OutputRole" => "출력 이름",
                "OriginX" => "원점 X",
                "OriginY" => "원점 Y",
                "OriginZ" => "원점 Z",
                "OutOfBoundsPolicy" => "범위 밖 처리",
                "PairCountPolicy" => "대응점 쌍 수",
                "ParallelPolicy" => "평행선 처리",
                "Path" => "경로",
                "PlanarWidthTolerance" => "평면 거리 공차",
                "PointPolicy" => "검출점 위치",
                "Polarity" => "극성",
                "PitchU" => "U 피치",
                "PitchV" => "V 피치",
                "ReferenceFrameId" => "기준 좌표계 ID",
                "ReferenceProvenance" => "기준 좌표 출처",
                "ReferenceRevision" => "기준 좌표 버전",
                "ReferenceUnit" => "기준 단위",
                "RefinementPolicy" => "재피팅 방식",
                "ResidualPolicy" => "잔차 계산 방식",
                "RowCount" => "행 수",
                "SolvePolicy" => "계산 방식",
                "SourceArtifactPolicy" => "입력 데이터 조건",
                "SupportPolicy" => "Inlier 투영 구간",
                "UnmappedParameters" => "추가 설정값",
                "UAxisX" => "U축 X 성분",
                "UAxisY" => "U축 Y 성분",
                "UAxisZ" => "U축 Z 성분",
                "VAxisX" => "V축 X 성분",
                "VAxisY" => "V축 Y 성분",
                "VAxisZ" => "V축 Z 성분",
                "VolumeTolerance" => "체적 공차",
                "WidthTolerance" => "폭 공차",
                "DomainPolicy" => "사용 영역",
                "RawSourcePolicy" => "원본 데이터",
                "DetectionSourcePolicy" => "검출 데이터",
                "SelectedRegionIndex" => "선택 영역 인덱스",
                "MaximumInlierRmse" => "표면 Inlier RMSE 상한",
                "MinimumEdgeCoverageRatio" => "최소 Edge Coverage",
                "MaximumEdgeInlierRmse" => "Edge Inlier RMSE 상한",
                "MinimumRotationXDegrees" => "X축 회전 하한(°)",
                "MaximumRotationXDegrees" => "X축 회전 상한(°)",
                "RotationStepXDegrees" => "X축 회전 간격(°)",
                "MinimumRotationYDegrees" => "Y축 회전 하한(°)",
                "MaximumRotationYDegrees" => "Y축 회전 상한(°)",
                "RotationStepYDegrees" => "Y축 회전 간격(°)",
                "MinimumRotationZDegrees" => "Z축 회전 하한(°)",
                "MaximumRotationZDegrees" => "Z축 회전 상한(°)",
                "RotationStepZDegrees" => "Z축 회전 간격(°)",
                "MinimumTranslationX" => "X 이동 하한",
                "MaximumTranslationX" => "X 이동 상한",
                "MinimumTranslationY" => "Y 이동 하한",
                "MaximumTranslationY" => "Y 이동 상한",
                "MinimumTranslationZ" => "Z 이동 하한",
                "MaximumTranslationZ" => "Z 이동 상한",
                "MaximumCorrespondenceDistance" => "최대 대응 거리",
                "MinimumMatchedSampleCount" => "최소 매칭 샘플 수",
                "MaximumCandidateCount" => "최대 후보 수",
                "SectionId" => "측정 구간 ID",
                "FirstSurfaceSide" => "첫 번째 면",
                "SecondSurfaceSide" => "두 번째 면",
                "SurfaceAggregation" => "면 높이 계산",
                "MinimumValidPairCount" => "최소 대응 쌍 수",
                "MaximumResidual" => "최대 잔차",
                "AmbiguityPolicy" => "유사 후보 처리",
                "AmbiguityEpsilon" => "유사 후보 허용 차이",
                "ContactAllowed" => "접촉 허용",
                "ToleranceMode" => "공차 판정",
                "Rows" => "행 수",
                "Columns" => "열 수",
                "XPitchColumns" => "X 피치(열)",
                "ZPitchRows" => "Z 피치(행)",
                "CellWidthColumns" => "셀 너비(열)",
                "CellHeightRows" => "셀 높이(행)",
                "CellShape" => "셀 형상",
                "MinimumFiniteCoverageRatio" => "최소 셀 Coverage",
                "MinimumReferenceRelativeMeanRawHeight" => "기준면 대비 평균 높이 하한",
                "MaximumReferenceRelativeMeanRawHeight" => "기준면 대비 평균 높이 상한",
                "GateMode" => "검사 방법",
                "MinimumMeanHeight" => "평균 높이 하한",
                "MaximumMeanHeight" => "평균 높이 상한",
                "ReferenceSlopeX" => "기준면 X 기울기",
                "ReferenceSlopeZ" => "기준면 Z 기울기",
                "ReferenceIntercept" => "기준면 높이 절편",
                "Threshold" => "높이 임계값",
                "Mode" => "임계값 적용 방향",
                "ComparisonPolicy" => "비교 방법",
                "BackgroundPolicy" => "배경 처리",
                "BackgroundPath" => "배경 파일",
                "BackgroundEntityId" => "배경 데이터 ID",
                "BackgroundByteLength" => "배경 파일 크기(바이트)",
                "BackgroundContentSha256" => "배경 파일 SHA-256",
                "BackgroundWidth" => "배경 너비(열)",
                "BackgroundHeight" => "배경 높이(행)",
                "BackgroundUnit" => "배경 높이 단위",
                "BackgroundFrameId" => "배경 좌표계 ID",
                "SubtractionPolicy" => "높이 차 계산",
                "ZeroDeltaPolicy" => "높이 차가 0인 셀 처리",
                "Rule" => "제거 방법",
                "WindowSize" => "커널 크기",
                "MaximumAbsoluteDeviation" => "편차 임계값",
                "MinimumValidNeighbors" => "값이 있는 주변 셀 수 하한",
                "OutlierPolicy" => "이상값 처리",
                "Connectivity" => "연결 방향",
                "ColumnPitch" => "열 피치",
                "RowPitch" => "행 피치",
                "AreaUnit" => "면적 단위",
                "ReferenceFitPolicy" => "기준면 피팅",
                "LevelingPolicy" => "수평 보정 방법",
                "MaximumReferenceRmsResidual" => "기준면 잔차 RMS 상한",
                "GridPolicy" => "Grid 처리",
                _ => fallback
            };

    private static string LocalizeCategory(string category) =>
        OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
            ? category == "A2 contract" ? "Transform conditions" : category
            : category switch
            {
                "Reference points" => "기준점",
                "Acceptance" => "허용 기준",
                "A3 publish policy" => "결과 적용 조건",
                "A3 reference grid" => "기준 Grid",
                "Execution" => "실행",
                "Geometry" => "형상",
                "Input" => "입력",
                "Measurement" => "측정",
                "Output" => "출력",
                "Policy" => "처리 방법",
                "Solve policy" => "계산 방식",
                "Construction" => "생성 방법",
                "Fixed v1 policy" => "고정 조건",
                "Compatibility" => "추가 설정",
                "Numerical review" => "수치 검토",
                "A2 contract" => "좌표 변환 조건",
                "D-07 contract" => "영역 적용 조건",
                "Region" => "영역",
                "Surface acceptance" => "표면 판정 기준",
                "Edge acceptance" => "Edge 판정 기준",
                "Rotation search (deg)" => "회전 검색(°)",
                "Translation bounds" => "이동 범위",
                "Search guard" => "검색 제한",
                "Identity" => "식별 정보",
                "Edge policy" => "Edge 조건",
                "Support" => "Inlier 조건",
                "Sampling" => "샘플링",
                "Grid layout" => "Grid 배치",
                "Cell geometry" => "셀 형상",
                "Gate" => "판정 기준",
                "Reference surface" => "기준면",
                "Filter" => "필터",
                "Threshold rule" => "임계값 조건",
                "Evidence policy" => "결과 처리",
                "Saved background" => "배경 파일",
                "Outlier rule" => "이상값 제거",
                "Connectivity" => "연결 방향",
                "Coordinates" => "좌표",
                "Leveling" => "수평 보정",
                "Preservation" => "데이터 유지",
                "Edge" => "Edge",
                "Policies" => "처리 방법",
                "Deviation rule" => "높이 차 조건",
                "Fit rule" => "피팅 조건",
                "Corner rule" => "교점 조건",
                "Correspondence policy" => "대응점 조건",
                _ => category
            };

    private static string L(string korean, string english) =>
        OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? english : korean;
}
