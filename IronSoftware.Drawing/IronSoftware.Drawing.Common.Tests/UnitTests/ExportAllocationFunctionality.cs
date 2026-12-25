using FluentAssertions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;
using Image = SixLabors.ImageSharp.Image;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>
    /// Exporting a bitmap cast from a decoded ImageSharp image (as IronPdf's PdfDocument.ToBitmap returns its pages) to
    /// a format other than its own must not first encode the whole image as BMP just to detect its current format
    /// (IronUniversalBenchmarks#643).
    /// </summary>
    public class ExportAllocationFunctionality : Compare
    {
        // A US Letter page at 96 dpi, as ToBitmap(96) renders it.
        private const int PageWidth = 816;
        private const int PageHeight = 1056;

        public ExportAllocationFunctionality(ITestOutputHelper output) : base(output)
        {
        }

        private static Image<Rgb24> NewPage()
        {
            var image = new Image<Rgb24>(PageWidth, PageHeight);
            image.ProcessPixelRows(rows =>
            {
                for (int y = 0; y < rows.Height; y++)
                {
                    Span<Rgb24> row = rows.GetRowSpan(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = new Rgb24((byte)x, (byte)y, (byte)(x ^ y));
                    }
                }
            });
            return image;
        }

#if NET
        [FactWithAutomaticDisplayName]
        public void ExportBytes_Png_of_a_cast_image_allocates_less_than_its_raw_pixels()
        {
            // Warm up the encoder path once.
            using (Image<Rgb24> warm = NewPage())
            {
                ((AnyBitmap)warm).ExportBytes(AnyBitmap.ImageFormat.Png, 100);
            }

            using Image<Rgb24> page = NewPage();
            AnyBitmap bitmap = page;

            long before = GC.GetAllocatedBytesForCurrentThread();
            byte[] png = bitmap.ExportBytes(AnyBitmap.ImageFormat.Png, 100);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Console.WriteLine($"ExportBytes(Png) allocated {allocated:N0} bytes for {png.Length:N0} bytes of PNG");

            // Before the fix, the format check alone encoded a 32-bit BMP (816 x 1056 x 4 bytes) through a growing
            // MemoryStream and copied it out: over 10 MB. Encoding the PNG itself needs far less than the raw pixels.
            allocated.Should().BeLessThan((long)PageWidth * PageHeight * 3);
        }
#endif

        [FactWithAutomaticDisplayName]
        public void ExportBytes_Png_of_a_cast_image_keeps_every_pixel()
        {
            using Image<Rgb24> page = NewPage();
            AnyBitmap bitmap = page;

            byte[] png = bitmap.ExportBytes(AnyBitmap.ImageFormat.Png, 100);

            Image.DetectFormat(png).Should().Be(PngFormat.Instance);
            using Image<Rgb24> decoded = Image.Load<Rgb24>(png);
            decoded.Width.Should().Be(PageWidth);
            decoded.Height.Should().Be(PageHeight);
            for (int y = 0; y < PageHeight; y += 97)
            {
                for (int x = 0; x < PageWidth; x += 89)
                {
                    decoded[x, y].Should().Be(page[x, y]);
                }
            }
        }

        [FactWithAutomaticDisplayName]
        public void A_cast_image_still_reports_and_exports_bmp_as_its_own_format()
        {
            using Image<Rgb24> page = NewPage();
            AnyBitmap bitmap = page;

            // The same-format pass-through still applies: Bmp and Default both return the bytes Binary holds.
            byte[] bmp = bitmap.ExportBytes(AnyBitmap.ImageFormat.Bmp, 100);
            byte[] asDefault = bitmap.ExportBytes();
            byte[] raw = bitmap.GetBytes();

            Image.DetectFormat(bmp).Should().Be(BmpFormat.Instance);
            bmp.Should().Equal(raw);
            asDefault.Should().Equal(raw);
            bitmap.GetImageFormat().Should().Be(AnyBitmap.ImageFormat.Bmp);
        }

        [FactWithAutomaticDisplayName]
        public void Exporting_an_encoded_bitmap_to_its_own_format_returns_the_original_bytes()
        {
            using Image<Rgb24> page = NewPage();
            byte[] original = ((AnyBitmap)page).ExportBytes(AnyBitmap.ImageFormat.Png, 100);
            var fromPng = AnyBitmap.FromBytes(original);

            fromPng.ExportBytes(AnyBitmap.ImageFormat.Png, 100).Should().Equal(original);
        }
        [FactWithAutomaticDisplayName]
        public void An_edited_FromTiffFile_bitmap_exports_as_tiff_to_a_stream_that_cannot_seek()
        {
            AnyBitmap bitmap = AnyBitmap.FromTiffFile(GetRelativeFilePath("IRON-274-39065.tif"));
            bitmap.SetPixel(0, 0, Color.Red);

            using var target = new MemoryStream();
            using (var forwardOnly = new ForwardOnlyStream(target))
            {
                bitmap.ExportStream(forwardOnly, AnyBitmap.ImageFormat.Tiff);
            }

            byte[] written = target.ToArray();
            Image.DetectFormat(written).Should().Be(SixLabors.ImageSharp.Formats.Tiff.TiffFormat.Instance);
            written.Should().Equal(bitmap.GetBytes());
        }

        [FactWithAutomaticDisplayName]
        public void An_edited_FromTiffFile_bitmap_exports_as_tiff_after_the_existing_content_of_a_stream()
        {
            AnyBitmap bitmap = AnyBitmap.FromTiffFile(GetRelativeFilePath("IRON-274-39065.tif"));
            bitmap.SetPixel(0, 0, Color.Red);
            byte[] prefix = new byte[100];
            for (int i = 0; i < prefix.Length; i++)
            {
                prefix[i] = (byte)(i + 1);
            }

            using var target = new MemoryStream();
            target.Write(prefix, 0, prefix.Length);
            bitmap.ExportStream(target, AnyBitmap.ImageFormat.Tiff);

            byte[] expectedTiff = bitmap.GetBytes();
            target.Position.Should().Be(prefix.Length + expectedTiff.Length);
            target.Length.Should().Be(prefix.Length + expectedTiff.Length);
            byte[] all = target.ToArray();
            all.Take(prefix.Length).Should().Equal(prefix);
            all.Skip(prefix.Length).Should().Equal(expectedTiff);
        }

        [FactWithAutomaticDisplayName]
        public void An_edited_png_bitmap_exports_its_change_to_png()
        {
            using Image<Rgb24> page = NewPage();
            byte[] original = ((AnyBitmap)page).ExportBytes(AnyBitmap.ImageFormat.Png, 100);
            AnyBitmap bitmap = AnyBitmap.FromBytes(original);
            bitmap.GetPixel(10, 20).R.Should().NotBe(255);

            bitmap.SetPixel(10, 20, Color.Red);
            byte[] png = bitmap.ExportBytes(AnyBitmap.ImageFormat.Png, 100);

            Image.DetectFormat(png).Should().Be(PngFormat.Instance);
            png.Should().NotEqual(original);
            AnyBitmap reloaded = AnyBitmap.FromBytes(png);
            Color changed = reloaded.GetPixel(10, 20);
            changed.R.Should().Be(255);
            changed.G.Should().Be(0);
            changed.B.Should().Be(0);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData(AnyBitmap.ImageFormat.Png)]
        [InlineData(AnyBitmap.ImageFormat.Tiff)]
        [InlineData(AnyBitmap.ImageFormat.Gif)]
        [InlineData(AnyBitmap.ImageFormat.Jpeg)]
        [InlineData(AnyBitmap.ImageFormat.Bmp)]
        [InlineData(AnyBitmap.ImageFormat.Default)]
        public void Exporting_a_disposed_bitmap_throws_InvalidOperationException(AnyBitmap.ImageFormat format)
        {
            using Image<Rgb24> page = NewPage();
            AnyBitmap bitmap = page;
            bitmap.Dispose();

            Action export = () => bitmap.ExportBytes(format, 100);

            export.Should().ThrowExactly<InvalidOperationException>();
        }

#if !NET48
        // The ImageSharp builds share the cast image (net48's SkiaSharp build copies it, so disposing the source has
        // no effect there).
        [TheoryWithAutomaticDisplayName]
        [InlineData(AnyBitmap.ImageFormat.Png)]
        [InlineData(AnyBitmap.ImageFormat.Tiff)]
        [InlineData(AnyBitmap.ImageFormat.Gif)]
        [InlineData(AnyBitmap.ImageFormat.Jpeg)]
        [InlineData(AnyBitmap.ImageFormat.Bmp)]
        public void Exporting_a_bitmap_whose_source_image_was_disposed_throws_ObjectDisposedException(AnyBitmap.ImageFormat format)
        {
            Image<Rgb24> page = NewPage();
            AnyBitmap bitmap = page;
            page.Dispose();

            Action export = () => bitmap.ExportBytes(format, 100);

            export.Should().ThrowExactly<ObjectDisposedException>();
        }
#endif

        /// <summary>A stream that can only be written forwards, as an HTTP response body.</summary>
        private sealed class ForwardOnlyStream : Stream
        {
            private readonly Stream _inner;

            public ForwardOnlyStream(Stream inner)
            {
                _inner = inner;
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        }
    }
}
