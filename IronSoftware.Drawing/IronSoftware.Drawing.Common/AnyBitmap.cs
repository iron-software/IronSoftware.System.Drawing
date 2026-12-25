using BitMiracle.LibTiff.Classic;
using Microsoft.Maui.Graphics.Platform;
#if NETFRAMEWORK
// .NET Framework: SkiaSharp-based engine with the same API surface (ImageSharp 2.x is end-of-life).
using IronSoftware.Drawing.SkiaEngine;
using EngineRotateMode = IronSoftware.Drawing.SkiaEngine.RotateMode;
using EngineFlipMode = IronSoftware.Drawing.SkiaEngine.FlipMode;
using EnginePixelResolutionUnit = IronSoftware.Drawing.SkiaEngine.PixelResolutionUnit;
// Not ImageSharpLoader: that public type also exists on .NET Framework and would load SixLabors.ImageSharp.
using DecodeLoader = IronSoftware.Drawing.SkiaEngine.EngineLoader;
#else
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using EngineRotateMode = SixLabors.ImageSharp.Processing.RotateMode;
using EngineFlipMode = SixLabors.ImageSharp.Processing.FlipMode;
using EnginePixelResolutionUnit = SixLabors.ImageSharp.Metadata.PixelResolutionUnit;
using DecodeLoader = IronSoftware.Drawing.ImageSharpLoader;
#endif
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using IronSoftware.Abstractions;

namespace IronSoftware.Drawing
{
    /// <summary>
    /// <para>A universally compatible Bitmap format for .NET 7, .NET 6, .NET 5,
    /// and .NET Core. As well as compatibility with Windows, NanoServer, 
    /// IIS, macOS, Mobile, Xamarin, iOS, Android, Google Cloud, Azure, AWS, 
    /// and Linux.</para>
    /// <para>Works nicely with popular Image and Bitmap formats such as 
    /// System.Drawing.Bitmap, SkiaSharp, SixLabors.ImageSharp, 
    /// Microsoft.Maui.Graphics.</para>
    /// <para>Implicit casting means that using this class to input and output 
    /// Bitmap and image types from public API's gives full compatibility to 
    /// all image type fully supported by Microsoft.</para>
    /// <para>When casting to and from AnyBitmap, 
    /// please remember to dispose your original Bitmap object (e.g. System.Drawing.Bitmap) 
    /// to avoid unnecessary memory allocation.</para>
    /// <para>Unlike System.Drawing.Bitmap this bitmap object is 
    /// self-memory-managing and does not need to be explicitly 'used' 
    /// or 'disposed'.</para>
    /// </summary>
    public partial class AnyBitmap : IDisposable, IAnyImage
    {
        private bool _disposed = false;

        /// <summary>
        /// We use Lazy because in some case we can skip Image.Load (which use a lot of memory). 
        /// e.g. open jpg file and save it to jpg file without changing anything so we don't need to load the image.
        /// </summary>
        private Lazy<IReadOnlyList<Image>> _lazyImage;

        private IReadOnlyList<Image> GetInternalImages()
        {
            return _lazyImage?.Value ?? throw new InvalidOperationException("No image data available");
        }

        private Image GetFirstInternalImage()
        {
            return (_lazyImage?.Value?[0]) ?? throw new InvalidOperationException("No image data available");
        }

        private void ForceLoadLazyImage()
        {
            var _ = _lazyImage?.Value;
        }

        private readonly object _binaryLock = new object();
        private byte[] _binary;

        /// <summary>
        /// True when this bitmap was produced by streaming a TIFF from disk
        /// (<see cref="LoadLargeTiffFromFile"/>), in which case no original byte[] was
        /// retained and the raw-byte accessors must re-encode the pages as a multi-page
        /// TIFF rather than the default single-frame encoder.
        /// </summary>
        private bool _streamedFromTiff;

        /// <summary>
        /// This value save the original bytes, we need to update it each time that Image object (inside _lazyImage) is changed <see cref="IsDirty"/>
        /// </summary>
        private byte[] Binary
        {
            get
            {

                if (_binary == null)
                {
                    //In case like <see cref="AnyBitmap(Image)"/> Binary will be assign once the image is loaded
                    ForceLoadLazyImage(); //force load but _binary can still be null depended on how _lazyImage was loaded              
                }

                if (_binary == null || IsDirty)
                {
                    lock (_binaryLock)
                    {
                        if (_binary == null || IsDirty)
                        {
                            //Which mean we need to update _binary to sync with the image
                            using var stream = _streamedFromTiff
                                ? new MemoryStream()
                                : new MemoryStream(EstimateDefaultEncodedCapacity());

                            if (_streamedFromTiff)
                            {
                                InternalSaveAsMultiPageTiff(_lazyImage?.Value, stream);
                            }
                            else
                            {
                                IImageEncoder enc = GetDefaultImageExportEncoder();
                                GetFirstInternalImage().Save(stream, enc);
                            }

                            _binary = stream.ToArray();
                            IsDirty = false;
                        }
                    }  
                }

                return _binary;
            }
            set
            {
                _binary = value;
            }
        }

        /// <summary>
        /// The <see cref="ImageFormat"/> that <see cref="Binary"/> holds, or would hold once read, with the same
        /// effects as <see cref="GetImageFormat()"/> except one: a bitmap that holds no encoded bytes and was not
        /// changed (one cast from a decoded ImageSharp image, or one streamed by <see cref="FromTiffFile"/>) is not
        /// encoded just to learn the format, because reading <see cref="Binary"/> would encode it with the default
        /// encoder: multi-page TIFF for a bitmap streamed from a TIFF file, else 32-bit BMP.
        /// <para>Every other bitmap goes through <see cref="GetImageFormat()"/> as before: one that holds its original
        /// bytes sniffs them; a changed one re-encodes and caches <see cref="Binary"/> and clears
        /// <see cref="IsDirty"/>, which <see cref="ExportStream"/> relies on to pass the fresh bytes through; and a
        /// disposed one throws the same exception as before.</para>
        /// </summary>
        private ImageFormat GetBinaryFormatWithoutEncoding()
        {
            if (_binary == null)
            {
                // Loading may assign the original bytes (as the Binary getter does first).
                ForceLoadLazyImage();
            }

            if (_binary != null || IsDirty || _lazyImage == null)
            {
                return GetImageFormat();
            }

            // Encoding the images threw ObjectDisposedException outside ExportStream's try block when their owner had
            // disposed them (a cast image is shared with the caller). Keep that exception without encoding.
            if (_streamedFromTiff)
            {
                foreach (Image image in _lazyImage.Value ?? [])
                {
                    _ = image.Frames.Count;
                }

                return ImageFormat.Tiff;
            }

            _ = GetFirstInternalImage().Frames.Count;
            return ImageFormat.Bmp;
        }

        /// <summary>
        /// A starting capacity for the stream the default (32-bit BMP) encoder writes into, so it does not grow by
        /// doubling through a buffer about 1.2x its final size: 4 bytes a pixel plus room for the headers. Falls back
        /// to the default when the image is too large for one array.
        /// </summary>
        private int EstimateDefaultEncodedCapacity()
        {
            Image image = GetFirstInternalImage();
            long estimate = (long)image.Width * image.Height * 4 + 1024;
            return estimate <= int.MaxValue / 2 ? (int)estimate : 0;
        }

        private int _isDirty;

        /// <summary>
        /// If IsDirty = true means we need to update Binary. Since  Image object (inside _lazyImage) is changed
        /// </summary>
        private bool IsDirty
        {
            // use Interlocked to make sure that it always updated and thread safe.
            get => Thread.VolatileRead(ref _isDirty) == 1;
            set => Interlocked.Exchange(ref _isDirty, value ? 1 : 0);
        }

        private IImageFormat Format => Image.DetectFormat(Binary);
        private TiffCompression TiffCompression { get; set; } = TiffCompression.Lzw;
        private bool PreserveOriginalFormat { get; set; } = true;

        //cache since Image.Width (ImageSharp) is slow
        private int? _width = null;

        /// <summary>
        /// Width of the image.
        /// </summary>
        public int Width => _width ??= GetFirstInternalImage().Width;

        //cache since Image.Height (ImageSharp) is slow
        private int? _height = null;

        /// <summary>
        /// Height of the image.
        /// </summary>
        public int Height => _height ??= GetFirstInternalImage().Height;

        /// <summary>
        /// Number of raw image bytes stored
        /// </summary>
        public int Length
        {
            get
            {
                return Binary == null ? 0 : Binary.Length;
            }
        }

        /// <summary>
        /// Hashing integer based on image raw binary data.
        /// </summary>
        /// <returns>Int</returns>
        public override int GetHashCode()
        {
            return Binary.GetHashCode();
        }

        /// <summary>
        /// A Base64 encoded string representation of the raw image binary data.
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/bitmap-to-string/">
        /// Code Example</a></para>
        /// </summary>
        /// <returns>The bitmap data as a Base64 string.</returns>
        /// <seealso cref="Convert.ToBase64String(byte[])"/>
        public override string ToString()
        {
            return Convert.ToBase64String(Binary ?? Array.Empty<byte>());
        }

        /// <summary>
        /// The raw image data as byte[] (ByteArray)"/>
        /// </summary>
        /// <returns>A byte[] (ByteArray) </returns>
        public byte[] GetBytes()
        {
            return Binary;
        }

        /// <summary>
        /// The raw image data as a <see cref="MemoryStream"/>
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/bitmap-to-stream/">
        /// Code Example</a></para>
        /// </summary>
        /// <returns><see cref="MemoryStream"/></returns>
        public MemoryStream GetStream()
        {
            return new MemoryStream(Binary);
        }

        /// <summary>
        /// Creates an exact duplicate <see cref="AnyBitmap"/>
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/clone-anybitmap/">
        /// Code Example</a></para>
        /// </summary>
        /// <returns></returns>
        public AnyBitmap Clone()
        {
            return new AnyBitmap(Binary, PreserveOriginalFormat);
        }

        /// <summary>
        /// Creates an exact duplicate <see cref="AnyBitmap"/> of the cropped area.
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/clone-anybitmap/">
        /// Code Example</a></para>
        /// </summary>
        /// <param name="rectangle">Defines the portion of this 
        /// <see cref="AnyBitmap"/> to copy.</param>
        /// <returns></returns>
        public AnyBitmap Clone(Rectangle rectangle)
        {
            var cloned = GetInternalImages().Select(img => img.Clone(x => x.Crop(rectangle)));
            var result = new AnyBitmap(cloned);
            // Cropping is lossless (it only removes pixels) and keeps frames 1:1 with GetInternalImages,
            // so carry both the scalar and the per-frame source depths over.
            result._originalBitsPerPixel = _originalBitsPerPixel;
            result._framesOriginalBitsPerPixel = _framesOriginalBitsPerPixel;
            return result;
        }

        /// <summary>
        /// Exports the Bitmap as bytes encoded in the 
        /// <see cref="ImageFormat"/> of your choice.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable this feature.</para>
        /// </summary>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality , 100 is highest.</param>
        /// <returns>Transcoded image bytes.</returns>
        public byte[] ExportBytes(
            ImageFormat format = ImageFormat.Default, int lossy = 100)
        {
            using MemoryStream mem = new();
            ExportStream(mem, format, lossy);
            byte[] byteArray = mem.ToArray();

            return byteArray;
        }

        /// <inheritdoc/>
        public byte[] ExportBytesAsJpg()
        {
            return this.ExportBytes(ImageFormat.Jpeg);
        }

        /// <summary>
        /// Exports the Bitmap as a file encoded in the 
        /// <see cref="ImageFormat"/> of your choice.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// <para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/export-anybitmap/">
        /// Code Example</a></para>
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality, 100 is highest.</param>
        /// <returns>Void. Saves a file to disk.</returns>

        public void ExportFile(
            string file,
            ImageFormat format = ImageFormat.Default,
            int lossy = 100)
        {
            SaveAs(file, format, lossy);
        }

        /// <summary>
        /// Exports the Bitmap as a <see cref="MemoryStream"/> encoded in the 
        /// <see cref="ImageFormat"/> of your choice.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// <para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/bitmap-to-stream/">
        /// Code Example</a></para>
        /// </summary>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality, 100 is highest.</param>
        /// <returns>Transcoded image bytes in a <see cref="MemoryStream"/>.</returns>
        public MemoryStream ToStream(
            ImageFormat format = ImageFormat.Default, int lossy = 100)
        {
            MemoryStream stream = new();
            ExportStream(stream, format, lossy);
            return stream;
        }

        /// <summary>
        /// Exports the Bitmap as a Func<see cref="MemoryStream"/>> encoded in 
        /// the <see cref="ImageFormat"/> of your choice.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// </summary>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality, 100 is highest.</param>
        /// <returns>Transcoded image bytes in a Func <see cref="MemoryStream"/>
        /// </returns>
        public Func<Stream> ToStreamFn(ImageFormat format = ImageFormat.Default, int lossy = 100)
        {
            MemoryStream stream = new();
            ExportStream(stream, format, lossy);
            stream.Position = 0;
            return () => stream;
        }

        /// <summary>
        /// Saves the Bitmap to an existing <see cref="Stream"/> encoded in the
        /// <see cref="ImageFormat"/> of your choice.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// </summary>
        /// <param name="stream">An image encoding format.</param>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality, 100 is highest.</param>
        /// <returns>Void. Saves Transcoded image bytes to you <see cref="Stream"/>.</returns>
        public void ExportStream(
            Stream stream,
            ImageFormat format = ImageFormat.Default,
            int lossy = 100)
        {

            if (lossy is < 0 or > 100)
            {
                lossy = 100;
            }

            //this Check if _lazyImage is not loaded which mean we didn't touch anything and the output format is the same then we should just return the original data

            // GetImageFormat() reads Binary, and for a bitmap with no original bytes (one cast from a decoded
            // ImageSharp image, e.g. PdfDocument.ToBitmap's pages) or a dirty one, reading Binary encodes the whole
            // image with the default (32-bit BMP) encoder just to sniff its header: about 3x the raw pixel size in
            // managed allocations, discarded straight after (IronUniversalBenchmarks#643). The format Binary would
            // have is known without encoding, so ask for it that way. A changed bitmap still reads Binary here, as
            // before, so an explicit format that matches the refreshed bytes passes them through.
            var isSameFormat = (format is ImageFormat.Default or ImageFormat.RawFormat) || (GetBinaryFormatWithoutEncoding() == format);
            var isCompressNeeded = (format is ImageFormat.Default or ImageFormat.Webp or ImageFormat.Jpeg) && lossy != 100;

            if (!IsDirty && isSameFormat && !isCompressNeeded)
            {
                var writer = new BinaryWriter(stream);
                writer.Write(Binary);
                return;
            }

            try
            {
                IImageEncoder enc = GetDefaultImageExportEncoder(format, lossy);
                if (enc is TiffEncoder)
                {
                    InternalSaveAsMultiPageTiff(_lazyImage?.Value, stream);
                }
                else if (enc is GifEncoder)
                {
                    InternalSaveAsMultiPageGif(_lazyImage?.Value, stream);

                }
                else
                {
                    GetFirstInternalImage().Save(stream, enc);
                }

            }
#if NETFRAMEWORK
            catch (Exception e) when (IsSkiaSharpNativeMissing(e))
            {
                throw SkiaSharpNativeMissing(e);
            }
#endif
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    $"Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception ex)
            {
                throw new NotSupportedException(
                    $"Cannot export stream with SixLabors.ImageSharp, {ex.Message}");
            }
        }

        /// <summary>
        /// Saves the raw image data to a file.
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <seealso cref="TrySaveAs(string)"/>
        public void SaveAs(string file)
        {
            SaveAs(file, GetImageFormat(file));
        }

        /// <summary>
        /// Saves the image data to a file. Allows for the image to be 
        /// transcoded to popular image formats.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality , 100 is highest.</param>
        /// <returns>Void.  Saves Transcoded image bytes to your File.</returns>
        /// <seealso cref="TrySaveAs(string, ImageFormat, int)"/>
        /// <seealso cref="TrySaveAs(string)"/>
        public void SaveAs(string file, ImageFormat format, int lossy = 100)
        {
            using var fileStream = new FileStream(file, FileMode.Create);
            ExportStream(fileStream, format, lossy);
        }

        /// <summary>
        /// Tries to Save the image data to a file. Allows for the image to be
        /// transcoded to popular image formats.
        /// <para>Add SkiaSharp, System.Drawing.Common, or SixLabors.ImageSharp
        /// to your project to enable the encoding feature.</para>
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <param name="format">An image encoding format.</param>
        /// <param name="lossy">JPEG and WebP encoding quality (ignored for all
        /// other values of <see cref="ImageFormat"/>). Higher values return 
        /// larger file sizes. 0 is lowest quality , 100 is highest.</param>
        /// <returns>returns true on success, false on failure.</returns>
        /// <seealso cref="SaveAs(string, ImageFormat, int)"/>
        public bool TrySaveAs(string file, ImageFormat format, int lossy = 100)
        {
            try
            {
                ExportFile(file, format, lossy);

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Tries to Save the raw image data to a file.
        /// <returns>returns true on success, false on failure.</returns>
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <seealso cref="SaveAs(string)"/>
        public bool TrySaveAs(string file)
        {
            try
            {
                SaveAs(file);

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Generic method to convert popular image types to <see cref="AnyBitmap"/>.
        /// <para> Support includes SixLabors.ImageSharp.Image, 
        /// SkiaSharp.SKImage, SkiaSharp.SKBitmap, System.Drawing.Bitmap, 
        /// System.Drawing.Image and Microsoft.Maui.Graphics formats.</para>
        /// <para>Syntax sugar. Explicit casts already also exist to and from
        /// <see cref="AnyBitmap"/> and all supported types.</para>
        /// </summary>
        /// <typeparam name="T">The Type to cast from. Support includes 
        /// SixLabors.ImageSharp.Image, SkiaSharp.SKImage, SkiaSharp.SKBitmap,
        /// System.Drawing.Bitmap, System.Drawing.Image and 
        /// Microsoft.Maui.Graphics formats.</typeparam>
        /// <param name="otherBitmapFormat">A bitmap or image format from 
        /// another graphics library.</param>
        /// <returns>A <see cref="AnyBitmap"/></returns>
        public static AnyBitmap FromBitmap<T>(T otherBitmapFormat)
        {
            try
            {
                var bitmap = (System.Drawing.Bitmap)Convert.ChangeType(
                    otherBitmapFormat,
                    typeof(System.Drawing.Bitmap));
                return (AnyBitmap)bitmap;
            }
            catch (Exception e)
            {
                throw new InvalidCastException(typeof(T).FullName, e);
            }
        }
        /// <summary>
        /// Generic method to convert <see cref="AnyBitmap"/> to popular image
        /// types.
        /// <para> Support includes SixLabors.ImageSharp.Image, 
        /// SkiaSharp.SKImage, SkiaSharp.SKBitmap, System.Drawing.Bitmap, 
        /// System.Drawing.Image and Microsoft.Maui.Graphics formats.</para>
        /// <para>Syntax sugar. Explicit casts already also exist to and from 
        /// <see cref="AnyBitmap"/> and all supported types.</para>
        /// </summary>
        /// <typeparam name="T">The Type to cast to. Support includes 
        /// SixLabors.ImageSharp.Image, SkiaSharp.SKImage, SkiaSharp.SKBitmap, 
        /// System.Drawing.Bitmap, System.Drawing.Image and 
        /// Microsoft.Maui.Graphics formats.</typeparam>
        /// <returns>A <see cref="AnyBitmap"/></returns>
        public T ToBitmap<T>()
        {
            try
            {
                var result = (T)Convert.ChangeType(this, typeof(T));
                return result;
            }
            catch (Exception e)
            {
                throw new InvalidCastException(typeof(T).FullName, e);
            }
        }

        /// <summary>
        /// Create a new Bitmap from a a Byte Span.
        /// </summary>
        /// <param name="span">A Byte Span of image data in any common format.</param>
        public static AnyBitmap FromSpan(ReadOnlySpan<byte> span)
        {
            return new AnyBitmap(span, true);
        }

        /// <summary>
        /// Create a new Bitmap from a a byte span.
        /// </summary>
        /// <param name="span">A byte span of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        public static AnyBitmap FromSpan(ReadOnlySpan<byte> span, bool preserveOriginalFormat)
        {
            return new AnyBitmap(span, preserveOriginalFormat);
        }

        /// <summary>
        /// Create a new Bitmap from a a byte array.
        /// </summary>
        /// <param name="bytes">A byte array of image data in any common format.</param>
        public static AnyBitmap FromBytes(byte[] bytes)
        {
            return new AnyBitmap(bytes, true);
        }

        /// <summary>
        /// Create a new Bitmap from a a byte array.
        /// </summary>
        /// <param name="bytes">A byte array of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        public static AnyBitmap FromBytes(byte[] bytes, bool preserveOriginalFormat)
        {
            return new AnyBitmap(bytes, preserveOriginalFormat);
        }

        /// <summary>
        /// Create a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.
        /// Default is true. Set to false to load as Rgba32.</param>
        /// <seealso cref="FromStream(Stream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromStream(MemoryStream stream)
        {
            return new AnyBitmap(stream, true);
        }

        /// <summary>
        /// Create a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param> 
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromStream(Stream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromStream(MemoryStream stream, bool preserveOriginalFormat)
        {
            return new AnyBitmap(stream, preserveOriginalFormat);
        }

        /// <summary>
        /// Create a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <seealso cref="FromStream(MemoryStream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromStream(Stream stream)
        {
            return new AnyBitmap(stream, true);
        }

        /// <summary>
        /// Create a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromStream(MemoryStream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromStream(Stream stream, bool preserveOriginalFormat)
        {
            return new AnyBitmap(stream, preserveOriginalFormat);
        }

        /// <summary>
        /// Construct a new Bitmap from binary data (byte span).
        /// </summary>
        /// <param name="span">A byte span of image data in any common format.</param>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(ReadOnlySpan<byte> span)
        {
            LoadImage(span, true);
        }

        /// <summary>
        /// Construct a new Bitmap out of binary data with a byte span.
        /// </summary>
        /// <param name="span">A byte span of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(ReadOnlySpan<byte> span, bool preserveOriginalFormat)
        {
            LoadImage(span, preserveOriginalFormat);
        }

        /// <summary>
        /// Construct a new Bitmap from binary data (bytes).
        /// </summary>
        /// <param name="bytes">A ByteArray of image data in any common format.</param>
        /// <seealso cref="FromBytes(byte[])"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(byte[] bytes)
        {
            LoadImage(bytes, true);
        }

        /// <summary>
        /// Construct a new Bitmap out of binary data with a byte array.
        /// </summary>
        /// <param name="bytes">A byte array of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromBytes(byte[], bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(byte[] bytes, bool preserveOriginalFormat)
        {
            LoadImage(bytes, preserveOriginalFormat);
        }

        /// <summary>
        /// Construct a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <seealso cref="FromStream(Stream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(MemoryStream stream)
        {
            LoadImage(stream.ToArray(), true);
        }

        /// <summary>
        /// Construct a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromStream(Stream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(MemoryStream stream, bool preserveOriginalFormat = true)
        {
            LoadImage(stream.ToArray(), preserveOriginalFormat);
        }

        /// <summary>
        /// Construct a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <seealso cref="FromStream(MemoryStream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(Stream stream)
        {
            LoadImage(stream, true);
        }

        /// <summary>
        /// Construct a new Bitmap from a <see cref="Stream"/> (bytes).
        /// </summary>
        /// <param name="stream">A <see cref="Stream"/> of image data in any common format.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromStream(MemoryStream, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(Stream stream, bool preserveOriginalFormat)
        {
            LoadImage(stream, preserveOriginalFormat);
        }

        /// <summary>
        /// Creates a new <see cref="AnyBitmap"/> by resizing <paramref name="original"/> to the
        /// given dimensions.
        /// <para><b>Color depth:</b> resizing resamples (blends) pixels, so <see cref="BitsPerPixel"/>
        /// of the result reflects the resized image and may differ from the source. In particular a
        /// source whose original depth is below 8bpp (e.g. a 1bpp black &amp; white image) cannot exist
        /// below 8bpp in memory, so the resized result reports its actual decoded depth rather than the
        /// original low depth. The depth of 8/24/32/64bpp sources is otherwise preserved.</para>
        /// <para><b>Multi-page sources:</b> every page/frame is resized, so a multi-page TIFF keeps its
        /// frame count.</para>
        /// </summary>
        /// <param name="original">The <see cref="AnyBitmap"/> from which to
        /// create the new <see cref="AnyBitmap"/>.</param>
        /// <param name="width">The width of the new AnyBitmap.</param>
        /// <param name="height">The height of the new AnyBitmap.</param>
        public AnyBitmap(AnyBitmap original, int width, int height)
        {
            LoadAndResizeImage(original, width, height);
        }

        /// <summary>
        /// Private parameterless constructor used by factory methods that populate
        /// the image after construction (e.g. <see cref="FromTiffFile(string)"/>).
        /// </summary>
        private AnyBitmap()
        {
        }

        /// <summary>
        /// Construct a new Bitmap from a file.
        /// </summary>
        /// <param name="file">A fully qualified file path./</param>
        /// <seealso cref="FromFile(string)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(string file)
        {
            LoadImageFromFile(file, true);
        }

        /// <summary>
        /// Construct a new Bitmap from a file.
        /// </summary>
        /// <param name="file">A fully qualified file path./</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromFile(string, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(string file, bool preserveOriginalFormat)
        {
            LoadImageFromFile(file, preserveOriginalFormat);
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri.
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <seealso cref="FromUriAsync(Uri)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(Uri uri)
        {
            try
            {
                using Stream stream = LoadUriAsync(uri).GetAwaiter().GetResult();
                LoadImage(stream, true);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri.
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromUriAsync(Uri, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public AnyBitmap(Uri uri, bool preserveOriginalFormat)
        {
            try
            {
                using Stream stream = LoadUriAsync(uri).GetAwaiter().GetResult();
                LoadImage(stream, preserveOriginalFormat);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Construct a new Bitmap from width and height.
        /// </summary>
        /// <param name="width">Width of new AnyBitmap</param>
        /// <param name="height">Height of new AnyBitmap</param>
        /// <param name="backgroundColor">Background color of new AnyBitmap</param>
        public AnyBitmap(int width, int height, Color backgroundColor = null)
        {
            _lazyImage = new Lazy<IReadOnlyList<Image>>(() =>
            {
                var image = new Image<Rgba32>(width, height);
                if (backgroundColor != null)
                {
#if NET8_0_OR_GREATER
                    image.Mutate(context => context.Paint(canvas => canvas.Fill(new SolidBrush(backgroundColor))));
#else
                    image.Mutate(context => context.Fill(backgroundColor));
#endif
                }
                return [image];
            });
            ForceLoadLazyImage();
        }

        /// <summary>
        /// Construct an AnyBitmap object from a buffer of RGB pixel data.
        /// </summary>
        /// <param name="buffer">An array of bytes representing the RGB pixel data. This should contain 3 bytes (one each for red, green, and blue) for each pixel in the image.</param>
        /// <param name="width">The width of the image, in pixels.</param>
        /// <param name="height">The height of the image, in pixels.</param>
        /// <returns>An AnyBitmap object that represents the image defined by the provided pixel data, width, and height.</returns>
        internal AnyBitmap(byte[] buffer, int width, int height)
        {
            _lazyImage = new Lazy<IReadOnlyList<Image>>(() =>
            {
                var image = Image.LoadPixelData<Rgb24>(buffer, width, height);
                return [image];
            });
        }

        /// <summary>
        /// Note: This only use for Casting It won't create new object Image
        /// </summary>
        /// <param name="image"></param>
        internal AnyBitmap(Image image) : this([image])
        {
        }

        /// <summary>
        /// Wraps an already-decoded image while carrying over the original source color depth.
        /// Used by derived operations (RotateFlip, Redact) so the cast operator <see cref="AnyBitmap(Image)"/>
        /// stays free of any assumed original depth.
        /// </summary>
        /// <param name="image">The decoded image to wrap.</param>
        /// <param name="originalBitsPerPixel">The original source color depth to report from
        /// <see cref="BitsPerPixel"/>, or <c>null</c> to report the in-memory decoded depth.</param>
        private AnyBitmap(Image image, int? originalBitsPerPixel) : this(image)
        {
            _originalBitsPerPixel = originalBitsPerPixel;
        }

        /// <summary>
        /// Note: This only use for Casting It won't create new object Image
        /// </summary>
        /// <param name="images"></param>
        internal AnyBitmap(IEnumerable<Image> images)
        {
            _lazyImage = new Lazy<IReadOnlyList<Image>>(() =>
            {
                return [.. images];
            });
        }

        /// <summary>
        /// Fastest AnyBitmap ctor
        /// </summary>
        /// <param name="bytes"></param>
        /// <param name="images"></param>
        internal AnyBitmap(byte[] bytes, IEnumerable<Image> images)
        {
            Binary = bytes;
            _lazyImage = new Lazy<IReadOnlyList<Image>>(() =>
            {
                return [.. images];
            });
        }


        /// <summary>
        /// Create a new Bitmap from a file.
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <seealso cref="FromFile(string)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromFile(string file)
        {
            if (file.ToLower().EndsWith(".svg"))
            {
                return LoadSVGImage(file, true);
            }
            else
            {
                return new AnyBitmap(file, true);
            }
        }

        /// <summary>
        /// Create a new Bitmap from a file.
        /// </summary>
        /// <param name="file">A fully qualified file path.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <seealso cref="FromFile(string, bool)"/>
        /// <seealso cref="AnyBitmap"/>
        public static AnyBitmap FromFile(string file, bool preserveOriginalFormat)
        {
            if (file.ToLower().EndsWith(".svg"))
            {
                return LoadSVGImage(file, preserveOriginalFormat);
            }
            else
            {
                return new AnyBitmap(file, preserveOriginalFormat);
            }
        }

        /// <summary>
        /// Creates a new <see cref="AnyBitmap"/> from a TIFF file by streaming it
        /// from disk one page at a time.
        /// </summary>
        /// <param name="file">A fully qualified path to a TIFF file.</param>
        /// <remarks>
        /// Unlike <see cref="FromFile(string)"/>, the file is never read into a
        /// single <c>byte[]</c> buffer, so multi-page TIFF files larger than the
        /// .NET ~2 GB single-array limit can be loaded natively without external
        /// splitting. Each individual page must still fit within a single decode
        /// buffer (see the page-size limit applied while decoding). <see cref="FromFile(string)"/>
        /// automatically falls back to this loader when a TIFF file exceeds the
        /// in-memory size limit, so calling it explicitly is only required when you
        /// want to force page-by-page streaming regardless of file size.
        /// <para>
        /// Two behaviours differ from the in-memory path and are worth noting.
        /// First, pages are decoded one at a time but are all retained together, so
        /// the resident memory of the returned bitmap scales with page count
        /// multiplied by decoded page size. Second, no original byte[] is kept: the
        /// raw-byte accessors (<see cref="GetBytes"/>, <see cref="GetStream"/>,
        /// <see cref="Length"/>) and <see cref="GetImageFormat"/> re-encode the pages
        /// as a multi-page TIFF on demand, so they report TIFF (as with
        /// <see cref="FromFile(string)"/>) rather than the original file bytes. For a
        /// document whose re-encoded form would exceed ~2 GB, requesting the raw bytes
        /// throws the .NET single-array limit; use <see cref="SaveAs(string)"/> to
        /// persist all pages to disk instead.
        /// </para>
        /// </remarks>
        /// <seealso cref="FromFile(string)"/>
        public static AnyBitmap FromTiffFile(string file)
        {
            if (!File.Exists(file))
            {
                throw new FileNotFoundException($"TIFF file not found at path '{file}'.", file);
            }

            AnyBitmap bitmap = new();
            // Preserve the source color depth so BitsPerPixel reports it, matching FromFile.
            bitmap.LoadLargeTiffFromFile(file, preserveOriginalFormat: true);
            return bitmap;
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri.
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <returns></returns>
        /// <seealso cref="AnyBitmap"/>
        /// <seealso cref="FromUri(Uri)"/>
        /// <seealso cref="FromUriAsync(Uri)"/>
        public static async Task<AnyBitmap> FromUriAsync(Uri uri)
        {
            try
            {
                using Stream stream = await LoadUriAsync(uri);
                return new AnyBitmap(stream, true);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri.
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <returns></returns>
        /// <seealso cref="AnyBitmap"/>
        /// <seealso cref="FromUri(Uri, bool)"/>
        /// <seealso cref="FromUriAsync(Uri, bool)"/>
        public static async Task<AnyBitmap> FromUriAsync(Uri uri, bool preserveOriginalFormat)
        {
            try
            {
                using Stream stream = await LoadUriAsync(uri);
                return new AnyBitmap(stream, preserveOriginalFormat);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <returns></returns>
        /// <seealso cref="AnyBitmap"/>
        /// <seealso cref="FromUriAsync(Uri)"/>
#if NET6_0_OR_GREATER
        [Obsolete("FromUri(Uri) is obsolete for net60 or greater because it uses WebClient which is obsolete. Consider using FromUriAsync(Uri) method.")]
#endif
        public static AnyBitmap FromUri(Uri uri)
        {
            try
            {
                using WebClient client = new();
                return new AnyBitmap(client.OpenRead(uri));
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Construct a new Bitmap from a Uri.
        /// </summary>
        /// <param name="uri">The uri of the image.</param>
        /// <param name="preserveOriginalFormat">Determine whether to load <see cref="SixLabors.ImageSharp.Image"/> as its original pixel format or Rgba32.</param>
        /// <returns></returns>
        /// <seealso cref="AnyBitmap"/>
        /// <seealso cref="FromUriAsync(Uri, bool)"/>
#if NET6_0_OR_GREATER
        [Obsolete("FromUri(Uri) is obsolete for net60 or greater because it uses WebClient which is obsolete. Consider using FromUriAsync(Uri) method.")]
#endif
        public static AnyBitmap FromUri(Uri uri, bool preserveOriginalFormat)
        {
            try
            {
                using WebClient client = new();
                return new AnyBitmap(client.OpenRead(uri), preserveOriginalFormat);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while loading AnyBitmap from Uri", e);
            }
        }

        /// <summary>
        /// Creates an AnyBitmap object from a buffer of RGB pixel data.
        /// </summary>
        /// <param name="buffer">An array of bytes representing the RGB pixel data. This should contain 3 bytes (one each for red, green, and blue) for each pixel in the image.</param>
        /// <param name="width">The width of the image, in pixels.</param>
        /// <param name="height">The height of the image, in pixels.</param>
        /// <returns>An AnyBitmap object that represents the image defined by the provided pixel data, width, and height.</returns>
        public static AnyBitmap LoadAnyBitmapFromRGBBuffer(byte[] buffer, int width, int height)
        {
            return new AnyBitmap(buffer, width, height);
        }

        //cache
        private int? _bitsPerPixel = null;

        /// <summary>
        /// The color depth (bits per pixel) of the original source image when it can be
        /// determined from the source metadata (e.g. TIFF). SixLabors.ImageSharp has no
        /// pixel format below 8bpp, so indexed/bilevel sources would otherwise misreport
        /// their depth once decoded into memory (e.g. a 1bpp black &amp; white TIFF that is
        /// decoded to a 32bpp Rgba32 image). When set, this is reported by <see cref="BitsPerPixel"/>.
        /// </summary>
        private int? _originalBitsPerPixel = null;

        /// <summary>
        /// The original color depth (bits per pixel) of each frame of a multi-page TIFF, in the same
        /// order as the decoded frames. Populated while decoding the TIFF so that <see cref="GetAllFrames"/>
        /// can report each frame's true source depth (pages of a TIFF may differ in depth). Remains
        /// <c>null</c> for non-TIFF sources.
        /// </summary>
        private IReadOnlyList<int?> _framesOriginalBitsPerPixel = null;

        //cache of the bits per pixel of the in-memory (decoded) image
        private int InMemoryBitsPerPixel => _bitsPerPixel ??= GetFirstInternalImage().PixelType.BitsPerPixel;

        /// <summary>
        /// Gets colors depth, in number of bits per pixel.
        /// <para>When the image is loaded preserving its original format, this reports the
        /// bits per pixel of the original source image (for example, 1 for a black &amp; white
        /// image) rather than the bits per pixel of the in-memory decoded representation.</para>
        /// <para><b>Important:</b> this value is intentionally decoupled from <see cref="Stride"/>
        /// and <see cref="Scan0"/>. SixLabors.ImageSharp has no pixel format below 8bpp, so a
        /// source with a lower color depth (e.g. a 1bpp black &amp; white TIFF) is always decoded
        /// into a 32bpp buffer in memory. <see cref="BitsPerPixel"/> reports the <i>original</i>
        /// depth, whereas <see cref="Stride"/> and <see cref="Scan0"/> describe the <i>decoded</i>
        /// 32bpp BGRA buffer. Do not size a <see cref="Scan0"/> buffer using
        /// <c>Width * Height * BitsPerPixel / 8</c>; use <see cref="Stride"/> instead.</para>
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/get-color-depth/">
        /// Code Example</a></para>
        /// </summary>
        public int BitsPerPixel => _originalBitsPerPixel ?? InMemoryBitsPerPixel;

        /// <summary>
        /// Creates a new <see cref="AnyBitmap"/> with the pixel data converted to the requested
        /// color depth, in number of bits per pixel. This is analogous to changing the
        /// <c>PixelFormat</c> of a <see cref="System.Drawing.Bitmap"/>.
        /// <para><b>Single frame:</b> only the first frame is converted. For a multi-page TIFF or
        /// animated GIF the additional frames are not carried over to the returned image.</para>
        /// <para><b>Durability:</b> the conversion changes the in-memory pixel representation.
        /// Whether the new depth survives a save depends on the target encoder: formats that honor
        /// the pixel type (e.g. PNG) preserve it, whereas saving without an explicit format or
        /// calling <see cref="GetBytes()"/> re-encodes via the default 32bpp BMP encoder and the
        /// reduced depth is lost.</para>
        /// </summary>
        /// <param name="bitsPerPixel">The target color depth. Supported values are
        /// <c>8</c> (grayscale), <c>24</c> (RGB) and <c>32</c> (RGBA).</param>
        /// <returns>A new <see cref="AnyBitmap"/> whose <see cref="BitsPerPixel"/> equals
        /// <paramref name="bitsPerPixel"/>.</returns>
        /// <exception cref="NotSupportedException">Thrown when <paramref name="bitsPerPixel"/>
        /// is not one of the supported values.</exception>
        public AnyBitmap ChangeBitsPerPixel(int bitsPerPixel)
        {
            // Note: GetFirstInternalImage() only exposes frame 0, so this converts the first frame only.
            Image source = GetFirstInternalImage();
            Image converted = bitsPerPixel switch
            {
                8 => source.CloneAs<L8>(),
                24 => source.CloneAs<Rgb24>(),
                32 => source.CloneAs<Rgba32>(),
                _ => throw new NotSupportedException(
                    $"Changing bits per pixel to {bitsPerPixel} is not supported. " +
                    $"Supported values are 8, 24 and 32.")
            };

            return new AnyBitmap(converted);
        }

        //cache
        private int? _frameCount = null;
        /// <summary>
        /// Returns the number of frames in our loaded Image.  Each “frame” is
        /// a page of an image such as  Tiff or Gif.  All other image formats 
        /// return 1.
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/get-number-of-frames-in-anybitmap/">
        /// Code Example</a></para>
        /// </summary>
        /// <seealso cref="GetAllFrames" />
        public int FrameCount
        {
            get
            {
                if (!_frameCount.HasValue)
                {
                    var images = GetInternalImages();
                    _frameCount = images.Count == 1 ? images[0].Frames.Count : images.Count;
                }
                return _frameCount.Value;
            }
        }

        /// <summary>
        /// Returns all of the frames in our loaded Image. Each "frame" 
        /// is a page of an image such as Tiff or Gif. All other image formats 
        /// return an IEnumerable of length 1.
        /// <br/><para><b>Further Documentation:</b><br/>
        /// <a href="https://ironsoftware.com/open-source/csharp/drawing/examples/get-frame-from-anybitmap/">
        /// Code Example</a></para>
        /// </summary>
        /// <seealso cref="FrameCount" />
        /// <seealso cref="System.Linq" />
        public IEnumerable<AnyBitmap> GetAllFrames
        {
            get
            {
                var images = GetInternalImages();
                IEnumerable<AnyBitmap> frames = images.Count == 1
                    ? ImageFrameCollectionToImages(images[0].Frames).Select(x => new AnyBitmap(x))
                    : images.Select(x => new AnyBitmap(x));

                // Each frame is a freshly-cast AnyBitmap. Carry the captured original source depth
                // onto each frame. Only do this when this object captured an original depth (i.e. a
                // TIFF loaded preserving its original format); otherwise leave frames as-is.
                if (_originalBitsPerPixel == null)
                {
                    return frames;
                }

                IReadOnlyList<int?> perFrame = _framesOriginalBitsPerPixel;
                return frames.Select((frame, index) =>
                {
                    frame._originalBitsPerPixel = perFrame != null && index < perFrame.Count
                        ? perFrame[index]
                        : _originalBitsPerPixel;
                    return frame;
                });
            }
        }

        /// <summary>
        /// Creates a multi-frame TIFF image from multiple AnyBitmaps.
        /// <para>All images should have the same dimension.</para>
        /// <para>If not dimension will be scaling to the largest width and height.</para>
        /// <para>The image dimension still the same with original dimension 
        /// with black background.</para>
        /// </summary>
        /// <param name="imagePaths">Array of fully qualified file path to merge
        /// into Tiff image.</param>
        /// <returns></returns>
        public static AnyBitmap CreateMultiFrameTiff(IEnumerable<string> imagePaths)
        {
            using var stream = new MemoryStream();
            InternalSaveAsMultiPageTiff(imagePaths.Select(path => DecodeLoader.Load(File.ReadAllBytes(path))), stream);
            return FromStream(stream);
        }

        /// <summary>
        /// Creates a multi-frame TIFF image from multiple AnyBitmaps.
        /// <para>All images should have the same dimension.</para>
        /// <para>If not dimension will be scaling to the largest width and 
        /// height.</para>
        /// <para>The image dimension still the same with original dimension 
        /// with black background.</para>
        /// </summary>
        /// <param name="images">Array of <see cref="AnyBitmap"/> to merge into
        /// Tiff image.</param>
        /// <returns></returns>
        public static AnyBitmap CreateMultiFrameTiff(IEnumerable<AnyBitmap> images)
        {
            using var stream = new MemoryStream();
            InternalSaveAsMultiPageTiff(images.Select(CastToImageSharp), stream);
            return FromStream(stream);
        }

        /// <summary>
        /// Combines multiple images into a multi-page TIFF and returns the raw TIFF
        /// as a <see cref="MemoryStream"/>.
        /// <para>Unlike <see cref="CreateMultiFrameTiff(IEnumerable{AnyBitmap})"/>, each
        /// page keeps its own dimensions, orientation and resolution. Pages are not
        /// scaled to a common size. This makes it suitable for mixed-orientation
        /// documents (for example portrait + landscape pages).</para>
        /// <para>The result is the encoded TIFF itself, not an <see cref="AnyBitmap"/>,
        /// so it avoids the lossy round-trip through a single ImageSharp image (which
        /// cannot represent frames of differing sizes).</para>
        /// </summary>
        /// <param name="images">Images to combine, one per TIFF page.</param>
        /// <returns>A <see cref="MemoryStream"/> positioned at 0 containing the multi-page TIFF.</returns>
        public static MemoryStream CreateMultiFrameTiffStream(IEnumerable<AnyBitmap> images)
        {
            if (images == null)
                throw new ArgumentNullException(nameof(images));

            var frames = new List<Image>();
            try
            {
                foreach (var image in images)
                {
                    if (image == null)
                        throw new ArgumentException("The image sequence contains a null element.", nameof(images));

                    frames.Add(CastToImageSharp(image).CloneAs<Rgba32>());
                }

                if (frames.Count == 0)
                    throw new ArgumentException("No images provided to create multi-frame TIFF.", nameof(images));

                var stream = new MemoryStream();
                InternalSaveAsMultiPageTiff(frames, stream); // already resets stream.Position to 0
                return stream;
            }
            finally
            {
                foreach (var frame in frames)
                {
                    frame.Dispose();
                }
            }
        }

        /// <summary>
        /// Combines multiple images into a multi-page TIFF and returns the raw TIFF bytes.
        /// <para>Each page keeps its own dimensions, orientation and resolution. Pages are
        /// not scaled to a common size, making it suitable for mixed-orientation documents.</para>
        /// </summary>
        /// <param name="images">Images to combine, one per TIFF page.</param>
        /// <returns>A byte array containing the multi-page TIFF.</returns>
        public static byte[] CreateMultiFrameTiffBytes(IEnumerable<AnyBitmap> images)
        {
            using var stream = CreateMultiFrameTiffStream(images);
            return stream.ToArray();
        }

        /// <summary>
        /// Creates a multi-frame GIF image from multiple AnyBitmaps.
        /// <para>All images should have the same dimension.</para>
        /// <para>If not dimension will be scaling to the largest width and 
        /// height.</para>
        /// <para>The image dimension still the same with original dimension
        /// with background transparent.</para>
        /// </summary>
        /// <param name="imagePaths">Array of fully qualified file path to merge
        /// into Gif image.</param>
        /// <returns></returns>
        public static AnyBitmap CreateMultiFrameGif(IEnumerable<string> imagePaths)
        {
            using var stream = new MemoryStream();
            InternalSaveAsMultiPageGif(imagePaths.Select(path => DecodeLoader.Load(File.ReadAllBytes(path))), stream);
            return FromStream(stream);
        }

        /// <summary>
        /// Creates a multi-frame GIF image from multiple AnyBitmaps.
        /// <para>All images should have the same dimension.</para>
        /// <para>If not dimension will be scaling to the largest width and 
        /// height.</para>
        /// <para>The image dimension still the same with original dimension 
        /// with background transparent.</para>
        /// </summary>
        /// <param name="images">Array of <see cref="AnyBitmap"/> to merge into
        /// Gif image.</param>
        /// <returns></returns>
        public static AnyBitmap CreateMultiFrameGif(IEnumerable<AnyBitmap> images)
        {
            using var stream = new MemoryStream();
            InternalSaveAsMultiPageGif(images.Select(CastToImageSharp), stream);
            return FromStream(stream);
        }

        /// <summary>
        /// Extracts the alpha channel data from an image.
        /// </summary>
        /// <returns>An array of bytes representing the alpha values of the image's pixels.</returns>
        /// <exception cref="NotSupportedException">Thrown when the image's bit depth is not 32 bpp.</exception>
        public byte[] ExtractAlphaData()
        {

            var alpha = new byte[Width * Height];

            switch (GetFirstInternalImage())
            {
                case Image<Rgba32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < accessor.Width; x++)
                            {
                                alpha[y * accessor.Width + x] = pixelRow[x].A;
                            }
                        }
                    });
                    break;
                case Image<Abgr32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Abgr32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < accessor.Width; x++)
                            {
                                alpha[y * accessor.Width + x] = pixelRow[x].A;
                            }
                        }
                    });
                    break;
                case Image<Argb32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Argb32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < accessor.Width; x++)
                            {
                                alpha[y * accessor.Width + x] = pixelRow[x].A;
                            }
                        }
                    });
                    break;
                case Image<Bgra32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Bgra32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < accessor.Width; x++)
                            {
                                alpha[y * accessor.Width + x] = pixelRow[x].A;
                            }
                        }
                    });
                    break;
                case Image<Rgba64> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba64> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < accessor.Width; x++)
                            {
                                alpha[y * accessor.Width + x] = pixelRow[x].ToRgba32().A;
                            }
                        }
                    });
                    break;
                default:
                    throw new NotSupportedException($"Extracting alpha data is not supported for {BitsPerPixel} bpp images.");
            }

            return alpha.ToArray();
        }

        /// <summary>
        /// Specifies how much an <see cref="AnyBitmap"/> is rotated and the 
        /// axis used to flip the image.
        /// </summary>
        /// <param name="rotateMode">Provides enumeration over how the image 
        /// should be rotated.</param>
        /// <param name="flipMode">Provides enumeration over how a image 
        /// should be flipped.</param>
        /// <returns>Transformed image</returns>
        public AnyBitmap RotateFlip(RotateMode rotateMode, FlipMode flipMode)
        {
            return RotateFlip(this, rotateMode, flipMode);
        }

        /// <summary>
        /// Specifies how much an <see cref="AnyBitmap"/> is rotated and the 
        /// axis used to flip the image.
        /// </summary>
        /// <param name="rotateFlipType">Provides enumeration over how the 
        /// image should be rotated.</param>
        /// <returns>Transformed image</returns>
        [Obsolete("The parameter type RotateFlipType is legacy support from " +
            "System.Drawing. Please use RotateMode and FlipMode instead.")]
        public AnyBitmap RotateFlip(RotateFlipType rotateFlipType)
        {
            (RotateMode rotateMode, FlipMode flipMode) = ParseRotateFlipType(rotateFlipType);
            return RotateFlip(this, rotateMode, flipMode);
        }

        /// <summary>
        /// Specifies how much an image is rotated and the axis used to flip 
        /// the image.
        /// </summary>
        /// <param name="bitmap">The <see cref="AnyBitmap"/> to perform the 
        /// transformation on.</param>
        /// <param name="rotateMode">Provides enumeration over how the image 
        /// should be rotated.</param>
        /// <param name="flipMode">Provides enumeration over how a image 
        /// should be flipped.</param>
        /// <returns>Transformed image</returns>
        public static AnyBitmap RotateFlip(
            AnyBitmap bitmap,
            RotateMode rotateMode,
            FlipMode flipMode)
        {
            EngineRotateMode rotateModeImgSharp = rotateMode switch
            {
                RotateMode.None => EngineRotateMode.None,
                RotateMode.Rotate90 => EngineRotateMode.Rotate90,
                RotateMode.Rotate180 => EngineRotateMode.Rotate180,
                RotateMode.Rotate270 => EngineRotateMode.Rotate270,
                _ => throw new NotImplementedException()
            };

            EngineFlipMode flipModeImgSharp = flipMode switch
            {
                FlipMode.None => EngineFlipMode.None,
                FlipMode.Horizontal => EngineFlipMode.Horizontal,
                FlipMode.Vertical => EngineFlipMode.Vertical,
                _ => throw new NotImplementedException()
            };

            Image image = DecodeLoader.Load(bitmap.Binary);

            image.Mutate(x => x.RotateFlip(rotateModeImgSharp, flipModeImgSharp));

            // Rotating/flipping is lossless (it only moves pixels), so the source color depth is
            // carried over.
            return new AnyBitmap(image, bitmap._originalBitsPerPixel);
        }

        /// <summary>
        /// Creates a new bitmap with the region defined by the specified
        /// rectangle redacted with the specified color.
        /// </summary>
        /// <param name="Rectangle">The rectangle defining the region
        /// to redact.</param>
        /// <param name="color">The color to use for redaction.</param>
        /// <returns>A new bitmap with the specified region redacted.</returns>
        public AnyBitmap Redact(Rectangle Rectangle, Color color)
        {
            return Redact(this, Rectangle, color);
        }

        /// <summary>
        /// Creates a new bitmap with the region defined by the specified
        /// rectangle in the specified bitmap redacted with the specified color.
        /// </summary>
        /// <param name="bitmap">The bitmap to redact.</param>
        /// <param name="Rectangle">The rectangle defining the region
        /// to redact.</param>
        /// <param name="color">The color to use for redaction.</param>
        /// <returns>A new bitmap with the specified region redacted.</returns>
        public static AnyBitmap Redact(
            AnyBitmap bitmap,
            Rectangle Rectangle,
            Color color)
        {

            //this casting will crate new object
            Image image = DecodeLoader.Load(bitmap.Binary);
            Rectangle rectangle = Rectangle;
            var brush = new SolidBrush(color);
#if NET8_0_OR_GREATER
            image.Mutate(ctx => ctx.Paint(canvas => canvas.Fill(brush, rectangle)));
#else
            image.Mutate(ctx => ctx.Fill(brush, rectangle));
#endif

            // Redact fills a region but leaves the rest of the image untouched, so it carries the
            // source's declared color depth as the (decoupled, in-memory) BitsPerPixel label,
            // consistent with the loaded image. This is a label only: if the redaction color cannot
            // exist at that depth it is not literally representable, and the label is dropped on
            // re-encode. (Unlike resize, which resamples the whole image and is reported honestly.)
            return new AnyBitmap(image, bitmap._originalBitsPerPixel);
        }

        /// <summary>
        /// Gets the stride width (also called scan width) of the
        /// <see cref="AnyBitmap"/> object.
        /// <para>This describes the in-memory decoded 32bpp BGRA buffer (see <see cref="Scan0"/>)
        /// and is therefore independent of <see cref="BitsPerPixel"/>, which may report the lower
        /// original color depth of the source image.</para>
        /// </summary>
        public int Stride
        {
            get
            {
                return GetStride();
            }
        }

        /// <summary>
        /// Gets the address of the first pixel data in the
        /// <see cref="AnyBitmap"/>. This can also be thought of as the first
        /// scan line in the <see cref="AnyBitmap"/>.
        /// <para>The pixel data is always the in-memory 32bpp BGRA representation, regardless of
        /// the value reported by <see cref="BitsPerPixel"/> (which may be the lower original
        /// color depth of the source image). Pair this with <see cref="Stride"/>, not
        /// <see cref="BitsPerPixel"/>, when computing buffer sizes.</para>
        /// </summary>
        /// <returns>The address of the first 32bpp BGRA pixel data in the
        /// <see cref="AnyBitmap"/>.</returns>
        public IntPtr Scan0
        {
            get
            {
                return GetFirstPixelData();
            }
        }

        /// <summary>
        /// Returns the 
        /// <see href="https://developer.mozilla.org/en-US/docs/Web/HTTP/Basics_of_HTTP/MIME_types">
        /// HTTP MIME types</see>
        /// of the image. 
        /// <para>must be one of the following: image/bmp, image/jpeg, 
        /// image/png, image/gif, image/tiff, image/webp, or image/unknown.</para>
        /// </summary>
        public string MimeType
        {
            get
            {
                return Format?.DefaultMimeType ?? "image/unknown";
            }
        }

        /// <summary>
        /// Image formats which <see cref="AnyBitmap"/> readed.
        /// </summary>
        /// <returns><see cref="ImageFormat"/></returns>
        public ImageFormat GetImageFormat()
        {
            return (Format?.DefaultMimeType) switch
            {
                "image/gif" => ImageFormat.Gif,
                "image/tiff" => ImageFormat.Tiff,
                "image/jpeg" => ImageFormat.Jpeg,
                "image/png" => ImageFormat.Png,
                "image/webp" => ImageFormat.Webp,
                "image/vnd.microsoft.icon" => ImageFormat.Icon,
                _ => ImageFormat.Bmp,
            };
        }

        /// <summary>
        /// Gets the resolution of the image in x-direction.
        /// </summary>
        /// <returns></returns>
        public double? HorizontalResolution
        {
            get
            {
                return GetFirstInternalImage().Metadata.HorizontalResolution;
            }
        }

        /// <summary>
        /// Gets the resolution of the image in y-direction.
        /// </summary>
        /// <returns></returns>
        public double? VerticalResolution
        {
            get
            {
                return GetFirstInternalImage().Metadata.VerticalResolution;
            }
        }

        /// <summary>
        /// Gets the <see cref="Color"/> of the specified pixel in this 
        /// <see cref="AnyBitmap"/>
        /// <para>This always return an Rgba32 color format.</para>
        /// </summary>
        /// <param name="x">The x-coordinate of the pixel to retrieve.</param>
        /// <param name="y">The y-coordinate of the pixel to retrieve.</param>
        /// <returns>A <see cref="Color"/> structure that represents the color 
        /// of the specified pixel.</returns>
        public Color GetPixel(int x, int y)
        {
            if (x < 0 || x >= Width)
            {
                throw new ArgumentOutOfRangeException(nameof(x),
                    "x is less than 0, or greater than or equal to Width.");
            }

            if (y < 0 || y >= Height)
            {
                throw new ArgumentOutOfRangeException(nameof(y),
                    "y is less than 0, or greater than or equal to Height.");
            }

            return GetPixelColor(x, y);
        }

        /// <summary>
        /// Sets the <see cref="Color"/> of the specified pixel in this <see cref="AnyBitmap"/>
        /// <para>Performs an operation that modifies the current object. (mutable)</para>
        /// <para>Set in Rgb24 color format.</para>
        /// </summary>
        /// <param name="x">The x-coordinate of the pixel to retrieve.</param>
        /// <param name="y">The y-coordinate of the pixel to retrieve.</param>
        /// <param name="color">The color to set the pixel.</param>
        /// <returns>void</returns>
        public void SetPixel(int x, int y, Color color)
        {
            if (x < 0 || x >= Width)
            {
                throw new ArgumentOutOfRangeException(nameof(x),
                    "x is less than 0, or greater than or equal to Width.");
            }

            if (y < 0 || y >= Height)
            {
                throw new ArgumentOutOfRangeException(nameof(y),
                    "y is less than 0, or greater than or equal to Height.");
            }
            SetPixelColor(x, y, color);
        }

        /// <summary>
        /// Retrieves the RGB buffer from the image at the specified path.
        /// </summary>
        /// <returns>An array of bytes representing the RGB buffer of the image.</returns>
        /// <remarks>
        /// Each pixel is represented by three bytes in the order: red, green, blue.
        /// The pixels are read from the image row by row, from top to bottom and left to right within each row.
        /// </remarks>
        public byte[] GetRGBBuffer()
        {
            var image = GetFirstInternalImage();
            int width = image.Width;
            int height = image.Height;
            byte[] rgbBuffer = new byte[width * height * 3]; // 3 bytes per pixel (RGB)
            switch (image)
            {
                case Image<Rgba32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Rgba32 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Rgb24> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgb24> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Rgb24 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Abgr32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Abgr32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Abgr32 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Argb32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Argb32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Argb32 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Bgr24> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Bgr24> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Bgr24 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Bgra32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Bgra32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Bgra32 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Rgb48> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgb48> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                //required casting in 16bit color
                                Color pixel = (Color)pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                case Image<Rgba64> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba64> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                //required casting in 16bit color
                                Color pixel = (Color)pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    break;
                default:
                    var clonedImage = image.CloneAs<Rgb24>();
                    clonedImage.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgb24> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Rgb24 pixel = pixelRow[x];
                                int index = (y * width + x) * 3;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                            }
                        }
                    });
                    clonedImage.Dispose();
                    break;
            }
            return rgbBuffer;
        }

        /// <summary>
        /// Retrieves the RGBA buffer from the image at the specified path.
        /// </summary>
        /// <returns>An array of bytes representing the RGBA buffer of the image.</returns>
        /// <remarks>
        /// Each pixel is represented by four bytes in the order: red, green, blue, alpha.
        /// The pixels are read from the image row by row, from top to bottom and left to right within each row.
        /// </remarks>
        public byte[] GetRGBABuffer()
        {
            var image = GetFirstInternalImage();
            int width = image.Width;
            int height = image.Height;
            byte[] rgbBuffer = new byte[width * height * 4]; // 3 bytes per pixel (RGB)
            switch (image)
            {
                case Image<Rgba32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Rgba32 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                case Image<Rgb24> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgb24> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Rgb24 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = byte.MaxValue;
                            }
                        }
                    });
                    break;
                case Image<Abgr32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Abgr32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Abgr32 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                case Image<Argb32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Argb32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Argb32 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                case Image<Bgr24> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Bgr24> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Bgr24 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = byte.MaxValue;
                            }
                        }
                    });
                    break;
                case Image<Bgra32> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Bgra32> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                Bgra32 pixel = pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                case Image<Rgb48> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgb48> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                //required casting in 16bit color
                                Color pixel = (Color)pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                case Image<Rgba64> imageAsFormat:
                    imageAsFormat.ProcessPixelRows(accessor =>
                    {
                        for (int y = 0; y < accessor.Height; y++)
                        {
                            Span<Rgba64> pixelRow = accessor.GetRowSpan(y);
                            for (int x = 0; x < width; x++)
                            {
                                //required casting in 16bit color
                                Color pixel = (Color)pixelRow[x];
                                int index = (y * width + x) * 4;

                                rgbBuffer[index] = pixel.R;
                                rgbBuffer[index + 1] = pixel.G;
                                rgbBuffer[index + 2] = pixel.B;
                                rgbBuffer[index + 3] = pixel.A;
                            }
                        }
                    });
                    break;
                default:
                    using (var clonedImage = image.CloneAs<Rgba32>())
                    {
                        clonedImage.ProcessPixelRows(accessor =>
                        {
                            for (int y = 0; y < accessor.Height; y++)
                            {
                                Span<Rgba32> pixelRow = accessor.GetRowSpan(y);
                                for (int x = 0; x < width; x++)
                                {
                                    Rgba32 pixel = pixelRow[x];
                                    int index = (y * width + x) * 4;

                                    rgbBuffer[index] = pixel.R;
                                    rgbBuffer[index + 1] = pixel.G;
                                    rgbBuffer[index + 2] = pixel.B;
                                    rgbBuffer[index + 3] = pixel.A;
                                }
                            }
                        });
                    }
                    break;
            }
            return rgbBuffer;
        }

        #region Implicit Casting
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically 
        /// be casted to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(Image<Rgb24> image)
        {
            try
            {
                return new AnyBitmap(image);

            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from SixLabors.ImageSharp.Image", e);
            }
        }
#endif

        /// <summary>
        /// Since we store ImageSharp object internal AnyBitmap (lazy) so this casting will return the same ImageSharp object if it loaded.
        /// But if it is gif/tiff we need to make resize all frame to have the same size before we load to ImageSharp object;
        /// </summary>
        private static Image CastToImageSharp(AnyBitmap bitmap)
        {
            try
            {
                if (!bitmap.IsImageLoaded())
                {
                    var format = bitmap.Format;
                    if (format is not TiffFormat && format is not GifFormat)
                    {
                        return DecodeLoader.Load(bitmap.Binary);
                    }
                }

                //if it is loaded or gif/tiff
                var images = bitmap.GetInternalImages();
                if (images.Count == 1)
                {
                    //not gif/tiff
                    return images[0];
                }
                else
                {
                    //for gif/tiff we need to resize all frame
                    //Tiff can have different frame size but ImageSharp does not support
                    var resultImage = images[0].Clone((_) => { });

                    foreach (var frame in images.Skip(1))
                    {
                        var newFrame = frame.Clone(x =>
                        {
                            x.Resize(new ResizeOptions
                            {
                                Size = new Size(resultImage.Width, resultImage.Height),
                                Mode = ResizeMode.BoxPad, // Pad to fit the target dimensions
                                PadColor = Color.Transparent, // Use transparent padding
                                Position = AnchorPositionMode.Center // Center the image within the frame
                            });
                        });

                        resultImage.Frames.AddFrame(newFrame.Frames.RootFrame);
                    }

                    return resultImage;
                }
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }

        /// <summary>
        /// Since we store ImageSharp object internal AnyBitmap (lazy) so this casting will return the same ImageSharp object if it loaded.
        /// But if it is gif/tiff we need to make resize all frame to have the same size before we load to ImageSharp object;
        /// </summary>
        private static Image<T> CastToImageSharp<T>(AnyBitmap bitmap) where T :unmanaged, IPixel<T>
        {
            try
            {
                if (!bitmap.IsImageLoaded())
                {
                    var format = bitmap.Format;
                    if (format is not TiffFormat && format is not GifFormat)
                    {
                        return DecodeLoader.Load<T>(bitmap.Binary);
                    }
                   
                }
              
                var images = bitmap.GetInternalImages();
                if (images.Count == 1)
                {
                    if (images[0] is Image<T> correctType)
                    {
                        return correctType;
                    }
                    else
                    {
                        return images[0].CloneAs<T>();
                    }
                }
                else
                {
                    var resultImage = images[0].CloneAs<T>();

                    //for gif/tiff we need to resize all frame
                    //Tiff can have different frame size but ImageSharp does not support
                    foreach (var frame in images.Skip(1))
                    {
                        var newFrame = frame.CloneAs<T>();

                        newFrame.Mutate(x => x.Resize(new ResizeOptions
                        {
                            Size = new Size(resultImage.Width, resultImage.Height),
                            Mode = ResizeMode.BoxPad, // Pad to fit the target dimensions
                            PadColor = Color.Transparent, // Use transparent padding
                            Position = AnchorPositionMode.Center // Center the image within the frame
                        }));
                        resultImage.Frames.AddFrame(newFrame.Frames.RootFrame);
                    }

                    return resultImage;
                }
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> 
        /// as parameters or return types, you now automatically support 
        /// ImageSharp as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to 
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator Image<Rgb24>(AnyBitmap bitmap)
        {
            return CastToImageSharp<Rgb24>(bitmap);
        }
#endif
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically be
        /// cast to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(Image<Rgba32> image)
        {
            try
            {
                return new AnyBitmap(image);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from SixLabors.ImageSharp.Image", e);
            }
        }
#endif
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator Image<Rgba32>(AnyBitmap bitmap)
        {
            try
            {
                return CastToImageSharp<Rgba32>(bitmap);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }
#endif
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts SixLabors.ImageSharp.Image objects to 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original SixLabors.ImageSharp.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SixLabors.ImageSharp.Image will automatically
        /// be casted to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(Image image)
        {
            try
            {
                return new AnyBitmap(image);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from SixLabors.ImageSharp.Image", e);
            }
        }
#endif
#if !NETFRAMEWORK

        /// <summary>
        /// Implicitly casts to SixLabors.ImageSharp.Image objects from 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support ImageSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a SixLabors.ImageSharp.Image.</param>
        public static implicit operator Image(AnyBitmap bitmap)
        {
            try
            {
                return CastToImageSharp(bitmap);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SixLabors.ImageSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }
#endif

        /// <summary>
        /// Implicitly casts SkiaSharp.SKImage objects to 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support SkiaSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original SkiaSharp.SKImage object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SkiaSharp.SKImage will automatically be casted to
        /// <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(SKImage image)
        {
            try
            {
                return new AnyBitmap(
                    image.Encode(SKEncodedImageFormat.Png, 100)
                    .ToArray());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SkiaSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from SkiaSharp", e);
            }
        }

        /// <summary>
        /// Implicitly casts to SkiaSharp.SKImage objects from <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// SkiaSharp.SKImage as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to 
        /// a SkiaSharp.SKImage.</param>
        public static implicit operator SKImage(AnyBitmap bitmap)
        {
            try
            {
                // SkiaSharp cannot decode TIFF, so that is what is left when it does not return a bitmap.
                SKBitmap result = DecodeWithSkiaSharp(bitmap.Binary);
                return result != null ? SKImage.FromBitmap(result) : OpenTiffToSKImage(bitmap);
            }
#if NETFRAMEWORK
            catch (Exception e) when (IsSkiaSharpNativeMissing(e))
            {
                throw SkiaSharpNativeMissing(e);
            }
#endif
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SkiaSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SkiaSharp", e);
            }
        }
        /// <summary>
        /// Implicitly casts SkiaSharp.SKBitmap objects to <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support SkiaSharp
        /// as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original SkiaSharp.SKBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">SkiaSharp.SKBitmap will automatically be casted
        /// to <see cref="AnyBitmap"/>.</param>
        public static implicit operator AnyBitmap(SKBitmap image)
        {
            try
            {
                return new AnyBitmap(
                    image.Encode(SKEncodedImageFormat.Png, 100)
                    .ToArray());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SkiaSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from SkiaSharp", e);
            }
        }

        /// <summary>
        /// Implicitly casts to SkiaSharp.SKBitmap objects from <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// SkiaSharp.SKBitmap as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is explicitly cast to 
        /// a SkiaSharp.SKBitmap.</param>
        public static implicit operator SKBitmap(AnyBitmap bitmap)
        {
            try
            {
                // SkiaSharp cannot decode TIFF, so that is what is left when it does not return a bitmap.
                return DecodeWithSkiaSharp(bitmap.Binary) ?? OpenTiffToSKBitmap(bitmap);
            }
#if NETFRAMEWORK
            catch (Exception e) when (IsSkiaSharpNativeMissing(e))
            {
                throw SkiaSharpNativeMissing(e);
            }
#endif
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SkiaSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap to SkiaSharp", e);
            }
        }

        /// <summary>
        /// Implicitly casts Microsoft.Maui.Graphics.Platform.PlatformImage 
        /// objects to <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// Microsoft.Maui.Graphics as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original Microsoft.Maui.Graphics.Platform.PlatformImage object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">Microsoft.Maui.Graphics.Platform.PlatformImage 
        /// will automatically be casted to <see cref="AnyBitmap"/>.</param>

        public static implicit operator AnyBitmap(PlatformImage image)
        {
            try
            {
                using var memoryStream = new MemoryStream();
                image.Save(memoryStream);
                return new AnyBitmap(memoryStream.ToArray());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install Microsoft.Maui.Graphics from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while casting AnyBitmap from Microsoft.Maui.Graphics", e);
            }
        }
        /// <summary>
        /// Implicitly casts to Microsoft.Maui.Graphics.Platform.PlatformImage 
        /// objects from <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// Microsoft.Maui.Graphics as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to 
        /// a Microsoft.Maui.Graphics.Platform.PlatformImage.</param>

        public static implicit operator PlatformImage(AnyBitmap bitmap)
        {
            try
            {
                return (PlatformImage)PlatformImage.FromStream(bitmap.GetStream());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException("Please install Microsoft.Maui.Graphics from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while casting AnyBitmap to Microsoft.Maui.Graphics", e);
            }
        }

        /// <summary>
        /// Implicitly casts System.Drawing.Bitmap objects to 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// System.Drawing.Common as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original System.Drawing.Bitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">System.Drawing.Bitmap will automatically be casted to <see cref="AnyBitmap"/> </param>
        public static implicit operator AnyBitmap(System.Drawing.Bitmap image)
        {
            byte[] data;
            try
            {
                System.Drawing.Bitmap blank = new(image.Width, image.Height);
                var g = System.Drawing.Graphics.FromImage(blank);
                g.Clear(Color.Transparent);
                g.DrawImage(image, 0, 0, image.Width, image.Height);
                g.Dispose();

                System.Drawing.Bitmap tempImage = new(blank);
                blank.Dispose();

                System.Drawing.Imaging.ImageFormat imageFormat =
                    GetMimeType(image) != "image/unknown"
                    ? image.RawFormat
                    : System.Drawing.Imaging.ImageFormat.Bmp;

                using var memoryStream = new MemoryStream();
                tempImage.Save(memoryStream, imageFormat);
                tempImage.Dispose();

                data = memoryStream.ToArray();
                return new AnyBitmap(data);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException("Please install System.Drawing from NuGet.", e);
            }
            catch (Exception e)
            {
                if (e is PlatformNotSupportedException or TypeInitializationException)
                {
#if NETSTANDARD
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw SystemDotDrawingPlatformNotSupported(e);
                    }
#endif
                }

                throw;
            }
        }

        /// <summary>
        /// Implicitly casts to System.Drawing.Bitmap objects from 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// System.Drawing.Common as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object 
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to
        /// a System.Drawing.Bitmap.</param>
        public static implicit operator System.Drawing.Bitmap(AnyBitmap bitmap)
        {
            try
            {
                return (System.Drawing.Bitmap)System.Drawing.Image.FromStream(bitmap.GetStream());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install System.Drawing from NuGet.", e);
            }
            catch (Exception e)
            {
                if (e is PlatformNotSupportedException or TypeInitializationException)
                {
#if NETSTANDARD
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw SystemDotDrawingPlatformNotSupported(e);
                    }
#endif
                }

                throw new Exception(e.Message, e);
            }
        }

        /// <summary>
        /// Implicitly casts System.Drawing.Image objects to
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as 
        /// parameters or return types, you now automatically support 
        /// System.Drawing.Common as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original System.Drawing.Image object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="image">System.Drawing.Image will automatically be casted
        /// to <see cref="AnyBitmap"/> </param>
        public static implicit operator AnyBitmap(System.Drawing.Image image)
        {
            byte[] data;
            try
            {
                System.Drawing.Bitmap blank = new(image.Width, image.Height);
                var g = System.Drawing.Graphics.FromImage(blank);
                g.Clear(Color.Transparent);
                g.DrawImage(image, 0, 0, image.Width, image.Height);
                g.Dispose();

                System.Drawing.Bitmap tempImage = new(blank);
                blank.Dispose();

                System.Drawing.Imaging.ImageFormat imageFormat =
                    GetMimeType(image) != "image/unknown"
                    ? image.RawFormat
                    : System.Drawing.Imaging.ImageFormat.Bmp;
                using var memoryStream = new MemoryStream();
                tempImage.Save(memoryStream, imageFormat);
                tempImage.Dispose();

                data = memoryStream.ToArray();
                return new AnyBitmap(data);
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install System.Drawing from NuGet.", e);
            }
            catch (Exception e)
            {
                if (e is PlatformNotSupportedException or TypeInitializationException)
                {
#if NETSTANDARD
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw SystemDotDrawingPlatformNotSupported(e);
                    }
#endif
                }

                throw new Exception(e.Message, e);
            }
        }

        /// <summary>
        /// Implicitly casts to System.Drawing.Image objects from 
        /// <see cref="AnyBitmap"/>.
        /// <para>When your .NET Class methods use <see cref="AnyBitmap"/> as
        /// parameters or return types, you now automatically support 
        /// System.Drawing.Common as well.</para>
        /// <para>When casting to and from AnyBitmap, 
        /// please remember to dispose your original IronSoftware.Drawing.AnyBitmap object
        /// to avoid unnecessary memory allocation.</para>
        /// </summary>
        /// <param name="bitmap"><see cref="AnyBitmap"/> is implicitly cast to 
        /// a System.Drawing.Image.</param>
        public static implicit operator System.Drawing.Image(AnyBitmap bitmap)
        {
            try
            {
                return System.Drawing.Image.FromStream(bitmap.GetStream());
            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException("Please install System.Drawing from NuGet.", e);
            }
            catch (Exception e)
            {
                if (e is PlatformNotSupportedException or TypeInitializationException)
                {
#if NETSTANDARD
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw SystemDotDrawingPlatformNotSupported(e);
                    }
#endif
                }

                throw new Exception(e.Message, e);
            }
        }

        #endregion

        /// <summary>
        /// AnyBitmap destructor
        /// </summary>
        ~AnyBitmap()
        {
            Dispose(false);
        }

        /// <summary>
        /// Releases all resources used by this <see cref="AnyBitmap"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases all resources used by this <see cref="AnyBitmap"/>.
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_disposed)
                {
                    return;
                }
                if (IsImageLoaded())
                {
                    foreach (var x in GetInternalImages() ?? [])
                    {
                        x.Dispose();
                    }
                }
                _lazyImage = null;
                Binary = null;
                _disposed = true;
            }
        }

        #region Private Method

        private void LoadImage(Stream stream, bool preserveOriginalFormat)
        {
            // Optimization 1: If the stream is already a MemoryStream, we can get its
            // underlying array directly, avoiding a full copy cycle.
            if (stream is MemoryStream memoryStream)
            {
                LoadImage(memoryStream.ToArray(), preserveOriginalFormat);
                return;
            }

            // Optimization 2: If the stream can report its length (like a FileStream),
            // we can create a MemoryStream with the exact capacity needed. This avoids
            // multiple buffer re-allocations as the MemoryStream grows.
            if (stream.CanSeek)
            {
                // Ensure we read from the beginning of the stream.
                stream.Position = 0;
                using (var ms = new MemoryStream((int)stream.Length))
                {
                    stream.CopyTo(ms, 16 * 1024);
                    LoadImage(ms.ToArray(), preserveOriginalFormat);
                    return;
                }
            }

            // Fallback for non-seekable streams (e.g., a network stream).
            // This is the most memory-intensive path, but necessary for this stream type.
            // We use CopyTo for a cleaner implementation of the original logic.
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms, 16 * 1024);
                LoadImage(ms.ToArray(), preserveOriginalFormat);
            }


        }

        /// <summary>
        /// Master LoadImage method
        /// </summary>
        /// <param name="span"></param>
        /// <param name="preserveOriginalFormat"></param>
        private void LoadImage(ReadOnlySpan<byte> span, bool preserveOriginalFormat)
        {
            Binary = span.ToArray();
            if (Format is TiffFormat)
            {
                // Read frame count and original bits per pixel in a single metadata pass.
                var (frameCount, originalBitsPerPixel) = ReadTiffMetadataFast();

                // TIFFs are decoded into a 32bpp Rgba32 image (via LibTiff or ImageSharp), which
                // loses the original color depth. When preserving the original format, capture the
                // source bits per pixel from the TIFF metadata so BitsPerPixel reports it faithfully
                // (e.g. 1 for a black & white image) instead of the decoded 32bpp value.
                if (preserveOriginalFormat)
                {
                    _originalBitsPerPixel = originalBitsPerPixel;
                }

                if (frameCount > 1)
                {
                    _lazyImage = OpenTiffToImageSharp();
                }
                else
                {
                    // ImageSharp can load some single frame tiff, if failed we try again with LibTiff
                    _lazyImage = OpenImageToImageSharp(preserveOriginalFormat, tryWithLibTiff : true);
                }

            }
            else
            {
                _lazyImage = OpenImageToImageSharp(preserveOriginalFormat);
            }
        }

        private IEnumerable<Image> ImageFrameCollectionToImages(ImageFrameCollection imageFrames)
        {
            for (int i = 0; i < imageFrames.Count; i++)
            {
                yield return imageFrames.CloneFrame(i);
            }
        }

        private static AnyBitmap LoadSVGImage(string file, bool preserveOriginalFormat)
        {
            try

            {
                return new AnyBitmap(
                    DecodeSVG(file).Encode(SKEncodedImageFormat.Png, 100)
                    .ToArray(), preserveOriginalFormat);
            }
#if NETFRAMEWORK
            catch (DllNotFoundException e) when (e.Message.StartsWith(SvgSkiaInstallMessage, StringComparison.Ordinal) || e.Message.StartsWith(SkiaSharpNativeMessage, StringComparison.Ordinal))
            {
                // Svg.Skia is missing or an incompatible version, or libSkiaSharp is missing or incompatible; DecodeSVG's message already says so.
                throw;
            }
#endif
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException(
                    "Please install SkiaSharp from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException(
                    "Error while reading SVG image format.", e);
            }
        }

#if NETFRAMEWORK
        private const string SvgSkiaInstallMessage = "Please install Svg.Skia 5.2.3 or a later 5.x version from NuGet to load SVG images on .NET Framework.";

        private const string SkiaSharpNativeMessage = "The SkiaSharp native library (libSkiaSharp) could not be loaded. " +
            "Make sure the libSkiaSharp.dll from the SkiaSharp.NativeAssets.Win32 NuGet package, in the same version as SkiaSharp, is deployed with your application and matches the process architecture.";

        internal static DllNotFoundException SkiaSharpNativeMissing(Exception e)
        {
            if (e is DllNotFoundException && e.Message.StartsWith(SkiaSharpNativeMessage, StringComparison.Ordinal))
            {
                e = e.InnerException; // SkiaEngine already reported it; do not nest the same message twice.
            }

            return new DllNotFoundException($"{SkiaSharpNativeMessage} {e.GetBaseException().Message}", e);
        }

        /// <summary>
        /// SkiaSharp reports a libSkiaSharp.dll that is missing, for another architecture or from another SkiaSharp version
        /// (InvalidOperationException) as the cause of a TypeInitializationException.
        /// </summary>
        internal static bool IsSkiaSharpNativeMissing(Exception e)
        {
            bool fromSkiaSharp = false;
            for (; e != null; e = e.InnerException)
            {
                fromSkiaSharp |= e is TypeInitializationException t && t.TypeName.StartsWith("SkiaSharp.", StringComparison.Ordinal);
                bool namesLibrary = e.Message.Contains("libSkiaSharp");
                if ((e is DllNotFoundException or BadImageFormatException && (fromSkiaSharp || namesLibrary))
                    || (e is InvalidOperationException && fromSkiaSharp && namesLibrary))
                {
                    return true;
                }
            }

            return false;
        }
#endif

        private static SKBitmap DecodeSVG(string strInput)
        {
            try
            {
                return RenderSVG(strInput);
            }
#if NETFRAMEWORK
            catch (Exception e) when (IsSkiaSharpNativeMissing(e))
            {
                throw SkiaSharpNativeMissing(e);
            }
#endif
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException("Please install SkiaSharp.Svg " +
                    "from NuGet.", e);
            }
#if NETFRAMEWORK
            catch (FileNotFoundException e) when (e.FileName?.StartsWith("Svg.", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new DllNotFoundException(SvgSkiaInstallMessage + " Svg.Skia is not installed.", e);
            }
            catch (Exception e) when ((e is MissingMemberException || e is TypeLoadException || e is FileLoadException) && e.Message.IndexOf("Svg.", StringComparison.Ordinal) >= 0)
            {
                // An older Svg.Skia than the one this build was compiled against (FileLoadException), or a different major.
                throw new DllNotFoundException(SvgSkiaInstallMessage + " The installed Svg.Skia version is not compatible.", e);
            }
#endif
            catch (Exception e)
            {
                throw new NotSupportedException("Error while reading SVG image format.", e);
            }
        }

        // Kept separate so a missing SVG assembly surfaces inside DecodeSVG's try block (it fails when this method is JIT-compiled).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static SKBitmap RenderSVG(string strInput)
        {
#if NETFRAMEWORK
            using Svg.Skia.SKSvg svg = new();
#else
            SkiaSharp.Extended.Svg.SKSvg svg = new();
#endif
#if NETFRAMEWORK
            // Svg.Skia loads linked images, SVG files, stylesheets and fonts from the web and from disk by default, so an
            // untrusted SVG could read local files or send requests from a server. Only use what is inside the SVG itself.
            var options = new Svg.SvgDocumentLoadOptions { ExternalResources = Svg.SvgExternalResourcePolicy.SameDocumentAndDataOnly };
            _ = svg.Load(strInput, new Svg.Model.SvgParameters(null, null, null, options));
#else
            _ = svg.Load(strInput);
#endif

            SKBitmap toBitmap = new(
                (int)svg.Picture.CullRect.Width,
                (int)svg.Picture.CullRect.Height);
            using (SKCanvas canvas = new(toBitmap))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawPicture(svg.Picture);
                canvas.Flush();
            }

            return toBitmap;
        }

        private static PlatformNotSupportedException SystemDotDrawingPlatformNotSupported(Exception innerException)
        {
            return new PlatformNotSupportedException($"Microsoft has chosen " +
                $"to no longer support System.Drawing.Common on Linux or MacOS. " +
                $"To solve this please use another Bitmap type such as " +
                $"{typeof(System.Drawing.Bitmap)}, " +
                $"SkiaSharp or ImageSharp.\n\n" +
                $"https://docs.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/system-drawing-common-windows-only",
                innerException);
        }

        private static string GetMimeType(System.Drawing.Bitmap image)
        {
            Guid imgguid = image.RawFormat.Guid;
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageDecoders())
            {
                if (codec.FormatID == imgguid)
                {
                    return codec.MimeType;
                }
            }

            return "image/unknown";
        }

        private static string GetMimeType(System.Drawing.Image image)
        {
            Guid imgguid = image.RawFormat.Guid;
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageDecoders())
            {
                if (codec.FormatID == imgguid)
                {
                    return codec.MimeType;
                }
            }

            return "image/unknown";
        }

        /// <summary>
        /// Decodes like SKBitmap.Decode, except that a PNG with missing image data throws. SKBitmap.Decode returns the
        /// rows it could read and does not report it, while loading such a PNG fails on every target. Other formats keep
        /// the partial image.
        /// </summary>
        /// <returns>The bitmap, or null when SkiaSharp cannot decode the data (for example TIFF).</returns>
        private static SKBitmap DecodeWithSkiaSharp(byte[] data)
        {
            using SKData skData = SKData.CreateCopy(data);
            using SKCodec codec = SKCodec.Create(skData);
            if (codec == null)
            {
                return null;
            }

            SKImageInfo info = codec.Info;
            if (info.AlphaType == SKAlphaType.Unpremul)
            {
                info.AlphaType = SKAlphaType.Premul;
            }

            // SKBitmap.Decode drops the colour space in SkiaSharp 2 and keeps it from SkiaSharp 3 on. The app decides
            // which version is loaded, so check at run time.
            if (typeof(SKBitmap).Assembly.GetName().Version.Major < 3)
            {
                info.ColorSpace = null;
            }

            var bitmap = new SKBitmap(info);
            SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
            bool incomplete = result == SKCodecResult.IncompleteInput;
            bool isPng = codec.EncodedFormat == SKEncodedImageFormat.Png;
            if (result == SKCodecResult.Success || (incomplete && !isPng))
            {
                return bitmap;
            }

            bitmap.Dispose();
            return incomplete
                ? throw new NotSupportedException("Image cannot be loaded. The PNG data is incomplete.")
                : null;
        }

        private static SKImage OpenTiffToSKImage(AnyBitmap anyBitmap)
        {
            SKBitmap skBitmap = OpenTiffToSKBitmap(anyBitmap);
            if (skBitmap != null)
            {
                return SKImage.FromBitmap(skBitmap);
            }

            return null;
        }

        private static SKBitmap OpenTiffToSKBitmap(AnyBitmap anyBitmap)
        {
            try
            {
                // create a memory stream out of them
                using MemoryStream tiffStream = new(anyBitmap.Binary);

                // open a TIFF stored in the stream
                using var tifImg = Tiff.ClientOpen("in-memory", "r", tiffStream, new TiffStream());

                // read the dimensions
                int width = tifImg.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
                int height = tifImg.GetField(TiffTag.IMAGELENGTH)[0].ToInt();

                // create the bitmap
                var bitmap = new SKBitmap();
                var info = new SKImageInfo(width, height);

                // create the buffer that will hold the pixels
                int[] raster = new int[width * height];

                // get a pointer to the buffer, and give it to the bitmap
                var ptr = GCHandle.Alloc(raster, GCHandleType.Pinned);
                _ = bitmap.InstallPixels(info, ptr.AddrOfPinnedObject(), info.RowBytes, (addr, ctx) => ptr.Free(), null);

                // read the image into the memory buffer
                if (!tifImg.ReadRGBAImageOriented(width, height, raster, Orientation.TOPLEFT))
                {
                    // not a valid TIF image.
                    return null;
                }

                // swap the red and blue because SkiaSharp may differ from the tiff
                if (SKImageInfo.PlatformColorType == SKColorType.Bgra8888)
                {
                    SKSwizzle.SwapRedBlue(ptr.AddrOfPinnedObject(), raster.Length);
                }

                return bitmap;

            }
            catch (DllNotFoundException e)
            {
                throw new DllNotFoundException("Please install BitMiracle.LibTiff.NET from NuGet.", e);
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while reading TIFF image format.", e);
            }
        }

        /// <summary>
        /// Disable warning message written to console by BitMiracle.LibTiff.NET.
        /// </summary>
        private class DisableErrorHandler : TiffErrorHandler
        {
            public override void WarningHandler(Tiff tif, string method, string format, params object[] args)
            {
                // do nothing, ie, do not write warnings to console
            }
            public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
            {
                // do nothing ie, do not write warnings to console
            }
        }

        /// <summary>
        /// Reads lightweight TIFF metadata, i.e. the number of frames (directories) and the original
        /// bits per pixel of the first frame (BitsPerSample x SamplesPerPixel), in a single pass,
        /// without fully decoding the image.
        /// </summary>
        /// <returns>A tuple of the frame count (defaults to 1 if it cannot be read) and the original
        /// bits per pixel of the first frame (<c>null</c> if it cannot be determined).</returns>
        private (int FrameCount, int? BitsPerPixel) ReadTiffMetadataFast()
        {
            try
            {
                using var tiffStream = new MemoryStream(Binary);

                // Disable error messages for fast check
                Tiff.SetErrorHandler(new DisableErrorHandler());

                using var tiff = Tiff.ClientOpen("in-memory", "r", tiffStream, new TiffStream());
                if (tiff == null) return (1, null); // Default to single frame if can't read

                // Read frame-0 depth before NumberOfDirectories(), which may move the active directory.
                int? bitsPerPixel = ReadDirectoryBitsPerPixel(tiff);

                int frameCount = tiff.NumberOfDirectories();

                return (frameCount, bitsPerPixel);
            }
            catch
            {
                return (1, null); // Default to single frame / unknown depth on any error
            }
        }

        /// <summary>
        /// Reads the original bits per pixel (BitsPerSample x SamplesPerPixel) of the TIFF directory
        /// that is currently active on <paramref name="tiff"/>.
        /// </summary>
        /// <returns>The bits per pixel, or <c>null</c> if it cannot be determined.</returns>
        private static int? ReadDirectoryBitsPerPixel(Tiff tiff)
        {
            FieldValue[] bitsPerSampleField = tiff.GetField(TiffTag.BITSPERSAMPLE);
            FieldValue[] samplesPerPixelField = tiff.GetField(TiffTag.SAMPLESPERPIXEL);

            // BitsPerSample defaults to 1 and SamplesPerPixel defaults to 1 per the TIFF spec.
            int bitsPerSample = bitsPerSampleField != null ? bitsPerSampleField[0].ToInt() : 1;
            int samplesPerPixel = samplesPerPixelField != null ? samplesPerPixelField[0].ToInt() : 1;
            int bitsPerPixel = bitsPerSample * samplesPerPixel;

            return bitsPerPixel > 0 ? bitsPerPixel : (int?)null;
        }

        private Lazy<IReadOnlyList<Image>> OpenTiffToImageSharp()
        {
            return new Lazy<IReadOnlyList<Image>>(() =>
            {
                try
                {
                    return InternalLoadTiff();
                }
                catch (DllNotFoundException e)
                {
                    throw new DllNotFoundException("Please install BitMiracle.LibTiff.NET from NuGet.", e);
                }
                catch (Exception e)
                {
                    throw new NotSupportedException("Error while reading TIFF image format.", e);
                }
            });
        }

        private IReadOnlyList<Image> InternalLoadTiff()
        {
            // Decode a TIFF that already lives in the in-memory Binary buffer.
            using MemoryStream tiffStream = new(Binary);

            // Disable warning messages
            Tiff.SetErrorHandler(new DisableErrorHandler());

            // open a TIFF stored in the stream
            using Tiff tiff = Tiff.ClientOpen("in-memory", "r", tiffStream, new TiffStream());
            if (tiff == null)
            {
                throw new NotSupportedException("Could not read image");
            }

            return ReadTiffFrames(tiff);
        }

        /// <summary>
        /// Reads every (non-thumbnail) directory of an already-open <see cref="Tiff"/>
        /// into a list of ImageSharp images, decoding one page at a time.
        /// </summary>
        /// <remarks>
        /// The supplied <paramref name="tiff"/> may be backed by any stream - an
        /// in-memory buffer or a <see cref="FileStream"/>. Decoding is performed one
        /// page at a time, and when the source is a file LibTiff seeks to each
        /// directory on demand, so the whole file is never read into a single buffer.
        /// This is what allows multi-page TIFF files larger than 2 GB to be loaded:
        /// the total file size is unbounded and only an individual page must fit
        /// within a single decode buffer. Note that the decoded pages are all
        /// retained together in the returned list, so the resident memory of the
        /// result still scales with page count multiplied by decoded page size.
        /// </remarks>
        private List<Image> ReadTiffFrames(Tiff tiff)
        {
            int imageWidth = 0;
            int imageHeight = 0;
            double imageXResolution = 0;
            double imageYResolution = 0;

            SetTiffCompression(tiff);

            List<Image> images = new();
            // Original source depth per decoded frame, kept in the same order as 'images' (thumbnails
            // are skipped in both) so GetAllFrames can report each frame's true source depth.
            List<int?> framesBitsPerPixel = new();

            int index = 0;
            do
            {
                if (!IsThumbnail(tiff))
                {
                    var (width, height, horizontalResolution, verticalResolution) = SetWidthHeight(tiff, index, ref imageWidth, ref imageHeight, ref imageXResolution, ref imageYResolution);

                    // A single page is still decoded into one RGBA buffer, so its pixel
                    // count is bounded by the .NET single-array index limit. Multi-page
                    // files of any total size are fine as long as each page fits.
                    long pixelCount = (long)width * height;
                    if (pixelCount > MaxSingleFrameRasterPixels)
                    {
                        throw new NotSupportedException(
                            $"TIFF page {index} is {width}x{height} ({pixelCount:N0} pixels), which exceeds the maximum of " +
                            $"{MaxSingleFrameRasterPixels:N0} pixels that can be decoded into a single buffer. " +
                            "Split this page into smaller images before loading.");
                    }

                    // Capture this page's original depth before ReadRGBAImage decodes it to 32bpp.
                    int? frameBitsPerPixel = ReadDirectoryBitsPerPixel(tiff);

                    // Read the image into the memory buffer
                    int[] raster = new int[height * width];
                    if (!tiff.ReadRGBAImage(width, height, raster))
                    {
                        throw new NotSupportedException("Could not read image");
                    }

                    var bits = PrepareByteArray(raster, width, height, 32);

                    var image = Image.LoadPixelData<Rgba32>(bits, width, height);

                    image.Metadata.HorizontalResolution = horizontalResolution;
                    image.Metadata.VerticalResolution = verticalResolution;
                    images.Add(image);
                    framesBitsPerPixel.Add(frameBitsPerPixel);

                    //Note1: it might be some case that the bytes of current Image is smaller/bigger than the original tiff
                    //Note2: 'yield return' make it super slow
                }

                index++;
            }
            while (tiff.ReadDirectory());

            _framesOriginalBitsPerPixel = framesBitsPerPixel;
            return images;
        }

        // .NET indexes arrays with a 32-bit integer, so a single byte[] (and therefore
        // File.ReadAllBytes) cannot exceed Array.MaxLength (~2,147,483,591 bytes). Files
        // above the threshold below are routed to a streaming loader for TIFF, or
        // rejected with a clear message for formats that have no page-based streaming
        // decoder. The threshold is deliberately set a little below Array.MaxLength as a
        // safety margin: allocating a byte[] right at the limit is fragile (large object
        // heap pressure and borderline OutOfMemoryException). The narrow band between
        // this value and Array.MaxLength means a non-TIFF file in that range is now
        // rejected rather than loaded; that is an intentional, conservative trade-off.
        private const long MaxInMemoryFileBytes = 2_000_000_000L;

        // An Rgba32 page is decoded into one byte[] of width*height*4 bytes; a
        // single .NET array is capped at int.MaxValue bytes, so a page may hold at
        // most ~536M pixels regardless of how large the overall file is.
        private const long MaxSingleFrameRasterPixels = int.MaxValue / 4;

        /// <summary>
        /// Loads an image from a file, transparently handling files that are too
        /// large to fit in a single in-memory buffer. Large multi-page TIFF files
        /// are streamed page-by-page from disk; other oversized formats raise a
        /// clear, actionable exception instead of the opaque .NET array-size error.
        /// </summary>
        /// <remarks>
        /// <paramref name="preserveOriginalFormat"/> only applies to the normal
        /// in-memory route. On the streaming route (a TIFF above the in-memory size
        /// limit) pages are always decoded to Rgba32 by LibTiff, so the flag has no
        /// effect there.
        /// </remarks>
        private void LoadImageFromFile(string file, bool preserveOriginalFormat)
        {
            long length;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch
            {
                // Surface the real access/IO error from the read below.
                length = 0;
            }

            if (length > MaxInMemoryFileBytes)
            {
                if (IsTiffFile(file))
                {
                    // Stream the TIFF page-by-page; never materialise the whole file.
                    LoadLargeTiffFromFile(file, preserveOriginalFormat);
                    return;
                }

                throw new NotSupportedException(
                    $"The image file '{file}' is {length:N0} bytes, which exceeds the ~2 GB limit for loading an " +
                    "image into a single memory buffer. Large multi-page TIFF files are supported via streaming; " +
                    "other formats must be split into smaller files before loading.");
            }

            LoadImage(File.ReadAllBytes(file), preserveOriginalFormat);
        }

        /// <summary>
        /// Lightweight TIFF detection that reads only the 4-byte file header,
        /// avoiding any full-file read. Recognises both classic TIFF (version 42,
        /// 0x2A) and BigTIFF (version 43, 0x2B) in little-endian (II) and big-endian
        /// (MM) byte order. BigTIFF detection is essential here because it is the
        /// format typically used for the multi-gigabyte files this loader targets.
        /// </summary>
        private static bool IsTiffFile(string file)
        {
            try
            {
                using FileStream fs = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] header = new byte[4];
                int read = fs.Read(header, 0, 4);
                return read == 4 &&
                       ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00) ||  // II classic
                        (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A) ||  // MM classic
                        (header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2B && header[3] == 0x00) ||  // II BigTIFF
                        (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2B));   // MM BigTIFF
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Loads a TIFF that is too large to fit in a single in-memory buffer by
        /// streaming it directly from disk. LibTiff reads one directory (page) at a
        /// time through the underlying <see cref="FileStream"/>, so the entire file
        /// is never allocated as one array, enabling TIFF files larger than 2 GB.
        /// </summary>
        /// <param name="file">A fully qualified path to a TIFF file.</param>
        /// <param name="preserveOriginalFormat">When <c>true</c>, report the source
        /// color depth from <see cref="BitsPerPixel"/> (as <see cref="FromFile(string)"/>
        /// does) instead of the decoded 32bpp value. The pixels are always decoded to
        /// Rgba32 on this path regardless of the flag.</param>
        private void LoadLargeTiffFromFile(string file, bool preserveOriginalFormat)
        {
            Tiff.SetErrorHandler(new DisableErrorHandler());

            List<Image> frames;
            using (FileStream fileStream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            using (Tiff tiff = Tiff.ClientOpen(file, "r", fileStream, new TiffStream()))
            {
                if (tiff == null)
                {
                    throw new NotSupportedException(
                        $"Unable to open the TIFF file '{file}'. The file may be corrupted or in an unsupported format.");
                }

                try
                {
                    // ReadTiffFrames also populates _framesOriginalBitsPerPixel (per-frame source depth).
                    frames = ReadTiffFrames(tiff);
                }
                catch (DllNotFoundException e)
                {
                    throw new DllNotFoundException("Please install BitMiracle.LibTiff.NET from NuGet.", e);
                }
            }

            if (frames.Count == 0)
            {
                throw new NotSupportedException(
                    $"The TIFF file '{file}' was opened but contained no decodable image pages.");
            }

            if (preserveOriginalFormat)
            {
                _originalBitsPerPixel = _framesOriginalBitsPerPixel != null && _framesOriginalBitsPerPixel.Count > 0
                    ? _framesOriginalBitsPerPixel[0]
                    : null;
            }

            // Hold the decoded pages directly. Binary is deliberately NOT set: the
            // source file may be larger than a single byte[] can hold. The
            // _streamedFromTiff flag tells the Binary getter to re-encode the pages as
            // a multi-page TIFF on demand (so GetImageFormat/GetBytes report TIFF like
            // FromFile), rather than the default single-frame encoder.
            _streamedFromTiff = true;
            _lazyImage = new Lazy<IReadOnlyList<Image>>(() => frames);
            ForceLoadLazyImage();
        }

        private Lazy<IReadOnlyList<Image>> OpenImageToImageSharp(bool preserveOriginalFormat, bool tryWithLibTiff = false)
        {
            return new Lazy<IReadOnlyList<Image>>(() =>
            {
                try
                {
                    Image img;
                    if (preserveOriginalFormat)
                    {
                        img = DecodeLoader.Load(Binary);
                    }
                    else
                    {
                        PreserveOriginalFormat = preserveOriginalFormat;
                        img = DecodeLoader.Load<Rgba32>(Binary);
                        if (Format.Name == "PNG")
                            img.Mutate(img => img.BackgroundColor(Color.White));
                    }

                    CorrectImageSharp(img);

                    return [img];
                }
#if NETFRAMEWORK
                catch (Exception e) when (IsSkiaSharpNativeMissing(e))
                {
                    throw SkiaSharpNativeMissing(e);
                }
#endif
                catch (DllNotFoundException e)
                {
                    throw new DllNotFoundException(
                        "Please install SixLabors.ImageSharp from NuGet.", e);
                }
                catch (Exception e)
                {
                    return tryWithLibTiff
                        ? InternalLoadTiff()
                        : throw new NotSupportedException(LoadErrorMessage(e), e);
                }
            });
        }

        private string LoadErrorMessage(Exception e)
        {
            const string message = "Image could not be loaded. ";
            byte[] data = Binary;
            if (data == null || data.Length == 0)
            {
                return message + "The image data is empty.";
            }

            IImageFormat format = null;
            try
            {
                format = Format;
            }
            catch (Exception)
            {
                // Newer ImageSharp versions throw when they do not recognise the format.
            }

            return format == null
                ? message + "File format is not supported."
                : message + $"The {format.Name} data is damaged, incomplete or not supported: {e.Message}";
        }

        private void CorrectImageSharp(Image img)
        {

            // Fix if the input image is auto-rotated; this issue is acknowledged by SixLabors.ImageSharp community
            // ref: https://github.com/SixLabors/ImageSharp/discussions/2685
            img.Mutate(x => x.AutoOrient());

            var resolutionUnit = img.Metadata.ResolutionUnits;
            var horizontal = img.Metadata.HorizontalResolution;
            var vertical = img.Metadata.VerticalResolution;

            // Check if image metadata is accurate already
            switch (resolutionUnit)
            {
                case EnginePixelResolutionUnit.PixelsPerMeter:
                    // Convert to pixels per inch (1 metre = 39.3701 inches). Round to the nearest DPI: files store whole
                    // pixels per metre, so 72 DPI is written as 2835 (72.009) and 300 DPI as 11811 (299.9994).
                    img.Metadata.ResolutionUnits = EnginePixelResolutionUnit.PixelsPerInch;
                    img.Metadata.HorizontalResolution = Math.Round(horizontal / 39.3701, MidpointRounding.AwayFromZero);
                    img.Metadata.VerticalResolution = Math.Round(vertical / 39.3701, MidpointRounding.AwayFromZero);
                    break;
                case EnginePixelResolutionUnit.PixelsPerCentimeter:
                    // Convert metadata of the resolution unit to pixel per inch to match the conversion below of 1 inch = 2.54 centimeters
                    img.Metadata.ResolutionUnits = EnginePixelResolutionUnit.PixelsPerInch;
                    img.Metadata.HorizontalResolution = Math.Round(horizontal * 2.54, MidpointRounding.AwayFromZero);
                    img.Metadata.VerticalResolution = Math.Round(vertical * 2.54, MidpointRounding.AwayFromZero);
                    break;
                default:
                    // No changes required due to teh metadata are accurate already
                    break;
            }
        }

        private void SetTiffCompression(Tiff tiff)
        {
            Compression tiffCompression = tiff.GetField(TiffTag.COMPRESSION) != null && tiff.GetField(TiffTag.COMPRESSION).Length > 0
                                                        ? (Compression)tiff.GetField(TiffTag.COMPRESSION)[0].ToInt()
                                                        : Compression.NONE;

            TiffCompression = tiffCompression switch
            {
                Compression.CCITTRLE => TiffCompression.Ccitt1D,
                Compression.CCITTFAX3 => TiffCompression.CcittGroup3Fax,
                Compression.CCITTFAX4 => TiffCompression.CcittGroup4Fax,
                Compression.JPEG => TiffCompression.Jpeg,
                Compression.OJPEG => TiffCompression.OldJpeg,
                Compression.NEXT => TiffCompression.NeXT,
                Compression.PACKBITS => TiffCompression.PackBits,
                Compression.THUNDERSCAN => TiffCompression.ThunderScan,
                Compression.DEFLATE => TiffCompression.Deflate,
                _ => TiffCompression.Lzw
            };
        }

        /// <summary>
        /// Determines if a TIFF frame contains a thumbnail.
        /// </summary>
        /// <param name="tiff">The <see cref="Tiff"/> which set number of directory to analyze.</param>
        /// <returns>True if the frame contains a thumbnail, otherwise false.</returns>
        private bool IsThumbnail(Tiff tiff)
        {
            FieldValue[] subFileTypeFieldValue = tiff.GetField(TiffTag.SUBFILETYPE);

            // Current thumbnail identification relies on the SUBFILETYPE tag with a value of FileType.REDUCEDIMAGE.
            // This may need refinement in the future to include additional checks
            // (e.g., FileType.COMPRESSION is NONE, Image Dimensions).
            return subFileTypeFieldValue != null && subFileTypeFieldValue.Length > 0
                && (FileType)subFileTypeFieldValue[0].Value == FileType.REDUCEDIMAGE;
        }

        private ReadOnlySpan<byte> PrepareByteArray(int[] raster, int width, int height,int bitsPerPixel)
        {
            int stride = 4 * ((width * bitsPerPixel + 31) / 32);

            byte[] bits = new byte[stride * height];

            // If no extra padding exists, copy entire rows at once.
            if (stride == width * 4 && true)
            {
                int bytesPerRow = stride;
                for (int y = 0; y < height; y++)
                {
                    int srcByteIndex = y * bytesPerRow;
                    int destByteIndex = (height - y - 1) * bytesPerRow;
                    Buffer.BlockCopy(raster, srcByteIndex, bits, destByteIndex, bytesPerRow);
                }
            }
            else
            {
                // Fallback to per-pixel processing if stride includes padding.
                for (int y = 0; y < height; y++)
                {
                    int rasterOffset = y * width;
                    int bitsOffset = (height - y - 1) * stride;
                    for (int x = 0; x < width; x++)
                    {
                        int rgba = raster[rasterOffset++];
                        bits[bitsOffset++] = (byte)(rgba & 0xff); // R
                        bits[bitsOffset++] = (byte)((rgba >> 8) & 0xff); // G
                        bits[bitsOffset++] = (byte)((rgba >> 16) & 0xff); // B
                        bits[bitsOffset++] = (byte)((rgba >> 24) & 0xff); // A
                    }
                }
            }

            return bits;
        }

        private (int width, int height, double horizontalResolution, double verticalResolution) SetWidthHeight(Tiff tiff, int index, ref int imageWidth, ref int imageHeight, ref double imageXResolution, ref double imageYResolution)
        {
            // Find the width and height of the image
            FieldValue[] value = tiff.GetField(TiffTag.IMAGEWIDTH);
            int width = value[0].ToInt();

            value = tiff.GetField(TiffTag.IMAGELENGTH);
            int height = value[0].ToInt();

            // If resolutions are null due to damaged files, return the default value of 96
            value = tiff.GetField(TiffTag.XRESOLUTION);
            double? xResolution = value?.FirstOrDefault().ToDouble();

            value = tiff.GetField(TiffTag.YRESOLUTION);
            double? yResolution = value?.FirstOrDefault().ToDouble();

            // XResolution/YResolution are per ResolutionUnit: convert centimetres to inches (the multi-frame
            // writer stores pixels-per-metre sources per centimetre). Round to the nearest DPI, because the
            // rational values are rarely exact (96 DPI is stored as 37.795 per cm).
            value = tiff.GetField(TiffTag.RESOLUTIONUNIT);
            double toInch = value != null && (ResUnit)value[0].ToInt() == ResUnit.CENTIMETER ? 2.54 : 1;
            double horizontalResolution = xResolution is > 0 ? Math.Round(xResolution.Value * toInch, MidpointRounding.AwayFromZero) : 96;
            double verticalResolution = yResolution is > 0 ? Math.Round(yResolution.Value * toInch, MidpointRounding.AwayFromZero) : 96;

            if (index == 0)
            {
                if (width == 0 || height == 0)
                {
                    throw new NotSupportedException("Width or Height of the first image can't be 0.");
                }
                else
                {
                    imageWidth = width;
                    imageHeight = height;
                }
            }
            else
            {
                if (width == 0)
                {
                    width = imageWidth;
                }
                if (height == 0)
                {
                    height = imageHeight;
                }
            }

            return (width, height, horizontalResolution, verticalResolution);
        }

        private static List<AnyBitmap> CreateAnyBitmaps(IEnumerable<string> imagePaths)
        {
            List<AnyBitmap> bitmaps = new();
            foreach (string imagePath in imagePaths)
            {
                bitmaps.Add(FromFile(imagePath));
            }

            return bitmaps;
        }


        private static void FindMaxWidthAndHeight(IEnumerable<Image> images, out int maxWidth, out int maxHeight)
        {
            maxWidth = images.Select(img => img.Width).Max();
            maxHeight = images.Select(img => img.Height).Max();
        }

        private static void FindMaxWidthAndHeight(IEnumerable<AnyBitmap> images, out int maxWidth, out int maxHeight)
        {
            maxWidth = images.Select(img => img.Width).Max();
            maxHeight = images.Select(img => img.Height).Max();
        }

        private int GetStride(Image source = null)
        {
            if (source == null)
            {
                // Use the in-memory pixel depth (not the reported original BitsPerPixel) so the
                // stride stays consistent with the decoded pixel data exposed by GetFirstPixelData.
                return 4 * (((Width * InMemoryBitsPerPixel) + 31) / 32);
            }
            else
            {
                return 4 * (((source.Width * source.PixelType.BitsPerPixel) + 31) / 32);
            }
        }

        private IntPtr GetFirstPixelData()
        {
            var image = GetFirstInternalImage();

            if(image is not Image<Rgba32>)
            {
                image = image.CloneAs<Rgba32>();
            }

            Image<Rgba32> rgbaImage = (Image<Rgba32>)image;
            byte[] pixelBytes = new byte[rgbaImage.Width * rgbaImage.Height * Unsafe.SizeOf<Rgba32>()];

            rgbaImage.CopyPixelDataTo(pixelBytes);
            ConvertRGBAtoBGRA(pixelBytes, rgbaImage.Width, rgbaImage.Height);

            IntPtr result = Marshal.AllocHGlobal(pixelBytes.Length);
            Marshal.Copy(pixelBytes, 0, result, pixelBytes.Length);

            return result;
        }

        private static void ConvertRGBAtoBGRA(byte[] data, int width, int height, int samplesPerPixel = 4)
        {
            int stride = data.Length / height;

            for (int y = 0; y < height; y++)
            {
                int offset = stride * y;
                int strideEnd = offset + (width * samplesPerPixel);

                for (int i = offset; i < strideEnd; i += samplesPerPixel)
                {
                    (data[i], data[i + 2]) = (data[i + 2], data[i]);
                }
            }
        }

        private Color GetPixelColor(int x, int y)
        {
            switch (GetFirstInternalImage())
            {
                case Image<Rgba32> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Rgb24> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Abgr32> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Argb32> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Bgr24> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Bgra32> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Rgb48> imageAsFormat:
                    return imageAsFormat[x, y];
                case Image<Rgba64> imageAsFormat:
                    return imageAsFormat[x, y];
                default:
                    //Fallback

                    //We didn't have Converter to IronSoftware.Drawing.Color for other pixel format
                    //A8, L8, L16, La16, Bgr565, Bgra4444, RgbaVector

                    //CloneAs() is expensive!
                    //Can throw out of memory exception, when this fucntion get called too much
                    using (Image<Rgb24> converted = GetFirstInternalImage().CloneAs<Rgb24>())
                    {
                        return converted[x, y];
                    }
            }
        }

        private void SetPixelColor(int x, int y, Color color)
        {
            switch (GetFirstInternalImage())
            {
                case Image<Rgba32> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Rgb24> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Abgr32> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Argb32> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Bgr24> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Bgra32> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Rgb48> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                case Image<Rgba64> imageAsFormat:
                    imageAsFormat[x, y] = color;
                    break;
                default:
                    (GetFirstInternalImage() as Image<Rgba32>)[x, y] = color;
                    break;
            }
            IsDirty = true;
        }

        private void LoadAndResizeImage(AnyBitmap original, int width, int height)
        {
            // Capture the source's decoded images up front so we are independent of the original's
            // lifetime. Every page/frame is resized so multi-page TIFFs keep their frame count.
            IReadOnlyList<Image> sourceImages = original.GetInternalImages();

            _lazyImage = new Lazy<IReadOnlyList<Image>>(() =>
            {
                // Resize a clone of each page/frame so the source pixel type (and therefore its
                // color depth) is preserved.
                var resized = sourceImages
                    .Select(img => img.Clone(c => c.Resize(width, height)))
                    .ToList();

                using (var memoryStream = new MemoryStream())
                {
                    resized[0].Save(memoryStream, GetDefaultImageEncoder(resized[0].Width, resized[0].Height));
                    Binary = memoryStream.ToArray();
                }

                return resized;
            });

            ForceLoadLazyImage();
        }

        private IImageEncoder GetDefaultImageExportEncoder(ImageFormat format = ImageFormat.Default, int lossy = 100)
        {
            return format switch
            {
                ImageFormat.Jpeg => new JpegEncoder()
                {
                    Quality = lossy,
#if NET6_0_OR_GREATER && !NET8_0_OR_GREATER
                    ColorType = JpegEncodingColor.Rgb
#else
                    ColorType = JpegColorType.Rgb
#endif
                },
                ImageFormat.Gif => new GifEncoder(),
                ImageFormat.Png => GetDefaultPngEncoder(),
                ImageFormat.Webp => new WebpEncoder() { Quality = lossy },
                ImageFormat.Tiff => new TiffEncoder()
                {
                    Compression = TiffCompression

                },
                _ => GetDefaultImageEncoder(Width, Height)
            };
        }

        private PngEncoder GetDefaultPngEncoder()
        {
#if NET8_0_OR_GREATER
            // ImageSharp 3 picked the PNG color type/bit depth as: source PngMetadata if the image
            // came from a PNG, otherwise a suggestion based on the pixel type. ImageSharp 4 still
            // honors the source PngMetadata, but for any other source it falls back to 8-bit
            // RgbWithAlpha. Reproduce the ImageSharp 3 behavior so net8 output matches net6.
            Image image = GetFirstInternalImage();
            if (image.Metadata.DecodedImageFormat is PngFormat)
            {
                return new PngEncoder();
            }

            // Same per-pixel-type table as ImageSharp 3's encoder (anything not listed fell back
            // to 8-bit RgbWithAlpha there too).
            (PngColorType colorType, PngBitDepth bitDepth) = image switch
            {
                Image<A8> => (PngColorType.GrayscaleWithAlpha, PngBitDepth.Bit8),
                Image<L8> => (PngColorType.Grayscale, PngBitDepth.Bit8),
                Image<L16> => (PngColorType.Grayscale, PngBitDepth.Bit16),
                Image<La16> => (PngColorType.GrayscaleWithAlpha, PngBitDepth.Bit8),
                Image<La32> => (PngColorType.GrayscaleWithAlpha, PngBitDepth.Bit16),
                Image<Rgb24> or Image<Bgr24> => (PngColorType.Rgb, PngBitDepth.Bit8),
                Image<Rgb48> => (PngColorType.Rgb, PngBitDepth.Bit16),
                Image<Rgba64> or Image<RgbaVector> => (PngColorType.RgbWithAlpha, PngBitDepth.Bit16),
                _ => (PngColorType.RgbWithAlpha, PngBitDepth.Bit8)
            };

            return new PngEncoder { ColorType = colorType, BitDepth = bitDepth };
#else
            return new PngEncoder();
#endif
        }

        private static ImageFormat GetImageFormat(string filename)
        {
            if (string.IsNullOrEmpty(filename))
            {
                throw new FileNotFoundException("Please provide filename.");
            }

            if (filename.ToLower().EndsWith("png"))
            {
                return ImageFormat.Png;
            }
            else if (filename.ToLower().EndsWith("jpg") || filename.ToLower().EndsWith("jpeg"))
            {
                return ImageFormat.Jpeg;
            }
            else if (filename.ToLower().EndsWith("webp"))
            {
                return ImageFormat.Jpeg;
            }
            else if (filename.ToLower().EndsWith("gif"))
            {
                return ImageFormat.Gif;
            }
            else if (filename.ToLower().EndsWith("tif") || filename.ToLower().EndsWith("tiff"))
            {
                return ImageFormat.Tiff;
            }
            else
            {
                return ImageFormat.Bmp;
            }
        }

        private static async Task<Stream> LoadUriAsync(Uri uri)
        {
            using HttpClient httpClient = new();
            MemoryStream memoryStream = new();
            using Stream stream = await httpClient.GetStreamAsync(uri);
            await stream.CopyToAsync(memoryStream);
            memoryStream.Position = 0;
            return memoryStream;
        }

        object ICloneable.Clone()
        {
            return this.Clone();
        }

        /// <summary>
        /// return BmpEncoder for small image and PngEncoder for large image
        /// </summary>
        /// <param name="imageWidth"></param>
        /// <param name="imageHeight"></param>
        /// <returns></returns>
        private static IImageEncoder GetDefaultImageEncoder(int imageWidth, int imageHeight)
        {
#if NET8_0_OR_GREATER
            return new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Bit32, SupportTransparency = true };
#else
            return new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel32, SupportTransparency = true };
#endif
        }

        private static void InternalSaveAsMultiPageTiff(IEnumerable<Image> images, Stream stream)
        {
            using (Tiff output = Tiff.ClientOpen("in-memory", "w", null, new NonClosingTiffStream(stream)))
            {
                foreach (var image in images)
                {
                    int width = image.Width;
                    int height = image.Height;
                    int stride = width * 4; // RGBA => 4 bytes per pixel

                    // Convert to byte[] in BGRA format as required by LibTiff
                    byte[] buffer = new byte[height * stride];

                    switch (image)
                    {
                        case Image<Rgb24> imageAsFormat:
                            {
                                // Rgb24 is 3 bytes/pixel, but the buffer/stride above and the
                                // TIFF tags below are 4 samples/pixel (RGBA). Copying the 3-bpp
                                // data directly would leave each row short by 'width' bytes,
                                // shifting every subsequent row and corrupting the page. Convert
                                // to Rgba32 so the bytes line up with the 4-bpp layout.
                                using var rgba = imageAsFormat.CloneAs<Rgba32>();
                                rgba.CopyPixelDataTo(buffer);
                            }
                            break;
                        case Image<Abgr32> imageAsFormat:
                            {
                                // 4 bytes/pixel, but the bytes are A,B,G,R. The wrong sample
                                // order for PHOTOMETRIC.RGB (which expects R,G,B,A). Convert to
                                // Rgba32 so the channels are not written swapped.
                                using var rgba = imageAsFormat.CloneAs<Rgba32>();
                                rgba.CopyPixelDataTo(buffer);
                            }
                            break;
                        case Image<Argb32> imageAsFormat:
                            {
                                // Bytes are A,R,G,B; convert to Rgba32 for correct channel order.
                                using var rgba = imageAsFormat.CloneAs<Rgba32>();
                                rgba.CopyPixelDataTo(buffer);
                            }
                            break;
                        case Image<Bgr24> imageAsFormat:
                            {
                                // Bgr24 is likewise 3 bytes/pixel; convert to Rgba32 for the
                                // same reason as Rgb24 above (this also yields the correct
                                // R,G,B sample order under PHOTOMETRIC.RGB).
                                using var rgba = imageAsFormat.CloneAs<Rgba32>();
                                rgba.CopyPixelDataTo(buffer);
                            }
                            break;
                        case Image<Bgra32> imageAsFormat:
                            {
                                // Bytes are B,G,R,A; convert to Rgba32 so they are not written
                                // channel-swapped under PHOTOMETRIC.RGB.
                                using var rgba = imageAsFormat.CloneAs<Rgba32>();
                                rgba.CopyPixelDataTo(buffer);
                            }
                            break;
                        default:
                            (image as Image<Rgba32>).CopyPixelDataTo(buffer);
                            break;
                    }


                    //Note: TiffMetadata in current ImageSharp 3.1.8 is not good enough. but in the main branch of ImageSharp it looks good.
                    //TODO: revisit this TiffMetadata once release version of ImageSharp include new TiffMetadata implementation.
                    //TiffMetadata metadata = image.Metadata.GetTiffMetadata();

                    switch (image.Metadata.ResolutionUnits)
                    {
                        case EnginePixelResolutionUnit.AspectRatio:
                            output.SetField(TiffTag.XRESOLUTION, image.Metadata.HorizontalResolution);
                            output.SetField(TiffTag.YRESOLUTION, image.Metadata.VerticalResolution);
                            output.SetField(TiffTag.RESOLUTIONUNIT, ResUnit.NONE);
                            break;
                        case EnginePixelResolutionUnit.PixelsPerInch:
                            output.SetField(TiffTag.XRESOLUTION, image.Metadata.HorizontalResolution);
                            output.SetField(TiffTag.YRESOLUTION, image.Metadata.VerticalResolution);
                            output.SetField(TiffTag.RESOLUTIONUNIT, ResUnit.INCH);
                            break;
                        case EnginePixelResolutionUnit.PixelsPerCentimeter:
                            output.SetField(TiffTag.XRESOLUTION, image.Metadata.HorizontalResolution);
                            output.SetField(TiffTag.YRESOLUTION, image.Metadata.VerticalResolution);
                            output.SetField(TiffTag.RESOLUTIONUNIT, ResUnit.CENTIMETER);
                            break;
                        case EnginePixelResolutionUnit.PixelsPerMeter:
                            output.SetField(TiffTag.XRESOLUTION, image.Metadata.HorizontalResolution / 100);
                            output.SetField(TiffTag.YRESOLUTION, image.Metadata.VerticalResolution / 100);
                            output.SetField(TiffTag.RESOLUTIONUNIT, ResUnit.CENTIMETER);
                            break;
                    }


                    output.SetField(TiffTag.IMAGEWIDTH, width);
                    output.SetField(TiffTag.IMAGELENGTH, height);
                    output.SetField(TiffTag.SAMPLESPERPIXEL, 4);
                    output.SetField(TiffTag.BITSPERSAMPLE, 8, 8, 8, 8);
                    output.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
                    output.SetField(TiffTag.ROWSPERSTRIP, height);
                    output.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                    output.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
                    output.SetField(TiffTag.COMPRESSION, Compression.LZW); // optional
                    output.SetField(TiffTag.EXTRASAMPLES, 1, new short[] { (short)ExtraSample.ASSOCALPHA });

                    // Write each scanline
                    for (int row = 0; row < height; row++)
                    {
                        int offset = row * stride;
                        output.WriteScanline(buffer, offset, row, 0);
                    }

                    output.WriteDirectory(); // Next page
                }
            }
            stream.Position = 0;
        }
        private static void InternalSaveAsMultiPageGif(IEnumerable<Image> images, Stream stream)
        {
            // Find the maximum dimensions to create a logical screen that can fit all frames.
            int maxWidth = images.Max(f => f.Width);
            int maxHeight = images.Max(f => f.Height);

            using var gif = images.First().Clone(ctx => ctx.Resize(new ResizeOptions
            {
                Size = new Size(maxWidth, maxHeight),
                Mode = ResizeMode.BoxPad, // Pad to fit the target dimensions
                PadColor = Color.Transparent, // Use transparent padding
                Position = AnchorPositionMode.Center // Center the image within the frame
            }));


            foreach (var sourceImage in images.Skip(1))
            {
                // Clone the source image and apply the more efficient Resize operation.
                // This resizes the image to fit, pads the rest with a transparent color,
                // and centers it, all in one step.
                using (var resizedFrame = sourceImage.Clone(ctx => ctx.Resize(new ResizeOptions
                {
                    Size = new Size(maxWidth, maxHeight),
                    Mode = ResizeMode.BoxPad, // Pad to fit the target dimensions
                    PadColor = Color.Transparent, // Use transparent padding
                    Position = AnchorPositionMode.Center // Center the image within the frame
                })))
                {
                    // Add the correctly-sized new frame to the master GIF's frame collection.
                    gif.Frames.AddFrame(resizedFrame.Frames.RootFrame);
                }
            }         
            // Save the final result to the provided stream.
            gif.SaveAsGif(stream);
            stream.Position = 0;
        }

#endregion

        /// <summary>
        /// Check if image is loaded (decoded) 
        /// </summary>
        /// <returns>true if images is loaded (decoded) into the memory</returns>
        [Browsable(false)]
        [Bindable(false)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public bool IsImageLoaded()
        {
            if(_lazyImage == null)
            {
                return false;
            }
            else
            {
                return _lazyImage.IsValueCreated;
            }
        }
    }
}