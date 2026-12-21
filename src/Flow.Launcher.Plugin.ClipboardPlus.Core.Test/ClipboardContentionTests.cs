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

    [Theory]
    [InlineData(1251, "Ж", 1252)]
    [InlineData(1252, "é", 1251)]
    [InlineData(932, "日本", 1252)]
    public void RtfEncodingHonorsDeclaredCodePage(int page, string literal, int fallbackPage)
    {
        var rtf = @"{\rtf1\ansi\ansicpg" + page + " " + literal + @" \u937?}";
        var expected = CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetBytes(rtf + "\0");
        var fallback = CodePagesEncodingProvider.Instance.GetEncoding(fallbackPage)!;
        Assert.Equal(expected, NativeClipboard.EncodeRtf(rtf, fallback));
    }

    [Fact]
    public void RtfEncodingAcceptsNumericControlWordWithoutSpaceDelimiter()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1251Text Ж}";
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        Assert.Equal(encoding.GetBytes(rtf + "\0"), NativeClipboard.EncodeRtf(rtf, Encoding.ASCII));
    }

    [Theory]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    public void RtfEncodingRejectsNonAsciiCompatibleCodePages(int page)
    {
        Assert.Throws<FormatException>(() =>
            NativeClipboard.EncodeRtf(@"{\rtf1\ansi\ansicpg" + page + " text}", Encoding.ASCII));
    }

    [Fact]
    public void RtfEncodingRejectsEmbeddedNull()
    {
        Assert.Throws<FormatException>(() =>
            NativeClipboard.EncodeRtf("{\\rtf1\\ansi A\0B}", Encoding.ASCII));
    }

    [Fact]
    public async Task RtfPlainTextFallbackUsesDeclaredCodePage()
    {
        await Win32Helper.StartSTATaskAsync(() =>
        {
            const string rtf = @"{\rtf1\ansi\ansicpg1251 Ж}";
            Assert.Equal("Ж", Flow.Launcher.Plugin.ClipboardPlus.Core.Utils.StringUtils.ConvertRtfToPlainText(rtf));
        });
    }

    [Theory]
    [InlineData(@"{\rtf1\ansi\ansicpg1251 Ж}", @"{\rtf1\ansi\ansicpg1251 {\uc1\u1046?}}")]
    [InlineData(@"{\rtf1\ansi \uc1\u1046?é}", @"{\rtf1\ansi \uc1\u1046?{\uc1\u233?}}")]
    [InlineData(@"{\rtf1\ansi \uc1\u1046\'3f é}", @"{\rtf1\ansi \uc1\u1046\'3f {\uc1\u233?}}")]
    [InlineData(@"{\rtf1\ansi \uc0\u1046é}", @"{\rtf1\ansi \uc0\u1046{\uc1\u233?}}")]
    [InlineData(@"{\rtf1\ansi \uc1{\uc0\u1046} \u233?Ж}", @"{\rtf1\ansi \uc1{\uc0\u1046} \u233?{\uc1\u1046?}}")]
    [InlineData(@"{\rtf1\ansi \{é\}}", @"{\rtf1\ansi \{{\uc1\u233?}\}}")]
    [InlineData(@"{\rtf1\ansi 😀}", @"{\rtf1\ansi {\uc1\u-10179?\u-8704?}}")]
    [InlineData(@"{\rtf1\ansi é{\pict\bin2 AB}}", @"{\rtf1\ansi é{\pict\bin2 AB}}")]
    public void RtfLiteralNormalizationPreservesControlSyntax(string input, string expected)
    {
        Assert.Equal(expected, Flow.Launcher.Plugin.ClipboardPlus.Core.Utils.StringUtils.NormalizeRtfLiteralUnicode(input));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(33, true)]
    [InlineData(170, true)]
    [InlineData(1400, false)]
    [InlineData(8, false)]
    public void OpenErrorClassificationIsBoundedToContention(int error, bool expected)
    {
        Assert.Equal(expected, NativeClipboard.IsTransientOpenError(error));
    }

    [Fact]
    public void RtfEncodingIgnoresEscapedCodePageInDocumentText()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252 Text \\ansicpg1251 é}";
        Assert.Equal(CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(rtf + "\0"),
            NativeClipboard.EncodeRtf(rtf, Encoding.ASCII));
    }

    [Fact]
    public void RtfEncodingIgnoresNestedCodePage()
    {
        const string rtf = @"{\rtf1\ansi{\*\example \ansicpg1251} é}";
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        Assert.Equal(encoding.GetBytes(rtf + "\0"), NativeClipboard.EncodeRtf(rtf, encoding));
    }

    [Fact]
    public void RtfEncodingRejectsUnrepresentableLiteralInsteadOfCorruptingIt()
    {
        Assert.Throws<EncoderFallbackException>(() =>
            NativeClipboard.EncodeRtf(@"{\rtf1\ansi\ansicpg1252 Ж}", Encoding.ASCII));
    }

    [Fact]
    public void RtfEncodingRejectsUnsupportedCodePage()
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            NativeClipboard.EncodeRtf(@"{\rtf1\ansi\ansicpg99999 text}", Encoding.ASCII));
    }

    [Fact]
    public void BusyWriteRetriesAcquisitionThenTransfersOnce()
    {
        int opens = 0, transfers = 0;
        NativeClipboard.WriteWithRetry(() => ++opens == 3, () => transfers++, delayMs: 0);
        Assert.Equal(3, opens);
        Assert.Equal(1, transfers);
    }

    [Fact]
    public void BusyWriteReportsFinalFailureWithoutTransfer()
    {
        int opens = 0, transfers = 0;
        var error = Assert.Throws<COMException>(() => NativeClipboard.WriteWithRetry(
            () => { opens++; return false; }, () => transfers++, attempts: 3, delayMs: 0));
        Assert.Equal(NativeClipboard.CantOpen, error.HResult);
        Assert.Equal(3, opens);
        Assert.Equal(0, transfers);
    }

    [Fact]
    public void PermanentAcquisitionFailureIsNotRetried()
    {
        int opens = 0;
        var failure = new InvalidOperationException("Synthetic");
        var error = Assert.Throws<InvalidOperationException>(() => NativeClipboard.WriteWithRetry(
            () => { opens++; throw failure; }, () => throw new Exception("Unexpected transfer"), delayMs: 0));
        Assert.Same(failure, error);
        Assert.Equal(1, opens);
    }

    [Fact]
    public void TransferFailureIsNotRetriedEvenWithBusyHResult()
    {
        int opens = 0, transfers = 0;
        var failure = new COMException("Synthetic transfer failure", NativeClipboard.CantOpen);
        var error = Assert.Throws<COMException>(() => NativeClipboard.WriteWithRetry(
            () => { opens++; return true; }, () => { transfers++; throw failure; }, delayMs: 0));
        Assert.Same(failure, error);
        Assert.Equal(1, opens);
        Assert.Equal(1, transfers);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, -1)]
    public void InvalidRetrySettingsDoNotAcquire(int attempts, int delayMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeClipboard.WriteWithRetry(
            () => throw new Exception("Unexpected acquisition"), () => throw new Exception("Unexpected transfer"),
            attempts, delayMs));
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
