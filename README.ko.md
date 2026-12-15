# OpenVisionLab 3D Studio

[English](README.md) | 한국어

3D 스캔 데이터에서 높이, 단차, 평탄도, 휨을 측정합니다.

기준 시편의 C3D 파일에서 검사 영역(ROI)과 허용 범위를 지정하고 레시피를 저장합니다.
같은 레시피로 여러 파일을 일괄 검사합니다. NG 항목을 선택하면 측정값과 허용 범위를 비교하고 3D 화면에서 측정 위치를 확인할 수 있습니다.

[![CI](https://github.com/Noah8218/OpenVisionLab-3D-Studio/actions/workflows/ci.yml/badge.svg)](https://github.com/Noah8218/OpenVisionLab-3D-Studio/actions/workflows/ci.yml)
![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4) ![.NET](https://img.shields.io/badge/.NET-10-512BD4) [![License](https://img.shields.io/badge/license-Apache--2.0-green)](LICENSE)

![PCB 8장의 일괄 검사 결과와 NG 항목별 측정값](docs/assets/openvisionlab-3d-pcb-lot-inspection.gif)

**검사 예제 · PCB 휨**

같은 레시피로 검사한 8장 중 **5장은 OK, 3장은 NG**입니다.
PCB-A03의 휨(PV)은 **608.48**로 상한 **296**을 넘었습니다. 결과표에서 NG 항목의 측정값과 허용 범위를 비교합니다.
텍스처는 부품의 위치를, 컬러맵은 높이 차이를 보여줍니다.

## 빠른 시작

1. `git clone https://github.com/Noah8218/OpenVisionLab-3D-Studio.git` 실행 후 저장소 폴더로 이동합니다.
2. [3D Studio를 빌드하고 실행합니다](#소스에서-빌드).
3. `Ctrl+O`로 [Thickness Coupon 레시피](3D/Samples/ThicknessCouponV1/inspection-recipe.ov3d-recipe.json)를 열고 `Ctrl+F5`로 패드 8개를 검사합니다. [샘플 C3D 파일](3D/Samples/ThicknessCouponV1/README.md)은 레시피와 같은 폴더에 둡니다.

[Windows 패키지](docs/OPENVISIONLAB_3D_WINDOWS_PACKAGE_QUICK_START.md)에는 .NET 런타임이 포함됩니다. 압축을 풀고 `OpenVisionLab 3D Studio.exe`를 실행하면 됩니다.

## 주요 기능

- **티칭** — Tool 입력을 연결하고 ROI를 지정합니다. 전처리 결과는 원본과 별도로 저장됩니다.
- **측정** — 기준면 대비 높이 차이, 표면의 평탄도와 휨, 두 면 사이의 Gap과 Flush, 체적을 측정합니다.
- **Viewer** — 3D·높이·Profile을 전환하거나 Split에서 같은 위치를 비교합니다.
- **검사 기록** — Run Record에서 파일별 판정, 측정값, 허용 범위를 다시 볼 수 있습니다.

| 검증 메뉴 | 주요 결과 |
| --- | --- |
| [패드 검증](#패드-검증) | 패드별 과검·미검, 3D 위치 |
| [패키지 검사](#패키지-검사) | 범프 높이·직경·Pitch·Bridge |
| [Profile](#profile) | A–B Profile과 3D 좌표 |
| [위치 추종](#위치-추종) | 마크 오차, 이동량, 회전각 |
| [필터 비교](#필터-비교) | 필터 전후 과검·미검 |
| [측정 이력](#측정-이력) | 교정 기간·GR&R·공정능력 |

## 티칭부터 일괄 검사까지

![PCB의 텍스처와 두께, IC 높이, 휨 측정 영역](docs/assets/openvisionlab-3d-pcb-teach.png)

1. 레시피를 열거나 새 레시피에 C3D 파일을 불러옵니다.
2. Tool을 추가하고 입력과 ROI를 지정합니다.
3. 설정을 적용한 뒤 `F5`로 선택한 Tool을 실행합니다.
4. 레시피를 저장하고 검사 목록에 파일을 추가합니다.
5. 검사를 실행하면 결과표에 파일별 판정과 측정값, 상한·하한이 표시됩니다.
6. Run Record를 열어 당시 검사 조건과 결과를 비교합니다.

파일 열기, 설정 변경, 레시피 복원, 화면 전환만으로는 검사나 검증이 시작되지 않습니다.

![PCB-A03의 기판 두께와 휨 측정값, 상한을 표시한 결과표](docs/assets/openvisionlab-3d-pcb-result-ng.png)

## Thickness Coupon 예제

저장소와 Windows 패키지에 포함된 예제입니다. 패드마다 기준 ROI와 측정 ROI가 한 쌍씩 있습니다.

![Thickness Coupon의 패드별 기준 ROI와 측정 ROI](3D/Samples/ThicknessCouponV1/source-height-preview.png)

| 항목 | 설정 |
| --- | --- |
| 높이 맵 | 1280 × 840 |
| 패드 | 4 × 2 배열, 총 8개 |
| 레시피 | Thickness 8단계, 편집 가능한 ROI 16개 |
| ROI 배치 | 같은 패드 안에 기준 ROI와 측정 ROI 배치 |
| 단위 | `raw-height` |

레시피 경로

```text
3D\Samples\ThicknessCouponV1\inspection-recipe.ov3d-recipe.json
```

폴더를 옮길 때는 레시피와 C3D 파일을 함께 옮깁니다.

## Tool 구성

전처리 Tool의 출력을 측정 Tool의 입력에 연결합니다. 전체 레시피를 실행하면 설정한 순서대로 처리됩니다.

| 작업 | Tool | 결과 |
| --- | --- | --- |
| 높이 맵 전처리 | Median, 노이즈 제거, Leveling, 9점 곡면 보정, ROI Crop | 전처리 전후 높이 맵 |
| 표면 휨 | Warpage | ROI 안의 PV와 RMS |
| 두께 | Thickness | 기준면 대비 높이 차이와 방향 |

사용할 수 있는 Tool은 입력 형식과 ROI에 따라 달라집니다. 높이 맵 측정에는 C3D를 사용합니다. Mesh와 Point Cloud는 Viewer에서 열 수 있습니다.

<details>
<summary>검사 기능과 입력 형식</summary>

## 검사 범위

| 구분 | 지원 범위 |
| --- | --- |
| 입력 | C3D 불러오기·취소, Source Quality, 센서 방향 설정 |
| 전처리 | Median, 노이즈 제거, Leveling, ROI Crop. 원본을 유지하고 처리한 높이 맵을 다음 Tool로 전달 |
| 높이 | Thickness, Warpage, Plane Flatness, Height Deviation, Gap/Flush, Volume, 영역별 통계 |
| 형상 | 두 점 사이 거리, Profile, 직선, 평면, Edge, Landmark, Nominal/Actual Mesh 비교, 저장된 Surface Match 결과 |
| 티칭 | 3D와 원본 해상도 높이 이미지에서 사각형·원·다각형 ROI 편집, 미리보기, 적용, 취소, 삭제 |
| 검증 | 기준 판정과 검사 결과 비교, NG 원인 분석, 임계값 조정, Test 시편 재검사 |
| 결과 | ROI 오버레이, 측정값, 보고서, 출력 비교, 매칭 결과, Runner 기록, 개인정보를 제외한 지원 ZIP |
| 레시피 | Tool 순서, 입력, 파라미터, ROI 역할, 출력과 검증 설정 저장·복원 |

다각형 ROI는 외곽선으로 저장됩니다. 내부 셀을 선택하려면 **Grid Polygon Domain**을 사용합니다.
Surface Match는 저장된 결과를 검토하는 용도로만 지원합니다.

Viewer에서 `C3D`를 열면 레시피 입력으로 연결됩니다. `GLB`, `STL`, `LAS`, `LAZ`는 기존 입력을 바꾸지 않고 화면에만 표시합니다.
일반 파일 열기에서는 `.gltf`, OBJ, PCD, XYZ, TIFF, RAW를 지원하지 않습니다.

`raw-height`는 입력 파일에 저장된 높이값입니다. mm 단위로 공차를 적용하려면 먼저 높이값을 교정해야 합니다.

</details>

### 검증 메뉴별 결과

아래 그래프는 예제 데이터의 검사 결과입니다. 높이는 원본값(`raw-height`), 평면 거리는 픽셀(px)로 표시합니다.

#### 패키지 검사

**P4와 P5 사이에서 Bridge 1건**을 검출했습니다. P4를 선택하고 **Bridge → P5**를 누르면 연결된 범프로 이동합니다.
P3에서는 범프를 찾지 못했고, P6에서는 후보 2개가 검출됐습니다.

![P3 범프 누락, P4와 P5 사이의 Bridge, P6의 중복 후보](docs/assets/openvisionlab-3d-bump-map.png)

P1과 P2의 높이는 각각 12와 16입니다. 두 범프 모두 직경은 11.97 px이고 중심 간 Pitch는 48 px입니다.

#### Profile

기준 시편과 비교 시편의 A–B Profile을 겹쳐 봅니다. **다음 제외 구간**을 누르면 높이값이 없는 지점으로 이동합니다.

![A–B Profile 121개 지점 중 33번은 비교 시편만, 59~63번은 두 시편 모두 높이값이 없는 구간](docs/assets/openvisionlab-3d-profile-comparison.png)

32번 지점의 높이는 기준 93.29, 비교 96.29로 차이는 **+3.00**입니다.
33번은 비교 시편에서만, 59~63번은 두 시편 모두에서 높이값이 없어 그래프가 끊깁니다.

#### 위치 추종

**정렬 확인**을 누르면 기준 마크 A와 확인 마크 B의 위치 오차가 표시됩니다.
점선은 기준 ROI, 주황색 실선은 시편의 이동과 회전을 반영한 ROI입니다.

![기준 ROI를 벗어난 점이 이동·회전한 ROI 안에 들어온 결과](docs/assets/openvisionlab-3d-roi-tracking.png)

흰 원으로 표시한 점은 (74, 38)에서 (81, 34)로 이동했습니다. 이동 후 ROI의 평균 높이(48셀)는 **12.73**입니다.

#### 필터 비교

시편 6장의 휨을 필터 적용 전후로 비교했습니다. 그림의 `!`는 기준 판정과 다른 결과입니다.

![원본에서는 노이즈 시편 A03과 B03을 과검했고 두 필터는 찍힘 시편 A02와 B02를 놓침](docs/assets/openvisionlab-3d-filter-results.png)

두 필터 모두 과검을 2건에서 0건으로 줄였습니다. 반면 **A02와 B02**의 폭 1셀짜리 찍힘도 사라져 불량 4건 중 2건을 놓쳤습니다.

#### 패드 검증

Lot 또는 패드 번호로 검사 결과를 검색합니다. 시편 S3의 P1은 평균 두께 **8**로 허용 범위 **7~9** 안에 있어 두께 검사를 통과했습니다.
패드의 기준 라벨은 스크래치로 인한 NG이므로 패드 검증에서는 **미검**으로 집계됩니다.
해당 행에서 **3D**를 열면 측정 ROI를 볼 수 있습니다.

#### 측정 이력

**공정능력**에서 기준 60건과 비교 21건을 분석한 결과는 **Cp 2.6884**, **Cpk 2.3043**입니다.
공정 안정성을 확인하지 못한 경우에는 지수 대신 산출 제외 사유가 표시됩니다.

## Warpage

ROI 안의 높이값으로 기준면을 피팅하고, 기준면 대비 편차를 PV와 RMS로 표시합니다.
PV는 최대 편차에서 최소 편차를 뺀 값입니다.

PCB 예제에서 기준 시편의 PV는 **196.27**으로 상한 **296** 이내입니다. 휨과 비틀림이 있는 기판은 이 상한을 넘습니다.
9점 곡면 보정은 별도의 높이 맵을 생성합니다. 이 예제에서는 보정을 적용하지 않았습니다.

## Thickness

Thickness는 기준 ROI에 피팅한 평면에서 측정 ROI까지의 높이 차이를 H축 방향으로 계산합니다.
부호는 기준면의 어느 쪽에 있는지를 나타냅니다. 측정에는 높이 맵 한 장만 필요합니다.

PCB 예제에서 기판 두께는 테이블을 기준으로, IC 높이는 IC 옆 기판을 기준으로 측정합니다.

| 항목 | 측정값 | 허용 범위 |
| --- | ---: | ---: |
| 기판 두께 | 1709.92 | 1502–1913 |
| IC 높이 | 1403.8 | 1234–1572 |

휨이 있는 PCB-A03의 기판 두께는 **2079.53**으로 상한 **1913**을 넘었습니다.

웨이퍼는 중앙 1곳, 중간 반경 4곳, 대각선 4곳에서 두께를 측정합니다.
각 지점의 기준 ROI는 진공 척 위에 둡니다.

![웨이퍼 두께 측정 예제의 9개 측정 지점과 척 기준 영역](docs/assets/openvisionlab-3d-wafer-teach.png)

정상 웨이퍼는 두께 9개 지점과 Warpage(PV ≤ 56)를 모두 통과합니다.
8장 중 NG 3장은 모두 Warpage 상한을 넘었고, 두께가 허용 범위를 벗어난 지점은 서로 달랐습니다.

- 연삭 함몰 — 중앙 1곳
- 국부 돌출 — 돌출부가 있는 1곳
- 비틀림 — 대각선 양쪽 2곳

**NG 항목만**을 켜면 실패한 단계만 남습니다. 각 단계 첫 행에 판정이 표시되고, Minimum과 Maximum 행에서 범위를 벗어난 값을 찾을 수 있습니다.

![웨이퍼 8장의 검사 결과와 NG 지점별 측정값](docs/assets/openvisionlab-3d-wafer-lot-inspection.gif)

## 3D Viewer와 텍스처

3D·높이·Profile에서 원본과 Tool 결과를 비교합니다. 회전, 이동, 화면 맞춤, 좌표 표시, ROI 오버레이를 지원합니다.
Split에서 높이 맵의 한 점을 우클릭하고 **기준점 고정**을 선택합니다. **X**와 **Y**를 전환하면 그 점을 지나는 행과 열의 높이를 비교할 수 있습니다. 높이값이 없는 구간에서는 그래프가 끊깁니다.
결과표는 소수점 둘째 자리까지 표시하며 계산값과 저장값의 정밀도는 유지됩니다.

C3D를 연 뒤 **색상·높이 표시 → 영상 선택…** 메뉴에서 높이 맵에 정렬된 이미지를 지정합니다.
**텍스처 표시**로 이미지와 컬러맵을 전환하고 **제거**로 이미지를 해제합니다.
같은 레시피와 입력을 다시 열면 이미지 파일을 확인한 뒤 텍스처를 복원합니다.
텍스처를 바꿔도 높이값과 검사 입력은 그대로입니다.

<details>
<summary>Compact 화면</summary>

![Compact 화면의 PCB-A03 검사 결과](docs/assets/openvisionlab-3d-pcb-result-ng-compact.png)

</details>

PCB와 웨이퍼 시연에는 검사 조건별 차이를 보여주기 위해 만든 C3D 예제 파일을 사용했습니다. PCB의 텍스처 밝기는 높이와 무관합니다.
웨이퍼는 단일 픽셀 노이즈가 없는 데이터로, 높이 표시 범위를 10650–10730으로 설정했습니다.
PCB와 웨이퍼 GIF의 커서는 녹화한 포인터 위치에 맞춰 표시했습니다.

시연용 PCB·웨이퍼 파일과 레시피는 저장소에 포함되지 않습니다.
직접 실행할 수 있는 예제는 [Thickness Coupon](3D/Samples/ThicknessCouponV1/README.md)입니다.

## 소스에서 빌드

Windows 10 빌드 19041 이상 또는 Windows 11(x64), Git, PowerShell 5.1 이상이 필요합니다.
.NET SDK 버전은 [global.json](global.json)의 `10.0.300`, `latestFeature` 설정을 따릅니다.
3D Viewer에는 OpenGL을 지원하는 GPU와 드라이버가 필요합니다.

Visual Studio에서 `OpenVisionLab.ThreeDStudio.slnx` 또는 `.sln`을 열고 `OpenVisionLab.ThreeD.Shell`을 시작 프로젝트로 지정합니다.

```powershell
dotnet restore OpenVisionLab.ThreeDStudio.slnx
dotnet build OpenVisionLab.ThreeDStudio.slnx -c Release --no-restore
dotnet run --project src/OpenVisionLab.ThreeD.Shell/OpenVisionLab.ThreeD.Shell.csproj -c Release --no-build
```

저장소의 `third_party`에 필요한 SDK 패키지가 포함되어 있어 별도 SDK 저장소는 필요 없습니다.
패키지 소스는 [NuGet.Config](NuGet.Config), 설치 절차는 [빌드 환경 설정](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md)에 있습니다.

[전체 검증](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#local-paths-and-tests)에는 Python 3.13이 필요합니다. 일반 빌드와 실행에는 필요 없습니다.

<details>
<summary>빌드 환경 점검 및 설치</summary>

설치 상태만 점검하는 명령입니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\setup-development-environment.ps1 -CheckOnly -Scope Build
```

다음 명령은 지정된 `winget` 패키지 ID로 누락된 항목을 설치합니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\setup-development-environment.ps1 -InstallMissing -Scope Build
```

Windows와 NuGet의 경로 길이 제한을 피하려면 저장소를 짧은 경로에 둡니다.
설치 안내에는 NuGet 캐시 경로 설정과 재설치 후 복구 절차도 있습니다.

</details>

[시작 프로젝트 선택](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#start-here)에서 메인 앱과 Viewer 전용 호스트(`src/OpenVisionLab.ThreeDStudio`)의 차이를 설명합니다.

## Windows 패키지 빌드

저장소 루트에서 실행합니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish-windows-app.ps1
```

기본 출력 폴더는 `artifacts\release\openvisionlab-3d-studio-win-x64`입니다.
앱, .NET 런타임, 샘플, 레시피, 사용자 문서, 라이선스 고지, SHA-256 목록이 포함됩니다.
[Windows 패키지 실행 방법](docs/OPENVISIONLAB_3D_WINDOWS_PACKAGE_QUICK_START.md)

## 키보드 단축키

| 단축키 | 동작 |
| --- | --- |
| `Ctrl+N` | 새 레시피 |
| `Ctrl+O` | 레시피 열기 |
| `Ctrl+Shift+O` | C3D 파일 열기 |
| `Ctrl+S` | 레시피 저장 |
| `Ctrl+Shift+S` | 다른 이름으로 레시피 저장 |
| `F5` | 선택한 Tool 실행 |
| `Ctrl+F5` | 현재 레시피 실행 |
| `Enter` | ROI 적용 |
| `Esc` | ROI 편집 취소 |
| `Delete` | 선택한 ROI 또는 레시피 항목 삭제 |

## 문서

**사용자** · [첫 검사](docs/OPENVISIONLAB_3D_USER_TUTORIAL.md) · [샘플 데이터](docs/OPENVISIONLAB_3D_SAMPLE_DATA.md)

**개발자** · [SDK 연동](docs/OPENVISIONLAB_3D_VISION_SDK_PACKAGE_BOUNDARY_20260805.md) · [실행 프로젝트와 Viewer Host](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#start-here) · [문서 목록](docs/README.md)

- [개발·검증 안내](docs/OPENVISIONLAB_3D_SYSTEM_REQUIREMENTS_AND_SETUP.md#local-paths-and-tests)
- [기여 규칙과 버전 관리](AGENTS.md)
- [샘플 출처·고지](3D/PublicSamples/README.md)
- [Source Quality 및 지원 ZIP 내보내기](docs/README.md)

현재 버전: `v0.10.0` · [변경 이력](CHANGELOG.md)

## 0.10.0 주요 변경 사항

- **티칭** — 저장한 검사 단계를 내보낸 뒤 다른 레시피의 ROI에 연결하고 새 파일로 저장합니다.
- **기록** — Thickness나 Warpage에서 NG가 발생한 경우 검사 기록에 저장된 측정 ROI를 원본 C3D에서 확인합니다.
- **Profile** — **Step Height**를 선택하고 A–B 그래프에서 검색 구간과 양쪽 피팅 구간을 드래그합니다. 조건은 A–B 위치와 방향에 맞춰 저장합니다.
- **위치 추종** — 마크 오차로 정렬이 멈췄는지, 기준 셀이 ROI를 벗어났는지 확인합니다.
- **필터 비교** — 원본 C3D에서 라벨 위치의 높이값을 확인하고 필터별로 제외된 지점을 비교합니다.
- **패드 검증** — 검사 결과를 가린 상태에서 패드별 기준 라벨을 작성합니다. 임시 저장한 뒤 이어서 작성할 수 있습니다.

## 사용 시 제한 사항

- 양산 적용 전 실제 시편으로 측정 정확도와 허용 범위를 검증해야 합니다.
- SIFT 레시피를 다른 SDK 버전에서 사용할 때는 기준 시편의 회전각과 허용 범위를 다시 확인합니다.
- 측정 단위는 입력 파일을 따릅니다. 예제의 `raw-height`는 교정된 센서 측정값이 아닙니다.
- Tool을 선택할 때 화면이 잠시 멈출 수 있습니다. 일부 대화상자 복구, 분리 패널, 버튼을 누른 상태의 동작은 추가 검증이 필요합니다.

## OpenVisionLab 프로젝트

| 프로젝트 | 용도 |
| --- | --- |
| [2D Workbench](https://github.com/Noah8218/OpenVisionLab) | 규칙 기반 2D 검사 레시피 |
| [3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) | 3D 검사 티칭, 치수·형상 측정, 반복 검사 |
| [Labeling Studio](https://github.com/Noah8218/OpenVisionLab-Labeling-Studio) | 라벨링·학습·모델 비교 |
| [Machine Studio](https://github.com/Noah8218/OpenVisionLab-Machine-Studio) | 하드웨어 준비 전 머신 시뮬레이션 |
| [Vision SDK](https://github.com/Noah8218/OpenVisionLab-Vision-SDK) | 공통 C# 검사 라이브러리 |

## 라이선스

[Apache License 2.0](LICENSE)에 따라 상업적 사용·수정·재배포가 허용됩니다.
배포물에는 `LICENSE`, [NOTICE](NOTICE), 저작권과 필요한 출처 고지를 유지해야 합니다.
외부 구성 요소에는 각각의 라이선스가 적용됩니다.

```text
This project includes software developed by Noah Choi.
Copyright (c) 2026 Noah Choi.
```
