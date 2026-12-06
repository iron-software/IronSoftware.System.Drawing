#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using E = IronSoftware.Drawing.SkiaEngine;
using IS = SixLabors.ImageSharp;
using ISP = SixLabors.ImageSharp.PixelFormats;

namespace IronSoftware.Drawing
{
    /// <summary>
    /// .NET Framework implementation of AnyBitmap's ImageSharp conversion operators. Only those operators use this
    /// class, so .NET Framework loads SixLabors.ImageSharp the first time one of them runs.
    /// <para>This type must load without ImageSharp (Assembly.GetTypes() loads every type): no generic parameter
    /// constrained to an ImageSharp type, and no lambdas or method-group delegates (their compiler-generated types
    /// would have ImageSharp-typed fields). ImageSharp generics appear only as closed instantiations in method
    /// bodies, which the JIT resolves when the method first runs.</para>
    /// <para>Differences from the other targets, by design:</para>
    /// <list type="bullet">
    /// <item>Images are decoded by the SkiaSharp/LibTiff engine and handed to ImageSharp as pixel data, so ImageSharp's
    /// 2.x decoders never run on the caller's bytes here (only its in-memory image types are used).</item>
    /// <item>The returned ImageSharp image is always a copy; on the other targets it can be AnyBitmap's own instance.</item>
    /// </list>
    /// </summary>
    internal static class ImageSharpBridge
    {
        /// <summary>The pixel formats that exist with the same byte layout in the engine and in ImageSharp.</summary>
        private enum Kind
        {
            Rgba32, Bgra32, Abgr32, Argb32, Rgb24, Bgr24, L8, L16, La16, La32, A8, Rgb48, Rgba64, Other
        }

        public static AnyBitmap ToAnyBitmap(IS.Image image)
        {
            try
            {
                // The other targets wrap a null image the same way (and fail later when it is used).
                return image == null ? new AnyBitmap((E.Image)null) : new AnyBitmap(ImageSharpToEngine(image));
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while casting AnyBitmap from SixLabors.ImageSharp.Image", e);
            }
        }

        public static IS.Image ToImageSharp(AnyBitmap bitmap)
        {
            try
            {
                return EngineToImageSharp(bitmap.GetImagesForImageSharpConversion());
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }

        public static IS.Image<ISP.Rgb24> ToImageSharpRgb24(AnyBitmap bitmap)
        {
            try
            {
                IS.Image image = EngineToImageSharp(bitmap.GetImagesForImageSharpConversion());
                if (image is IS.Image<ISP.Rgb24> typed)
                {
                    return typed;
                }

                using (image)
                {
                    return image.CloneAs<ISP.Rgb24>();
                }
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }

        public static IS.Image<ISP.Rgba32> ToImageSharpRgba32(AnyBitmap bitmap)
        {
            try
            {
                IS.Image image = EngineToImageSharp(bitmap.GetImagesForImageSharpConversion());
                if (image is IS.Image<ISP.Rgba32> typed)
                {
                    return typed;
                }

                using (image)
                {
                    return image.CloneAs<ISP.Rgba32>();
                }
            }
            catch (Exception e)
            {
                throw new NotSupportedException("Error while casting AnyBitmap to SixLabors.ImageSharp.Image", e);
            }
        }

        // ---- engine -> ImageSharp -------------------------------------------------------------------------

        private static IS.Image EngineToImageSharp(IReadOnlyList<E.Image> images)
        {
            // Flatten to frames; like the other targets, frames of a different size are padded to the first one.
            var frames = new List<KeyValuePair<E.Image, int>>();
            foreach (E.Image image in images)
            {
                for (int i = 0; i < image.FrameCount; i++)
                {
                    frames.Add(new KeyValuePair<E.Image, int>(image, i));
                }
            }

            E.Image root = images[0];
            switch (KindOf(root))
            {
                case Kind.Bgra32: return Build<E.Bgra32>(frames, root, Kind.Bgra32);
                case Kind.Abgr32: return Build<E.Abgr32>(frames, root, Kind.Abgr32);
                case Kind.Argb32: return Build<E.Argb32>(frames, root, Kind.Argb32);
                case Kind.Rgb24: return Build<E.Rgb24>(frames, root, Kind.Rgb24);
                case Kind.Bgr24: return Build<E.Bgr24>(frames, root, Kind.Bgr24);
                case Kind.L8: return Build<E.L8>(frames, root, Kind.L8);
                case Kind.L16: return Build<E.L16>(frames, root, Kind.L16);
                case Kind.La16: return Build<E.La16>(frames, root, Kind.La16);
                case Kind.La32: return Build<E.La32>(frames, root, Kind.La32);
                case Kind.A8: return Build<E.A8>(frames, root, Kind.A8);
                case Kind.Rgb48: return Build<E.Rgb48>(frames, root, Kind.Rgb48);
                case Kind.Rgba64: return Build<E.Rgba64>(frames, root, Kind.Rgba64);
                default: return Build<E.Rgba32>(frames, root, Kind.Rgba32);
            }
        }

        private static IS.Image Build<TE>(List<KeyValuePair<E.Image, int>> frames, E.Image root, Kind kind)
            where TE : unmanaged, E.IPixel<TE>
        {
            int width = root.Width, height = root.Height;
            IS.Image result = null;

            // Frames are flattened, so consecutive frames usually share a source image: convert each source to TE
            // once, not once per frame, and dispose the converted copy when moving on to the next source.
            E.Image lastSource = null;
            E.Image<TE> lastTyped = null;
            E.Image<TE> lastClone = null;
            try
            {
                for (int f = 0; f < frames.Count; f++)
                {
                    E.Image source = frames[f].Key;
                    int index = frames[f].Value;
                    if (!ReferenceEquals(source, lastSource))
                    {
                        lastClone?.Dispose();
                        lastClone = null;
                        lastSource = source;
                        lastTyped = source as E.Image<TE>;
                        if (lastTyped == null)
                        {
                            lastTyped = lastClone = source.CloneAs<TE>();
                        }
                    }

                    E.Image<TE> typed = lastTyped;
                    TE[] pixels = typed.GetFramePixels(index);
                    if (typed.Width != width || typed.Height != height)
                    {
                        var single = (E.Image<TE>)typed.CloneFrameInternal(index);
                        single.ApplyBoxPad(width, height, Color.Transparent);
                        pixels = single.GetFramePixels(0);
                    }

                    IS.Image frameImage = LoadPixelData(kind, MemoryMarshal.AsBytes(pixels.AsSpan()), width, height, Unsafe.SizeOf<TE>());
                    if (result == null)
                    {
                        result = frameImage;
                    }
                    else
                    {
                        using (frameImage)
                        {
                            result.Frames.AddFrame(frameImage.Frames.RootFrame);
                        }
                    }

                    List<int> delays = root.Metadata.FrameDelays;
                    if (delays != null && f < delays.Count)
                    {
                        IS.MetadataExtensions.GetGifMetadata(result.Frames[f].Metadata).FrameDelay = delays[f];
                    }
                }

                result.Metadata.HorizontalResolution = root.Metadata.HorizontalResolution;
                result.Metadata.VerticalResolution = root.Metadata.VerticalResolution;
                result.Metadata.ResolutionUnits = (IS.Metadata.PixelResolutionUnit)(byte)root.Metadata.ResolutionUnits;
                return result;
            }
            catch
            {
                result?.Dispose();
                throw;
            }
            finally
            {
                lastClone?.Dispose();
            }
        }

        private static IS.Image LoadPixelData(Kind kind, ReadOnlySpan<byte> bytes, int width, int height, int enginePixelSize)
        {
            IS.Image image = kind switch
            {
                Kind.Rgba32 => IS.Image.LoadPixelData<ISP.Rgba32>(bytes, width, height),
                Kind.Bgra32 => IS.Image.LoadPixelData<ISP.Bgra32>(bytes, width, height),
                Kind.Abgr32 => IS.Image.LoadPixelData<ISP.Abgr32>(bytes, width, height),
                Kind.Argb32 => IS.Image.LoadPixelData<ISP.Argb32>(bytes, width, height),
                Kind.Rgb24 => IS.Image.LoadPixelData<ISP.Rgb24>(bytes, width, height),
                Kind.Bgr24 => IS.Image.LoadPixelData<ISP.Bgr24>(bytes, width, height),
                Kind.L8 => IS.Image.LoadPixelData<ISP.L8>(bytes, width, height),
                Kind.L16 => IS.Image.LoadPixelData<ISP.L16>(bytes, width, height),
                Kind.La16 => IS.Image.LoadPixelData<ISP.La16>(bytes, width, height),
                Kind.La32 => IS.Image.LoadPixelData<ISP.La32>(bytes, width, height),
                Kind.A8 => IS.Image.LoadPixelData<ISP.A8>(bytes, width, height),
                Kind.Rgb48 => IS.Image.LoadPixelData<ISP.Rgb48>(bytes, width, height),
                Kind.Rgba64 => IS.Image.LoadPixelData<ISP.Rgba64>(bytes, width, height),
                _ => throw new NotSupportedException($"Unsupported pixel format {kind}."),
            };
            EnsureSameLayout(enginePixelSize, image);
            return image;
        }

        // ---- ImageSharp -> engine -------------------------------------------------------------------------

        private static E.Image ImageSharpToEngine(IS.Image image)
        {
            Kind kind = KindOf(image);
            if (kind == Kind.Other)
            {
                // Pixel formats the engine has no exact match for: keep 16 bits per channel when the source has
                // more than 8, otherwise 8.
                if (image.PixelType.BitsPerPixel > 32)
                {
                    using IS.Image wide = image.CloneAs<ISP.Rgba64>();
                    return ImageSharpToEngine(wide);
                }

                using IS.Image narrow = image.CloneAs<ISP.Rgba32>();
                return ImageSharpToEngine(narrow);
            }

            switch (kind)
            {
                case Kind.Bgra32: return Copy<E.Bgra32>(image, kind);
                case Kind.Abgr32: return Copy<E.Abgr32>(image, kind);
                case Kind.Argb32: return Copy<E.Argb32>(image, kind);
                case Kind.Rgb24: return Copy<E.Rgb24>(image, kind);
                case Kind.Bgr24: return Copy<E.Bgr24>(image, kind);
                case Kind.L8: return Copy<E.L8>(image, kind);
                case Kind.L16: return Copy<E.L16>(image, kind);
                case Kind.La16: return Copy<E.La16>(image, kind);
                case Kind.La32: return Copy<E.La32>(image, kind);
                case Kind.A8: return Copy<E.A8>(image, kind);
                case Kind.Rgb48: return Copy<E.Rgb48>(image, kind);
                case Kind.Rgba64: return Copy<E.Rgba64>(image, kind);
                default: return Copy<E.Rgba32>(image, kind);
            }
        }

        private static E.Image<TE> Copy<TE>(IS.Image source, Kind kind) where TE : unmanaged, E.IPixel<TE>
        {
            EnsureSameLayout(Unsafe.SizeOf<TE>(), source);
            int width = source.Width, height = source.Height;
            var frames = new List<TE[]>(source.Frames.Count);
            var delays = new List<int>(source.Frames.Count);
            for (int f = 0; f < source.Frames.Count; f++)
            {
                TE[] pixels = E.PixelBuffer.Allocate<TE>(width, height);
                CopyFrame(source, f, kind, MemoryMarshal.AsBytes(pixels.AsSpan()));
                frames.Add(pixels);
                delays.Add(IS.MetadataExtensions.GetGifMetadata(source.Frames[f].Metadata).FrameDelay);
            }

            var metadata = new E.ImageMetadata
            {
                HorizontalResolution = source.Metadata.HorizontalResolution,
                VerticalResolution = source.Metadata.VerticalResolution,
                ResolutionUnits = (E.PixelResolutionUnit)(byte)source.Metadata.ResolutionUnits,
            };
            if (frames.Count > 1)
            {
                metadata.FrameDelays = delays;
            }

            return new E.Image<TE>(width, height, frames, metadata);
        }

        private static void CopyFrame(IS.Image image, int frame, Kind kind, Span<byte> destination)
        {
            switch (kind)
            {
                case Kind.Rgba32: ((IS.Image<ISP.Rgba32>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Bgra32: ((IS.Image<ISP.Bgra32>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Abgr32: ((IS.Image<ISP.Abgr32>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Argb32: ((IS.Image<ISP.Argb32>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Rgb24: ((IS.Image<ISP.Rgb24>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Bgr24: ((IS.Image<ISP.Bgr24>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.L8: ((IS.Image<ISP.L8>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.L16: ((IS.Image<ISP.L16>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.La16: ((IS.Image<ISP.La16>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.La32: ((IS.Image<ISP.La32>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.A8: ((IS.Image<ISP.A8>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Rgb48: ((IS.Image<ISP.Rgb48>)image).Frames[frame].CopyPixelDataTo(destination); break;
                case Kind.Rgba64: ((IS.Image<ISP.Rgba64>)image).Frames[frame].CopyPixelDataTo(destination); break;
                default: throw new NotSupportedException($"Unsupported pixel format {kind}.");
            }
        }

        // ---- helpers --------------------------------------------------------------------------------------

        private static Kind KindOf(IS.Image image) => image switch
        {
            IS.Image<ISP.Rgba32> => Kind.Rgba32,
            IS.Image<ISP.Bgra32> => Kind.Bgra32,
            IS.Image<ISP.Abgr32> => Kind.Abgr32,
            IS.Image<ISP.Argb32> => Kind.Argb32,
            IS.Image<ISP.Rgb24> => Kind.Rgb24,
            IS.Image<ISP.Bgr24> => Kind.Bgr24,
            IS.Image<ISP.L8> => Kind.L8,
            IS.Image<ISP.L16> => Kind.L16,
            IS.Image<ISP.La16> => Kind.La16,
            IS.Image<ISP.La32> => Kind.La32,
            IS.Image<ISP.A8> => Kind.A8,
            IS.Image<ISP.Rgb48> => Kind.Rgb48,
            IS.Image<ISP.Rgba64> => Kind.Rgba64,
            _ => Kind.Other,
        };

        private static Kind KindOf(E.Image image) => image switch
        {
            E.Image<E.Rgba32> => Kind.Rgba32,
            E.Image<E.Bgra32> => Kind.Bgra32,
            E.Image<E.Abgr32> => Kind.Abgr32,
            E.Image<E.Argb32> => Kind.Argb32,
            E.Image<E.Rgb24> => Kind.Rgb24,
            E.Image<E.Bgr24> => Kind.Bgr24,
            E.Image<E.L8> => Kind.L8,
            E.Image<E.L16> => Kind.L16,
            E.Image<E.La16> => Kind.La16,
            E.Image<E.La32> => Kind.La32,
            E.Image<E.A8> => Kind.A8,
            E.Image<E.Rgb48> => Kind.Rgb48,
            E.Image<E.Rgba64> => Kind.Rgba64,
            _ => Kind.Other,
        };

        private static void EnsureSameLayout(int enginePixelSize, IS.Image image)
        {
            if (image.PixelType.BitsPerPixel != enginePixelSize * 8)
            {
                throw new InvalidOperationException($"The engine pixel ({enginePixelSize} bytes) and {image.GetType().FullName} do not share a pixel layout.");
            }
        }
    }
}
#endif
