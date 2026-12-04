#if NETFRAMEWORK
using System;
using System.Runtime.CompilerServices;

namespace IronSoftware.Drawing.SkiaEngine
{
    /// <summary>
    /// Allocates pixel buffers after validating the dimensions. Buffers are pinned and handed to native
    /// SkiaSharp/LibTiff code that writes width x height pixels with no knowledge of the managed length, so an
    /// overflowing width * height must be rejected before allocation, not wrapped.
    /// </summary>
    internal static class PixelBuffer
    {
        /// <summary>.NET Framework arrays are limited to 2 GB unless gcAllowVeryLargeObjects is set.</summary>
        internal const long MaxBytes = int.MaxValue;

        public static T[] Allocate<T>(int width, int height) where T : unmanaged
        {
            Validate(width, height, Unsafe.SizeOf<T>());
            return new T[width * height];
        }

        /// <summary>Throws when a width x height image of <paramref name="bytesPerPixel"/>-byte pixels cannot be held in one buffer.</summary>
        public static void Validate(int width, int height, int bytesPerPixel)
        {
            if (width <= 0 || height <= 0)
            {
                throw new NotSupportedException($"Image cannot be loaded. Invalid dimensions {width}x{height}.");
            }

            if ((long)width * height * bytesPerPixel > MaxBytes)
            {
                throw new NotSupportedException($"Image cannot be loaded. {width}x{height} pixels exceeds the maximum supported image size.");
            }
        }
    }
}
#endif
