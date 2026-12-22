using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>Malformed or awkward input must fail (or succeed) promptly, never hang or corrupt memory.</summary>
    public class DecoderSafetyFunctionality : TestsBase
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        public DecoderSafetyFunctionality(ITestOutputHelper output) : base(output)
        {
        }

        [FactWithAutomaticDisplayName]
        public void Png_WithOverflowingDimensions_IsRejected()
        {
            // 65536 x 65537 wraps to 65536 in 32-bit width * height; the IDAT is truncated.
            byte[] png = BuildPng(65536, 65537, bitDepth: 8, colorType: 6, palette: null, rawRows: new byte[64]);

            // AnyBitmap decodes lazily, so read Width to force the decode.
            Task task = Task.Run(() => Assert.ThrowsAny<Exception>(() => AnyBitmap.FromBytes(png).Width));

            Assert.True(task.Wait(Timeout), "Decoding an oversized PNG did not finish.");
            task.GetAwaiter().GetResult();
        }

        // A PNG cut short must fail to load on every target. ImageSharp (netstandard2.0, .NET 8) rejects it; the .NET
        // Framework build decodes with SkiaSharp, which returned the readable rows as a partial image instead, so a
        // caller such as IronOcr got partial OCR text from a broken file (IronOcr 2027.1 RC, finding F-1).
        [TheoryWithAutomaticDisplayName]
        [InlineData("24_bit.png", 3)]
        [InlineData("24_bit.png", 2)]
        [InlineData("32_bit_transparent.png", 3)]
        [InlineData("2_bit.png", 2)]
        public void TruncatedPng_IsRejected(string file, int keepOneIn)
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath(file));
            byte[] truncated = png.Take(png.Length / keepOneIn).ToArray();

            // AnyBitmap decodes lazily, so read Width to force the decode.
            Assert.Throws<NotSupportedException>(() => AnyBitmap.FromBytes(truncated).Width);
        }

        [FactWithAutomaticDisplayName]
        public void TruncatedPng_IsRejected_FromFile()
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath("24_bit.png"));
            string path = Path.Combine(Path.GetTempPath(), $"truncated-{Guid.NewGuid():N}.png");
            File.WriteAllBytes(path, png.Take(png.Length / 3).ToArray());
            try
            {
                Assert.Throws<NotSupportedException>(() => AnyBitmap.FromFile(path).Width);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // The SkiaSharp casts decode the original bytes themselves, so they need the same rule as loading.
        [TheoryWithAutomaticDisplayName]
        [InlineData("24_bit.png", 3)]
        [InlineData("32_bit_transparent.png", 3)]
        [InlineData("2_bit.png", 2)]
        public void TruncatedPng_CastToSkiaSharp_IsRejected(string file, int keepOneIn)
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath(file));
            byte[] truncated = png.Take(png.Length / keepOneIn).ToArray();

            Assert.Throws<NotSupportedException>(() => { using SKBitmap bitmap = AnyBitmap.FromBytes(truncated); });
            Assert.Throws<NotSupportedException>(() => { using SKImage image = AnyBitmap.FromBytes(truncated); });
        }

        // The end chunk does not prove that the image data before it is complete.
        [TheoryWithAutomaticDisplayName]
        [InlineData("24_bit.png")]
        [InlineData("32_bit_transparent.png")]
        [InlineData("2_bit.png")]
        public void PngWithMissingDataAndEndChunk_IsRejected(string file)
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath(file));
            byte[] damaged = png.Take(png.Length / 2).Concat(png.Skip(png.Length - 12)).ToArray();

            Assert.Throws<NotSupportedException>(() => AnyBitmap.FromBytes(damaged).Width);
            Assert.Throws<NotSupportedException>(() => { using SKBitmap bitmap = AnyBitmap.FromBytes(damaged); });
            Assert.Throws<NotSupportedException>(() => { using SKImage image = AnyBitmap.FromBytes(damaged); });
        }

        // A PNG that only lost its end chunk still has every pixel, so the completeness check must let it through.
        [FactWithAutomaticDisplayName]
        public void PngWithoutEndChunk_CastToSkiaSharp_StillLoads()
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath("24_bit.png"));
            using SKBitmap expected = SKBitmap.Decode(png);

            using SKBitmap bitmap = AnyBitmap.FromBytes(png.Take(png.Length - 12).ToArray());

            Assert.Equal(expected.Bytes, bitmap.Bytes);
        }

        // A complete image must still give exactly what SKBitmap.Decode gives, including the colour space.
        [TheoryWithAutomaticDisplayName]
        [InlineData("24_bit.png")]
        [InlineData("32_bit_transparent.png")]
        [InlineData("2_bit.png")]
        [InlineData("DW-26 Png300Input.png")] // iCCP profile
        [InlineData("DW-26 Png96Input.png")] // sRGB + gAMA
        [InlineData("DW-26 Jpg300Input.jpg")]
        [InlineData("animated_qr.gif")]
        public void CompleteImage_CastToSkiaSharp_MatchesSkiaSharpDecode(string file)
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath(file));
            using SKBitmap expected = SKBitmap.Decode(png);

            using SKBitmap bitmap = AnyBitmap.FromBytes(png);
            using SKImage image = AnyBitmap.FromBytes(png);

            Assert.Equal(expected.Info, bitmap.Info);
            Assert.Equal(expected.Bytes, bitmap.Bytes);
            Assert.Equal(expected.Width, image.Width);
            Assert.Equal(expected.Height, image.Height);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData("DW-26 Jpg300Input.jpg", 2550, 3300)]
        [InlineData("animated_qr.gif", 250, 275)]
        public void TruncatedJpegOrGif_CastToSkiaSharp_StillLoads(string file, int width, int height)
        {
            byte[] image = File.ReadAllBytes(GetRelativeFilePath(file));

            using SKBitmap bitmap = AnyBitmap.FromBytes(image.Take(image.Length / 2).ToArray());

            Assert.Equal(width, bitmap.Width);
            Assert.Equal(height, bitmap.Height);
        }

        // ImageSharp decodes the readable part of a truncated JPEG or GIF on every target, and so does SkiaSharp, so
        // these still load (as they always have) - only PNG is rejected.
        [TheoryWithAutomaticDisplayName]
        [InlineData("DW-26 Jpg300Input.jpg", 2550, 3300)]
        [InlineData("animated_qr.gif", 250, 275)]
        public void TruncatedJpegOrGif_StillLoads(string file, int width, int height)
        {
            byte[] image = File.ReadAllBytes(GetRelativeFilePath(file));
            var bitmap = AnyBitmap.FromBytes(image.Take(image.Length / 2).ToArray());

            Assert.Equal(width, bitmap.Width);
            Assert.Equal(height, bitmap.Height);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData(false)]
        [InlineData(true)]
        public void OneBitPalettePng_RedactedWithAnotherColor_SavesAsPng(bool transparent)
        {
            const int size = 8;
            // Palette: black, white (+ transparent). Left half index 0, right half index 1.
            byte[] palette = { 0, 0, 0, 255, 255, 255 };
            byte rowBits = 0x0F; // 0000 1111 -> 4 black, 4 white
            byte[] rows = Enumerable.Range(0, size).SelectMany(_ => new byte[] { 0, rowBits }).ToArray();
            byte[] png = BuildPng(size, size, bitDepth: 1, colorType: 3, palette, rows, transparent ? new byte[] { 0 } : null);

            Task<byte[]> task = Task.Run(() =>
            {
                var source = AnyBitmap.FromBytes(png, true);
                var redacted = source.Redact(new Rectangle(2, 2, 4, 4), transparent ? Color.White : Color.Red);
                return redacted.ExportBytes(AnyBitmap.ImageFormat.Png);
            });

            Assert.True(task.Wait(Timeout), "Re-encoding a redacted 1-bit palette PNG did not finish.");
            var reloaded = AnyBitmap.FromBytes(task.Result);
            Assert.Equal(size, reloaded.Width);
            Assert.Equal(size, reloaded.Height);

            // The content must survive quantisation to the 1-bit palette: the untouched white column stays white
            // and, where it is opaque, the untouched black column stays dark (not one flat colour).
            Color white = reloaded.GetPixel(7, 0);
            Assert.Equal(Color.White.ToArgb(), white.ToArgb());
            Color left = reloaded.GetPixel(0, 0);
            if (transparent)
            {
                Assert.Equal(0, left.A);
            }
            else
            {
                Assert.True(left.R < 128 && left.G < 128 && left.B < 128, $"Expected a dark pixel at (0,0), got {left}.");
            }
        }

        private static byte[] BuildPng(int width, int height, byte bitDepth, byte colorType, byte[] palette, byte[] rawRows, byte[] transparency = null)
        {
            using var output = new MemoryStream();
            output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

            var ihdr = new byte[13];
            WriteInt32BE(ihdr, 0, width);
            WriteInt32BE(ihdr, 4, height);
            ihdr[8] = bitDepth;
            ihdr[9] = colorType;
            WriteChunk(output, "IHDR", ihdr);
            if (palette != null)
            {
                WriteChunk(output, "PLTE", palette);
            }

            if (transparency != null)
            {
                WriteChunk(output, "tRNS", transparency);
            }

            WriteChunk(output, "IDAT", Zlib(rawRows));
            WriteChunk(output, "IEND", Array.Empty<byte>());
            return output.ToArray();
        }

        private static byte[] Zlib(byte[] data)
        {
            using var compressed = new MemoryStream();
            compressed.WriteByte(0x78);
            compressed.WriteByte(0x9C);
            using (var deflate = new DeflateStream(compressed, CompressionMode.Compress, true))
            {
                deflate.Write(data, 0, data.Length);
            }

            uint a = 1, b = 0;
            foreach (byte value in data)
            {
                a = (a + value) % 65521;
                b = (b + a) % 65521;
            }

            var adler = new byte[4];
            WriteInt32BE(adler, 0, unchecked((int)((b << 16) | a)));
            compressed.Write(adler, 0, 4);
            return compressed.ToArray();
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            var header = new byte[8];
            WriteInt32BE(header, 0, data.Length);
            Encoding.ASCII.GetBytes(type, 0, 4, header, 4);
            stream.Write(header, 0, 8);
            stream.Write(data, 0, data.Length);
            var crc = new byte[4];
            WriteInt32BE(crc, 0, unchecked((int)Crc32(header.Skip(4).Concat(data).ToArray())));
            stream.Write(crc, 0, 4);
        }

        private static void WriteInt32BE(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static uint Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte value in data)
            {
                crc ^= value;
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
                }
            }

            return ~crc;
        }
    }
}
