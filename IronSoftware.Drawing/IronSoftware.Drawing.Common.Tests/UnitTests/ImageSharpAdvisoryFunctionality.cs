#if !NETFRAMEWORK
using FluentAssertions;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>
    /// DW-42: regression tests for the ImageSharp advisories published on 2026-11-24 and fixed in
    /// ImageSharp 4.1.4 (net8.0) and 3.2.1 (net6.0). Each input is a tiny file built from the
    /// advisory's description. The inputs must be rejected (or decoded) quickly and without large
    /// managed allocations, and they must not take the process down.
    ///
    /// The tests only run on .NET (net8.0 build). The netstandard2.0 build used by .NET Framework is
    /// still on ImageSharp 2.1.13, which has no fix: the TIFF input terminates the process there with a
    /// StackOverflowException that cannot be caught. On .NET, every test first checks that the
    /// loaded ImageSharp is a patched version and fails without touching the payload if it is not,
    /// so a downgrade cannot crash the test host.
    /// </summary>
    public class ImageSharpAdvisoryFunctionality : TestsBase
    {
        private static readonly TimeSpan FailFastLimit = TimeSpan.FromSeconds(10);

        // The vulnerable versions allocate 1.7 GB (3.x) to 28 GB (4.x) for these inputs.
        private const long MaxManagedAllocationBytes = 64L * 1024 * 1024;

        public ImageSharpAdvisoryFunctionality(ITestOutputHelper output) : base(output)
        {
        }

        [FactWithAutomaticDisplayName]
        public void ImageSharp_IsPatchedVersion()
        {
            Version version = LoadedImageSharpVersion();
            Console.WriteLine($"SixLabors.ImageSharp file version: {version}");
            IsPatched(version).Should().BeTrue($"ImageSharp {version} is affected by the 2026-11-24 advisories (needs >= 4.1.4 or 3.2.x >= 3.2.1)");
        }

        /// <summary>
        /// GHSA-hh64-22wf-5398: a JPEG-compressed TIFF with no JPEGTables whose strip offset points
        /// at the file's own TIFF header. Vulnerable versions re-detect it as TIFF and recurse until
        /// the stack overflows.
        /// </summary>
        [FactWithAutomaticDisplayName]
        public void FromBytes_SelfReferencingJpegTiffStrip_DoesNotCrash()
        {
            byte[] bytes = CreateSelfReferencingJpegTiff();
            bytes.Length.Should().Be(140);
            ShouldCompleteWithBoundedMemory(() => _ = AnyBitmap.FromBytes(bytes).Width, mustThrow: false);
        }

        [FactWithAutomaticDisplayName]
        public void FromStream_SelfReferencingJpegTiffStrip_DoesNotCrash()
        {
            byte[] bytes = CreateSelfReferencingJpegTiff();
            ShouldCompleteWithBoundedMemory(() =>
            {
                using var stream = new MemoryStream(bytes);
                _ = AnyBitmap.FromStream(stream).Width;
            }, mustThrow: false);
        }

        [FactWithAutomaticDisplayName]
        public void ImageSharpLoader_SelfReferencingJpegTiffStrip_DoesNotCrash()
        {
            byte[] bytes = CreateSelfReferencingJpegTiff();
            ShouldCompleteWithBoundedMemory(() => ImageSharpLoader.Load(bytes).Dispose(), mustThrow: true);
        }

        /// <summary>
        /// GHSA-728h-j83x-rx28: a 62-byte BMP whose ClrUsed field declares 0x1C000000 palette
        /// entries and whose pixel data offset lies past the end of the file.
        /// </summary>
        [FactWithAutomaticDisplayName]
        public void FromBytes_BmpWithOversizedClrUsed_IsRejectedWithBoundedMemory()
        {
            byte[] bytes = CreateBmpWithOversizedClrUsed();
            bytes.Length.Should().Be(62);
            ShouldCompleteWithBoundedMemory(() => _ = AnyBitmap.FromBytes(bytes).Width, mustThrow: true);
        }

        /// <summary>
        /// GHSA-728h-j83x-rx28: a 70-byte ICO whose BMP-encoded entry declares a huge ClrUsed.
        /// </summary>
        [FactWithAutomaticDisplayName]
        public void FromBytes_IcoWithOversizedClrUsed_IsRejectedWithBoundedMemory()
        {
            byte[] bytes = CreateIcoWithOversizedClrUsed();
            bytes.Length.Should().Be(70);
            ShouldCompleteWithBoundedMemory(() => _ = AnyBitmap.FromBytes(bytes).Width, mustThrow: true);
        }

        /// <summary>
        /// GHSA-44ch-5xxf-8g8f: a 1x1 PNG with a legacy "Raw profile type exif" tEXt chunk that
        /// declares a 2,000,000,000-byte profile but holds only a few bytes.
        /// </summary>
        [FactWithAutomaticDisplayName]
        public void FromBytes_PngWithOversizedLegacyExifProfile_LoadsWithBoundedMemory()
        {
            byte[] bytes = CreatePngWithOversizedLegacyExifProfile();
            ShouldCompleteWithBoundedMemory(() => _ = AnyBitmap.FromBytes(bytes).Width, mustThrow: false);
        }

        private void ShouldCompleteWithBoundedMemory(Action action, bool mustThrow)
        {
            Version version = LoadedImageSharpVersion();
            // Do not run the payload on a vulnerable ImageSharp: it can terminate the test host.
            IsPatched(version).Should().BeTrue($"ImageSharp {version} is not patched, so the advisory input is not decoded");

            Task<(Exception Error, long Allocated)> task = Task.Run(() =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Exception error = null;
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    error = e;
                }

                return (error, GC.GetAllocatedBytesForCurrentThread() - before);
            });

            task.Wait(FailFastLimit).Should().BeTrue("a malformed image must not stall the decoder");
            (Exception error, long allocated) = task.Result;
            Console.WriteLine($"Result: {(error == null ? "loaded" : $"{error.GetType().Name}: {error.Message}")}; managed allocation {allocated / 1024} KB");

            // FluentAssertions' NotBeOfType fails on null, and a patched decoder may load these inputs without error.
            (error is OutOfMemoryException).Should().BeFalse($"the decoder must not exhaust memory, but threw {error}");
            allocated.Should().BeLessThan(MaxManagedAllocationBytes, "the declared sizes in the file must not drive the allocation");
            if (mustThrow)
            {
                error.Should().NotBeNull("the malformed image must be rejected");
            }
        }

        private static Version LoadedImageSharpVersion()
        {
            string location = typeof(SixLabors.ImageSharp.Image).Assembly.Location;
            return Version.Parse(FileVersionInfo.GetVersionInfo(location).FileVersion);
        }

        private static bool IsPatched(Version version)
        {
            return version.Major == 3
                ? version >= new Version(3, 2, 1)
                : version >= new Version(4, 1, 4);
        }

        /// <summary>
        /// 140-byte little-endian TIFF: one 8x8 RGB IFD, Compression = 7 (JPEG), no JPEGTables,
        /// StripOffsets = 0 (the TIFF header itself), StripByteCounts = 140.
        /// </summary>
        private static byte[] CreateSelfReferencingJpegTiff()
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write((byte)'I');
            writer.Write((byte)'I');
            writer.Write((ushort)42);
            writer.Write(8u);           // first IFD offset
            writer.Write((ushort)10);   // entry count

            void Entry(ushort tag, ushort type, uint count, uint value)
            {
                writer.Write(tag);
                writer.Write(type);
                writer.Write(count);
                if (type == 3 && count == 1)
                {
                    writer.Write((ushort)value);
                    writer.Write((ushort)0);
                }
                else
                {
                    writer.Write(value);
                }
            }

            const ushort Short = 3;
            const ushort Long = 4;
            Entry(256, Short, 1, 8);    // ImageWidth
            Entry(257, Short, 1, 8);    // ImageLength
            Entry(258, Short, 3, 134);  // BitsPerSample: 8,8,8 stored at offset 134
            Entry(259, Short, 1, 7);    // Compression: JPEG
            Entry(262, Short, 1, 2);    // PhotometricInterpretation: RGB
            Entry(273, Long, 1, 0);     // StripOffsets: 0 -> the TIFF header
            Entry(277, Short, 1, 3);    // SamplesPerPixel
            Entry(278, Short, 1, 8);    // RowsPerStrip
            Entry(279, Long, 1, 140);   // StripByteCounts
            Entry(284, Short, 1, 1);    // PlanarConfiguration: chunky
            writer.Write(0u);           // no next IFD
            writer.Write((ushort)8);
            writer.Write((ushort)8);
            writer.Write((ushort)8);
            writer.Flush();
            return ms.ToArray();
        }

        /// <summary>62-byte BMP: 2x2, 1 bpp, ClrUsed = 0x1C000000, pixel data offset 0x7FFFFFF0.</summary>
        private static byte[] CreateBmpWithOversizedClrUsed()
        {
            return Convert.FromHexString(
                "424D3E00000000000000F0FFFF7F28000000020000000200000001000100000000000000000000000000" +
                "000000000000001C000000000000000000000000");
        }

        /// <summary>70-byte ICO with one 2x2 BMP-encoded entry declaring ClrUsed = 0x5C0000FF.</summary>
        private static byte[] CreateIcoWithOversizedClrUsed()
        {
            return Convert.FromHexString(
                "000001000100020200000100010030000000160000002800000002000000040000000100010000000000" +
                "000000000000000000000000FF00005C000000000000000000000000");
        }

        /// <summary>
        /// 1x1 RGB PNG with a tEXt "Raw profile type exif" chunk whose text declares a
        /// 2,000,000,000-byte profile followed by only six bytes of hex data.
        /// </summary>
        private static byte[] CreatePngWithOversizedLegacyExifProfile()
        {
            using var ms = new MemoryStream();
            ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            WritePngChunk(ms, "IHDR", new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0 });
            WritePngChunk(ms, "tEXt", Encoding.ASCII.GetBytes("Raw profile type exif\0\nexif\n2000000000\n457869660000"));

            // zlib stream with one stored deflate block: filter byte 0 and one black RGB pixel.
            WritePngChunk(ms, "IDAT", new byte[] { 0x78, 0x01, 0x01, 0x04, 0x00, 0xFB, 0xFF, 0, 0, 0, 0, 0x00, 0x04, 0x00, 0x01 });
            WritePngChunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WritePngChunk(Stream stream, string type, byte[] data)
        {
            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            WriteBigEndian(stream, (uint)data.Length);
            stream.Write(typeBytes);
            stream.Write(data);

            uint crc = 0xFFFFFFFF;
            foreach (byte[] part in new[] { typeBytes, data })
            {
                foreach (byte b in part)
                {
                    crc ^= b;
                    for (int k = 0; k < 8; k++)
                    {
                        crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                    }
                }
            }

            WriteBigEndian(stream, crc ^ 0xFFFFFFFF);
        }

        private static void WriteBigEndian(Stream stream, uint value)
        {
            stream.Write(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });
        }
    }
}
#endif
