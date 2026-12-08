using BitMiracle.LibTiff.Classic;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    public class TiffAlphaFunctionality : TestsBase
    {
        public TiffAlphaFunctionality(ITestOutputHelper output) : base(output)
        {
        }

        [FactWithAutomaticDisplayName]
        public void SinglePageTiff_WithUnassociatedAlpha_KeepsStraightColors()
        {
            byte[] tiff = CreateRgbaTiff(ExtraSample.UNASSALPHA, 200, 100, 50, 128);

            var bitmap = AnyBitmap.FromBytes(tiff);
            Color pixel = bitmap.GetPixel(1, 1);

            Assert.Equal(128, pixel.A);
            Assert.InRange((int)pixel.R, 198, 202);
            Assert.InRange((int)pixel.G, 98, 102);
            Assert.InRange((int)pixel.B, 48, 52);
        }

        private static byte[] CreateRgbaTiff(ExtraSample alpha, byte r, byte g, byte b, byte a)
        {
            const int width = 4, height = 4;
            using var stream = new MemoryStream();
            using (Tiff tiff = Tiff.ClientOpen("in-memory", "w", stream, new TiffStream()))
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, width);
                tiff.SetField(TiffTag.IMAGELENGTH, height);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 4);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 8);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
                tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tiff.SetField(TiffTag.ROWSPERSTRIP, height);
                tiff.SetField(TiffTag.EXTRASAMPLES, 1, new short[] { (short)alpha });
                var row = new byte[width * 4];
                for (int x = 0; x < width; x++)
                {
                    row[x * 4] = r;
                    row[(x * 4) + 1] = g;
                    row[(x * 4) + 2] = b;
                    row[(x * 4) + 3] = a;
                }

                for (int y = 0; y < height; y++)
                {
                    tiff.WriteScanline(row, y);
                }

                tiff.WriteDirectory();
            }

            return stream.ToArray();
        }
    }
}
