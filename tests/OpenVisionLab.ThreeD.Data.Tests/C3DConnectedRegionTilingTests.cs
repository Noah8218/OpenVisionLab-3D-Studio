using System.Collections;
using System.Security.Cryptography;
using System.Text;
using OpenVisionLab.ThreeD.Data;
using Xunit;
using Connectivity = OpenVisionLab.ThreeD.Data.C3DConnectedRegionConnectivity;

namespace OpenVisionLab.ThreeD.Data.Tests;

public sealed class C3DConnectedRegionTilingTests
{
    [Theory]
    [InlineData(8, Connectivity.Four, 222, 206, "92DD1EE7FC301D290A5AD1490B259DE885D83B4474B583A336F7A95D5359C1A4")]
    [InlineData(8, Connectivity.Eight, 222, 195, "1B356201C62226862C98D881D1631BABAD333D2B4AE8886E6FFA3C42B5E87428")]
    [InlineData(218, Connectivity.Four, 5869, 3, "E44EED418F5AF6E58D1995ADC5979C8E0811844BC3257524AA0C6CE1E751B4C2")]
    [InlineData(218, Connectivity.Eight, 5869, 1, "2BC32627053F80544594014DC06E123ED36E32F94940E5B4E82960BD2F61E3BA")]
    public void DeterministicSparseAndDenseMasksMatchIndependentMembership(
        int cutoff, Connectivity connectivity, int selected, int count, string digest)
    {
        const int width = 97, height = 71;
        var mask = Enumerable.Range(0, (width * height + 31) / 32)
            .SelectMany(i => SHA256.HashData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"R03/{i:D4}"))))
            .Take(width * height).Select(value => value < cutoff).ToArray();
        var original = mask.ToArray();
        var token = TestContext.Current.CancellationToken;
        var baseline = C3DConnectedRegionAnalyzer.Analyze(width, height, mask, connectivity, token);
        Assert.True(baseline.Success);
        Assert.Equal(count, baseline.RegionCount);
        Assert.Equal(selected, baseline.ForegroundCellCount);
        // Independent set flood fill, encoded as little-endian component sizes and sorted row-major indices.
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        foreach (var region in baseline.Regions)
        {
            writer.Write(region.CellCount);
            foreach (var cell in region.Cells) writer.Write(cell.Row * width + cell.Column);
        }
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(bytes.ToArray())));
        foreach (var (rows, columns) in new[] { (1, 1), (7, 11), (13, 2), (int.MaxValue, int.MaxValue) })
            Same(baseline, C3DConnectedRegionAnalyzer.AnalyzeTiled(width, height, mask, rows, columns, connectivity, token));
        Assert.Equal(original, mask);
    }

    [Theory]
    [InlineData(Connectivity.Four, 3)]
    [InlineData(Connectivity.Eight, 2)]
    public void SparseCrossAndDiagonalAtPartialCornerKeepGlobalCoordinates(Connectivity connectivity, int regionCount)
    {
        const int width = 2049;
        var mask = new bool[width * width];
        C3DConnectedRegionCell[] cross = [new(1023, 1023), new(1023, 1024), new(1024, 1023), new(1024, 1024)];
        foreach (var cell in cross) mask[cell.Row * width + cell.Column] = true;
        mask[2047 * width + 2047] = true;
        mask[2048 * width + 2048] = true;
        var token = TestContext.Current.CancellationToken;
        var baseline = C3DConnectedRegionAnalyzer.Analyze(width, width, mask, connectivity, token);
        var tiled = C3DConnectedRegionAnalyzer.AnalyzeTiled(width, width, mask, 1024, 1024, connectivity, token);
        Same(baseline, tiled);
        Assert.Equal(regionCount, tiled.RegionCount);
        Assert.Equal(6, tiled.VisitedCellCount);
        Assert.Equal(cross, tiled.Regions[0].Cells);
        Assert.Equal(new C3DConnectedRegionCell(2048, 2048), tiled.Regions[^1].Cells[^1]);
    }

    [Fact]
    public void DenseOutlierMaskMatchesDirectLabelsAcrossSeamsAndResumesAfterCancellation()
    {
        const int width = 4096, height = 2048;
        var foreground = new bool[width * height];
        // Two equal stripes straddle horizontal and vertical 1024-cell seams.
        var indices = new int[4_194_304];
        var count = 0;
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            if (column % 2048 is < 512 or >= 1536) continue;
            var i = row * width + column;
            indices[count++] = i;
            foreground[i] = true;
        }
        var mask = C3DOutlierCellMap.Create(width, height, indices);
        var before = mask.PackedBits.ToArray();
        var token = TestContext.Current.CancellationToken;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            C3DConnectedRegionAnalyzer.AnalyzeOutlierMask(mask, Connectivity.Eight, cancel.Token));

        var direct = C3DConnectedRegionAnalyzer.Analyze(width, height, foreground, Connectivity.Eight, token);
        var actual = C3DConnectedRegionAnalyzer.AnalyzeOutlierMask(mask, Connectivity.Eight, token);
        Assert.Equal(2, actual.RegionCount);
        Assert.Equal(direct.Message, actual.Message);
        Same(direct, actual);
        Assert.True(mask.PackedBits.Span.SequenceEqual(before));
    }

    [Fact]
    public void RejectsBeforeOversizedPayloadAndRecoversAfterCancellationDuringMaskRead()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var mask = new CancellingMask(cancel);
        var large = C3DConnectedRegionAnalyzer.AnalyzeTiled(4097, 4096, mask, 5, 7, cancellationToken: cancel.Token);
        Assert.False(large.Success);
        Assert.Contains("admission limit", large.Message);
        Assert.Empty(large.Regions);
        Assert.Equal(0, mask.Reads);
        Assert.Throws<OperationCanceledException>(() =>
            C3DConnectedRegionAnalyzer.AnalyzeTiled(31, 23, mask, 5, 7, cancellationToken: cancel.Token));
        Assert.True(mask.Reads >= 50);
        var token = TestContext.Current.CancellationToken;
        var recovered = C3DConnectedRegionAnalyzer.AnalyzeTiled(31, 23, mask, 5, 7, cancellationToken: token);
        Assert.Single(recovered.Regions);
        Assert.Equal(mask.Count, recovered.VisitedCellCount);
        Same(C3DConnectedRegionAnalyzer.Analyze(31, 23, mask, cancellationToken: token), recovered);
    }

    [Fact]
    public void EmptyMaskAndInvalidTileOrInputRemainDistinct()
    {
        var mask = new bool[15];
        var token = TestContext.Current.CancellationToken;
        var empty = C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 3, mask, 2, 2, cancellationToken: token);
        Assert.True(empty.Success);
        Assert.Empty(empty.Regions);
        Assert.False(C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 3, mask, 0, 2, cancellationToken: token).Success);
        Assert.False(C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 3, mask, 1, -1, cancellationToken: token).Success);
        Assert.False(C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 4, mask, 1, 1, cancellationToken: token).Success);
        Assert.False(C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 3, mask, 1, 1, (Connectivity)99, token).Success);
        Assert.False(C3DConnectedRegionAnalyzer.AnalyzeTiled(5, 3, null, 1, 1, cancellationToken: token).Success);
    }

    private static void Same(C3DConnectedRegionAnalysis expected, C3DConnectedRegionAnalysis actual)
    {
        Assert.True(expected.Success);
        Assert.True(actual.Success, actual.Message);
        Assert.Equal(expected.ForegroundCellCount, actual.ForegroundCellCount);
        Assert.Equal(expected.VisitedCellCount, actual.VisitedCellCount);
        Assert.Equal(expected.RegionCount, actual.RegionCount);
        foreach (var (full, tile) in expected.Regions.Zip(actual.Regions))
        {
            Assert.Equal((full.Index, full.SeedRow, full.SeedColumn), (tile.Index, tile.SeedRow, tile.SeedColumn));
            Assert.Equal((full.MinimumRow, full.MinimumColumn, full.MaximumRow, full.MaximumColumn),
                (tile.MinimumRow, tile.MinimumColumn, tile.MaximumRow, tile.MaximumColumn));
            Assert.Equal(full.Cells, tile.Cells);
        }
    }

    private sealed class CancellingMask(CancellationTokenSource cancel) : IReadOnlyList<bool>
    {
        public int Count => 31 * 23;
        public int Reads { get; private set; }
        public bool this[int index]
        {
            get
            {
                if (++Reads == 50) cancel.Cancel();
                return true;
            }
        }

        public IEnumerator<bool> GetEnumerator() => Enumerable.Range(0, Count).Select(i => this[i]).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
