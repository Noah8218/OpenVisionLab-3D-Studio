using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenVisionLab.ThreeD.Data;
using Xunit;

namespace OpenVisionLab.ThreeD.Data.Tests;

public sealed class C3DDerivedRoundTripTests
{
    [Theory]
    [InlineData(127, 129)] // one sample short of a block
    [InlineData(128, 128)]
    [InlineData(129, 128)]
    [InlineData(257, 257)]
    public void ViewerBlocksPreserveWireIdentityAndInspectionCells(int width, int height)
    {
        var path = GetPath("blocks.C3D");
        var token = TestContext.Current.CancellationToken;
        var bytes = MakeGrid(width, height);
        try
        {
            File.WriteAllBytes(path, bytes);
            var expected = Convert.ToHexString(SHA256.HashData(bytes));
            var grid = C3DHeightGrid.Load(path, 55000, token, null);
            var inspection = C3DHeightFieldSnapshot.LoadIdentified(path, "test", "raw-height", "grid", token);
            Assert.Equal(expected, grid.ContentSha256);
            Assert.Equal(expected, inspection.ContentSha256);
            Assert.Equal(bytes.LongLength, grid.SourceByteLength);
            Assert.Equal(inspection.ValidCount, grid.ValidSampleCount);
            AssertDoubleBits(inspection.Values.Span, grid.ReadHeightMapValues());
            foreach (var p in grid.Points)
            {
                var offset = 8 + (p.Row * width + p.Column) * sizeof(float);
                Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset)), BitConverter.SingleToInt32Bits(p.RawValue));
            }
            AssertDoubleBits(inspection.Values.Span, grid.WithMaxRenderedPoints(7).ReadHeightMapValues());
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void ConcurrentViewersShareOneLiveMapWithoutAliasingWritableCopies()
    {
        var grid = LoadDisplayGrid();
        var maps = new ReadOnlyMemory<double>[8];
        Parallel.For(0, maps.Length, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken },
            i => maps[i] = grid.GetSharedHeightMapValues());

        var first = BackingArray(maps[0]);
        Assert.All(maps, map => Assert.Same(first, BackingArray(map)));
        var writable = grid.ReadHeightMapValues();
        Assert.NotSame(first, writable);
        AssertDoubleBits(writable, first);
        GC.Collect();
        Assert.Same(first, BackingArray(grid.GetSharedHeightMapValues()));
    }

    [Fact]
    public void InactiveGridReleasesExpandedMapAndRebuildsExactBitsWithoutReopeningSource()
    {
        var grid = LoadDisplayGrid();
        var expected = grid.ReadHeightMapValues();
        var released = ObserveExpandedMap(grid);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Assert.False(released.TryGetTarget(out _));

        var restored = grid.GetSharedHeightMapValues();
        Assert.True(MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(restored.Span)));
        Assert.Same(BackingArray(restored), BackingArray(grid.GetSharedHeightMapValues()));
    }

    // Keep temporary strong references out of the frame that tests reclamation.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<double[]> ObserveExpandedMap(C3DHeightGrid grid) =>
        new(BackingArray(grid.GetSharedHeightMapValues()));

    private static double[] BackingArray(ReadOnlyMemory<double> values)
    {
        Assert.True(MemoryMarshal.TryGetArray(values, out var segment));
        return segment.Array!;
    }

    private static C3DHeightGrid LoadDisplayGrid()
    {
        var path = GetPath("display.C3D");
        try
        {
            File.WriteAllBytes(path, MakeGrid(257, 257));
            return C3DHeightGrid.Load(path, 100, TestContext.Current.CancellationToken, null);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void CancelDuringBlockReadThenRetryAndRejectTruncatedPayload()
    {
        var path = GetPath("cancel.C3D");
        var bytes = MakeGrid(257, 257);
        using var stop = new CancellationTokenSource();
        var progress = new InlineProgress(stop);
        try
        {
            File.WriteAllBytes(path, bytes);
            Assert.Throws<OperationCanceledException>(() => C3DHeightGrid.Load(path, 100, stop.Token, progress));
            Assert.InRange(progress.Last, 6.0, 64.0);
            var grid = C3DHeightGrid.Load(path, 100, TestContext.Current.CancellationToken, null);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), grid.ContentSha256);
            File.WriteAllBytes(path, bytes[..^1]);
            var error = Assert.Throws<C3DSourceTopologyException>(() => C3DHeightGrid.Load(path));
            Assert.Equal(C3DSourceTopologyReason.PayloadLengthMismatch, error.Reason);
        }
        finally { TryDelete(path); }
    }

    private sealed class InlineProgress(CancellationTokenSource stop) : IProgress<double>
    {
        public double Last { get; private set; }
        public void Report(double value)
        {
            Last = value;
            if (value > 5) stop.Cancel();
        }
    }

    private static byte[] MakeGrid(int width, int height)
    {
        var bytes = new byte[8 + width * height * sizeof(float)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), height);
        for (var i = 0; i < width * height; i++)
        {
            int bits = (i % 16384) switch
            {
                0 => 0x7fc01234, 1 => int.MinValue, 2 => 0, 3 => 0x7f800000, 16383 => unchecked((int)0xff800000),
                _ => BitConverter.SingleToInt32Bits(i % 101 - 50.25f)
            };
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8 + i * sizeof(float)), bits);
        }
        return bytes;
    }

    [Fact]
    public void LegacyFloatEncodingCollisionIsReproducible()
    {
        var first = 1.00000001d;
        var second = 1.00000002d;

        Assert.NotEqual(
            BitConverter.DoubleToInt64Bits(first),
            BitConverter.DoubleToInt64Bits(second));
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(EncodeLegacy(first))),
            Convert.ToHexString(SHA256.HashData(EncodeLegacy(second))));
    }

    [Fact]
    public void DerivedRoundTripPreservesCanonicalValuesIdentityAndMissingMask()
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.round-trip",
            2,
            2,
            [1d, 2d, 3d, 4d]);
        var output = source.CreateDerived(
            "derived.round-trip",
            [1.00000001d, double.NaN, -2.5d, 12345.125d],
            "test:derived-round-trip");
        var path = GetPath("derived-round-trip.C3D");

        try
        {
            output.SaveC3D(path);
            var reloaded = C3DHeightFieldSnapshot.LoadVerified(
                path,
                output.EntityId,
                output.Unit,
                output.FrameId,
                output.ByteLength,
                output.ContentSha256,
                output.Width,
                output.Height,
                TestContext.Current.CancellationToken);

            Assert.Equal(output.ContentSha256, reloaded.ContentSha256);
            Assert.Equal(output.ByteLength, reloaded.ByteLength);
            Assert.Equal(output.ValidCount, reloaded.ValidCount);
            Assert.Equal(output.MissingCount, reloaded.MissingCount);
            AssertDoubleBits(output.Values.Span, reloaded.Values.Span);
            Assert.True(double.IsNaN(reloaded.Values.Span[1]));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void DerivedCollisionConvergesToOneCanonicalLiveValue()
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.collision",
            1,
            1,
            [1d]);
        var first = source.CreateDerived("derived.first", [1.00000001d], "test:first");
        var second = source.CreateDerived("derived.second", [1.00000002d], "test:second");

        Assert.Equal(first.ContentSha256, second.ContentSha256);
        Assert.Equal(
            BitConverter.DoubleToInt64Bits(first.Values.Span[0]),
            BitConverter.DoubleToInt64Bits(second.Values.Span[0]));
    }

    [Fact]
    public void DerivedRejectsValuesThatCannotBeRepresentedByC3D()
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.invalid",
            1,
            1,
            [1d]);

        foreach (var invalid in new[]
        {
            0d,
            double.Epsilon,
            double.MaxValue,
            double.PositiveInfinity,
            double.NegativeInfinity
        })
        {
            Assert.Throws<InvalidDataException>(() =>
                source.CreateDerived("derived.invalid", [invalid], "test:invalid"));
        }
    }

    [Theory]
    [InlineData(null, "frame.c3d-grid-index", "unit")]
    [InlineData("", "frame.c3d-grid-index", "unit")]
    [InlineData("   ", "frame.c3d-grid-index", "unit")]
    [InlineData("raw-height", null, "frameId")]
    [InlineData("raw-height", "", "frameId")]
    [InlineData("raw-height", "   ", "frameId")]
    public void VerifiedLoadRejectsMissingUnitOrFrame(string? unit, string? frameId, string parameterName)
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification("source.metadata", 1, 1, [1d]);
        var path = GetPath("verified-metadata.C3D");
        try
        {
            source.SaveC3D(path);
            var exception = Assert.ThrowsAny<ArgumentException>(() => C3DHeightFieldSnapshot.LoadVerified(
                path,
                source.EntityId,
                unit!,
                frameId!,
                source.ByteLength,
                source.ContentSha256,
                source.Width,
                source.Height,
                TestContext.Current.CancellationToken));
            Assert.Equal(parameterName, exception.ParamName);
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static byte[] EncodeLegacy(double value)
    {
        var bytes = new byte[sizeof(float)];
        BinaryPrimitives.WriteInt32LittleEndian(
            bytes,
            BitConverter.SingleToInt32Bits((float)value));
        return bytes;
    }

    private static void AssertDoubleBits(ReadOnlySpan<double> expected, ReadOnlySpan<double> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            if (double.IsNaN(expected[index]) || double.IsNaN(actual[index]))
            {
                Assert.True(double.IsNaN(expected[index]) && double.IsNaN(actual[index]), $"index={index}");
                continue;
            }

            Assert.Equal(
                BitConverter.DoubleToInt64Bits(expected[index]),
                BitConverter.DoubleToInt64Bits(actual[index]));
        }
    }

    private static string GetPath(string fileName)
    {
        var directory = Path.Combine(Path.GetTempPath(), "OpenVisionLab.ThreeD.Tests", "C3D");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}-{fileName}");
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
