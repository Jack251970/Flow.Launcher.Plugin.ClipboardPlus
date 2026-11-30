using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Flow.Launcher.Plugin.ClipboardPlus.Core.Helpers;
using Xunit;

namespace Flow.Launcher.Plugin.ClipboardPlus.Core.Test;

public class ClipboardContentionTests
{
    [Fact]
    public void NativeTextIsNullTerminatedUnicode()
    {
        Assert.Equal(Encoding.Unicode.GetBytes("Synthetic \\ test Ω\0"), NativeClipboard.EncodeText("Synthetic \\ test Ω"));
    }

    [Fact]
    public void EncodesFileDropWithWideHeaderAndDoubleTerminator()
    {
        var paths = new[] { @"C:\synthetic\one.txt", @"C:\synthetic\two.txt" };
        var data = NativeClipboard.EncodeFileDrop(paths);
        Assert.Equal(20u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data));
        Assert.Equal(1u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)));
        Assert.Equal(string.Join("\0", paths) + "\0\0", Encoding.Unicode.GetString(data[20..]));
    }

    [Fact]
    public void RejectsEmptyFileDrop()
    {
        Assert.Throws<ArgumentException>(() => NativeClipboard.EncodeFileDrop(Array.Empty<string>()));
    }

    [Fact]
    public void RtfEncodingPreservesEscapesAndTerminator()
    {
        const string rtf = @"{\rtf1\ansi Synthetic \u937?}";
        Assert.Equal(Encoding.ASCII.GetBytes(rtf + "\0"), NativeClipboard.EncodeRtf(rtf, Encoding.ASCII));
    }

    [Fact]
    public async Task BusyWriteRetriesUntilSuccess()
    {
        int calls = 0;
        var error = await NativeClipboard.WriteWithRetryAsync(() =>
        {
            if (++calls < 3) throw new COMException("Synthetic", NativeClipboard.CantOpen);
            return Task.CompletedTask;
        }, delayMs: 0);
        Assert.Null(error);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task BusyWriteReportsFinalFailure()
    {
        int calls = 0;
        var failure = new COMException("Synthetic", NativeClipboard.CantOpen);
        var result = await NativeClipboard.WriteWithRetryAsync(() =>
        {
            calls++;
            throw failure;
        }, attempts: 3, delayMs: 0);
        Assert.Same(failure, result);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task PermanentWriteFailureIsNotRetried()
    {
        int calls = 0;
        var failure = new InvalidOperationException("Synthetic");
        var result = await NativeClipboard.WriteWithRetryAsync(() =>
        {
            calls++;
            throw failure;
        }, delayMs: 0);
        Assert.Same(failure, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EncodedPngAndDibRoundTripSyntheticPixels()
    {
        await Win32Helper.StartSTATaskAsync(() =>
        {
            var source = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 10, 20, 30, 255 }, 4);
            source.Freeze();
            var (png, dib) = NativeClipboard.EncodeImage(source);
            foreach (var item in new[] { (png, false), (dib, true) })
            {
                var restored = NativeClipboard.TryDecodeImage(item.Item1, item.Item2);
                Assert.NotNull(restored);
                Assert.True(restored.IsFrozen);
                Assert.Equal(1, restored.PixelWidth);
                Assert.Equal(1, restored.PixelHeight);
                var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(restored,
                    System.Windows.Media.PixelFormats.Bgra32, null, 0);
                var pixel = new byte[4];
                converted.CopyPixels(pixel, 4, 0);
                Assert.Equal(new byte[] { 10, 20, 30, 255 }, pixel);
            }
        });
    }

    [Fact]
    public async Task SequenceChangeDuringContentionStopsFurtherAttempts()
    {
        int calls = 0;
        uint sequence = 7;
        var result = await NativeClipboard.ReadWithRetryAsync<string>(() =>
        {
            calls++;
            sequence++;
            throw new COMException("Synthetic", NativeClipboard.CantOpen);
        }, () => sequence, 7, delayMs: 0);
        Assert.Null(result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void InvalidImageDataReturnsNullAndReportsError()
    {
        int? code = null;
        Assert.Null(NativeClipboard.TryDecodeImage(new byte[4], true, value => code = value));
        Assert.NotNull(code);
    }

    [Fact]
    public async Task NonContentionExceptionIsNotRetried()
    {
        int calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => NativeClipboard.ReadWithRetryAsync<string>(() =>
        {
            calls++;
            throw new InvalidOperationException("Synthetic");
        }, () => 7, 7, delayMs: 0));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void WrapsStandardPackedDibAsBmp()
    {
        var dib = new byte[44];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dib, 40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 24);
        var bmp = NativeClipboard.WrapDib(dib);
        Assert.Equal((byte)'B', bmp[0]);
        Assert.Equal((byte)'M', bmp[1]);
        Assert.Equal(54u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(10)));
        Assert.Equal(dib, bmp[14..]);
    }

    [Fact]
    public void RejectsTruncatedDib()
    {
        Assert.Throws<FormatException>(() => NativeClipboard.WrapDib(new byte[4]));
    }

    [Fact]
    public async Task RetriesBusyClipboardAndReturnsExpectedData()
    {
        int calls = 0;
        var result = await NativeClipboard.ReadWithRetryAsync<string>(() =>
        {
            if (++calls < 3) throw new COMException("Synthetic contention", NativeClipboard.CantOpen);
            return Task.FromResult<string?>("synthetic");
        }, () => 7, 7, delayMs: 0);
        Assert.Equal("synthetic", result);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task DoesNotReturnDataFromNewClipboardGeneration()
    {
        uint sequence = 7;
        var result = await NativeClipboard.ReadWithRetryAsync<string>(() =>
        {
            sequence++;
            return Task.FromResult<string?>("new data");
        }, () => sequence, 7, delayMs: 0);
        Assert.Null(result);
    }

    [Fact]
    public async Task StopsAfterBoundedAttempts()
    {
        int calls = 0;
        var result = await NativeClipboard.ReadWithRetryAsync<string>(() =>
        {
            calls++;
            return Task.FromResult<string?>(null);
        }, () => 7, 7, attempts: 3, delayMs: 0);
        Assert.Null(result);
        Assert.Equal(3, calls);
    }
}
