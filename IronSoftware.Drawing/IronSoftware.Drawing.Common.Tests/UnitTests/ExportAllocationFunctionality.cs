using FluentAssertions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using System;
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
    }
}
