using BitMiracle.LibTiff.Classic;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>
    /// Reading the resolution of PNG (pHYs, pixels per metre) and TIFF (XResolution + ResolutionUnit) files
    /// back through <see cref="AnyBitmap.HorizontalResolution"/> must give the DPI the file was written with.
    /// </summary>
    public class ResolutionReadbackFunctionality : TestsBase
    {
        public ResolutionReadbackFunctionality(ITestOutputHelper output) : base(output)
        {
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData(2835, 72)]   // 72 DPI as written by GDI+, Photoshop, etc. (72.009 DPI)
        [InlineData(3780, 96)]   // 96.012 DPI
        [InlineData(11811, 300)] // 299.9994 DPI
        [InlineData(23622, 600)]
        public void Png_PixelsPerMeter_ReadsBackAsNearestDpi(int pixelsPerMeter, double expectedDpi)
        {
            byte[] png = WithPhys(new AnyBitmap(8, 8, Color.White).ExportBytes(AnyBitmap.ImageFormat.Png), pixelsPerMeter);

            var bitmap = AnyBitmap.FromBytes(png);

            Assert.Equal(expectedDpi, bitmap.HorizontalResolution.Value, 3);
            Assert.Equal(expectedDpi, bitmap.VerticalResolution.Value, 3);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData(400.0, ResUnit.INCH, 400)]
        [InlineData(157.48, ResUnit.CENTIMETER, 400)]
        [InlineData(118.11, ResUnit.CENTIMETER, 300)]
        [InlineData(72.0, ResUnit.INCH, 72)]
        public void Tiff_ResolutionUnit_IsHonoured(double resolution, ResUnit unit, double expectedDpi)
        {
            byte[] tiff = CreateTiff(resolution, unit);

            var bitmap = AnyBitmap.FromBytes(tiff);

            Assert.Equal(expectedDpi, bitmap.HorizontalResolution.Value, 3);
            Assert.Equal(expectedDpi, bitmap.VerticalResolution.Value, 3);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData(157.48, ResUnit.CENTIMETER, 400)]
        [InlineData(37.795, ResUnit.CENTIMETER, 96)]
        [InlineData(300.0, ResUnit.INCH, 300)]
        public void MultiPageTiff_ResolutionUnit_IsHonoured(double resolution, ResUnit unit, double expectedDpi)
        {
            byte[] tiff = CreateTiff(resolution, unit, pages: 2);

            var bitmap = AnyBitmap.FromBytes(tiff);

            Assert.Equal(2, bitmap.FrameCount);
            foreach (AnyBitmap frame in bitmap.GetAllFrames)
            {
                Assert.Equal(expectedDpi, frame.HorizontalResolution.Value, 3);
                Assert.Equal(expectedDpi, frame.VerticalResolution.Value, 3);
            }
        }

        [FactWithAutomaticDisplayName]
        public void CreateMultiFrameTiff_FromPixelsPerMeterSource_ReadsBackSameDpi()
        {
            // A BMP stores pixels per metre (3779 = 96 DPI); the multi-frame TIFF writer stores it per centimetre.
            byte[] bmp = new AnyBitmap(20, 10, Color.Red).ExportBytes(AnyBitmap.ImageFormat.Bmp);
            WriteInt32LE(bmp, 38, 3779);
            WriteInt32LE(bmp, 42, 3779);
            using var frame = AnyBitmap.FromBytes(bmp);
            Assert.Equal(96, frame.HorizontalResolution.Value, 3);

            byte[] tiff = AnyBitmap.CreateMultiFrameTiffBytes(new[] { frame, frame });

            var reloaded = AnyBitmap.FromBytes(tiff);
            foreach (AnyBitmap page in reloaded.GetAllFrames)
            {
                Assert.Equal(96, page.HorizontalResolution.Value, 3);
                Assert.Equal(96, page.VerticalResolution.Value, 3);
            }
        }

        private static void WriteInt32LE(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static byte[] CreateTiff(double resolution, ResUnit unit, int pages = 1)
        {
            const int width = 4, height = 4;
            using var stream = new MemoryStream();
            using (Tiff tiff = Tiff.ClientOpen("in-memory", "w", stream, new TiffStream()))
            {
                for (int page = 0; page < pages; page++)
                {
                tiff.SetField(TiffTag.IMAGEWIDTH, width);
                tiff.SetField(TiffTag.IMAGELENGTH, height);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 3);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 8);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
                tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tiff.SetField(TiffTag.ROWSPERSTRIP, height);
                tiff.SetField(TiffTag.XRESOLUTION, resolution);
                tiff.SetField(TiffTag.YRESOLUTION, resolution);
                tiff.SetField(TiffTag.RESOLUTIONUNIT, unit);
                byte[] row = Enumerable.Repeat((byte)200, width * 3).ToArray();
                for (int y = 0; y < height; y++)
                {
                    tiff.WriteScanline(row, y);
                }

                tiff.WriteDirectory();
                }
            }

            return stream.ToArray();
        }

        /// <summary>Replaces (or adds) the pHYs chunk of <paramref name="png"/> with the given pixels per metre.</summary>
        private static byte[] WithPhys(byte[] png, int pixelsPerMeter)
        {
            var chunks = new List<(string Type, byte[] Data)>();
            int offset = 8;
            while (offset < png.Length)
            {
                int length = (png[offset] << 24) | (png[offset + 1] << 16) | (png[offset + 2] << 8) | png[offset + 3];
                string type = Encoding.ASCII.GetString(png, offset + 4, 4);
                chunks.Add((type, png.Skip(offset + 8).Take(length).ToArray()));
                offset += 12 + length;
            }

            var phys = new byte[9];
            WriteInt32BE(phys, 0, pixelsPerMeter);
            WriteInt32BE(phys, 4, pixelsPerMeter);
            phys[8] = 1; // unit: metre
            chunks.RemoveAll(c => c.Type == "pHYs");
            chunks.Insert(1, ("pHYs", phys)); // right after IHDR

            using var output = new MemoryStream();
            output.Write(png, 0, 8);
            foreach ((string type, byte[] data) in chunks)
            {
                var header = new byte[8];
                WriteInt32BE(header, 0, data.Length);
                Encoding.ASCII.GetBytes(type, 0, 4, header, 4);
                output.Write(header, 0, 8);
                output.Write(data, 0, data.Length);
                var crc = new byte[4];
                WriteInt32BE(crc, 0, unchecked((int)Crc32(header.Skip(4).Concat(data).ToArray())));
                output.Write(crc, 0, 4);
            }

            return output.ToArray();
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
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
                }
            }

            return ~crc;
        }
    }
}
