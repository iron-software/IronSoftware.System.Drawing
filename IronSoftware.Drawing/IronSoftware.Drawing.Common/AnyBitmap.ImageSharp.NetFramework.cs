#if NETFRAMEWORK
using System.Collections.Generic;
using E = IronSoftware.Drawing.SkiaEngine;
using IS = SixLabors.ImageSharp;
using ISP = SixLabors.ImageSharp.PixelFormats;

namespace IronSoftware.Drawing
{
    // .NET Framework: the ImageSharp conversion operators of the other targets, kept for source and binary
    // compatibility. SixLabors.ImageSharp is a compile-time-only reference here (not a package dependency), and
    // .NET Framework loads it only when one of these operators runs, which means the caller references ImageSharp
    // itself.
    //
    // Keep AnyBitmap free of any other ImageSharp type: the type loader resolves the types used in generic
    // constraints, fields, base types and the like when it loads AnyBitmap, so a single generic helper constrained
    // to ImageSharp's IPixel<T> here would make every use of AnyBitmap fail without ImageSharp. The operators only
    // forward to ImageSharpBridge, which is loaded the first time one of them runs.
    public partial class AnyBitmap
    {
        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically
        /// be casted to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(IS.Image<ISP.Rgb24> image) => ImageSharpBridge.ToAnyBitmap(image);

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/>
        /// as parameters or return types, you now automatically support
        /// ImageSharp as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator IS.Image<ISP.Rgb24>(AnyBitmap bitmap) => ImageSharpBridge.ToImageSharpRgb24(bitmap);

        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically be
        /// cast to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(IS.Image<ISP.Rgba32> image) => ImageSharpBridge.ToAnyBitmap(image);

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator IS.Image<ISP.Rgba32>(AnyBitmap bitmap) => ImageSharpBridge.ToImageSharpRgba32(bitmap);

        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically
        /// be casted to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(IS.Image image) => ImageSharpBridge.ToAnyBitmap(image);

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>On .NET Framework, SixLabors.ImageSharp is not a dependency of this package: reference
        /// SixLabors.ImageSharp 2.x in your project to use this conversion.</para>
        /// <para>When casting to and from AnyBitmap,
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator IS.Image(AnyBitmap bitmap) => ImageSharpBridge.ToImageSharp(bitmap);

        /// <summary>
        /// The engine images an ImageSharp conversion starts from (no ImageSharp types, see above). Like the other
        /// targets, an AnyBitmap that has not been decoded yet (and is not TIFF or GIF) converts straight from its
        /// bytes, without AnyBitmap's load-time corrections (EXIF auto-orient, DPI normalisation).
        /// </summary>
        internal IReadOnlyList<E.Image> GetImagesForImageSharpConversion()
        {
            if (!IsImageLoaded() && Format is not E.TiffFormat && Format is not E.GifFormat)
            {
                return new[] { E.Image.Load(Binary) };
            }

            return GetInternalImages();
        }
    }
}
#endif
