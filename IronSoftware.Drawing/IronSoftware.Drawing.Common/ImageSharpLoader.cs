// On .NET Framework, SixLabors.ImageSharp is a compile-time-only reference (not a package dependency): this class
// is available there for callers that reference ImageSharp 2.x themselves, and loads it only when called.
// AnyBitmap itself never uses it on .NET Framework (it decodes with SkiaEngine.EngineLoader).
//
// The IPixel<TPixel> constraint of the generic Load<TPixel> overloads would make the .NET Framework type loader
// resolve SixLabors.ImageSharp as soon as this type is loaded (so without ImageSharp installed, Assembly.GetTypes()
// on this assembly would throw ReflectionTypeLoadException). The net462 build therefore removes that constraint
// from the compiled assembly, together with the cast in Load<TPixel>(byte[]) (see LoadAs), and signs it again
// (..\build\StripImageSharpConstraints\Program.cs). The build fails if any other generic code in this assembly is
// constrained to an ImageSharp type, so keep such code out of the .NET Framework build.
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.IO;

namespace IronSoftware.Drawing
{
    /// <summary>
    /// Decodes images with SixLabors.ImageSharp after rejecting input that the referenced ImageSharp
    /// version cannot decode safely. Use these methods instead of calling
    /// <see cref="Image.Load(byte[])"/> directly on untrusted data.
    /// <para>On .NET Standard 2.0 and .NET Framework, ImageSharp 2.x is referenced, which Six Labors
    /// no longer patches. There, BigTIFF data whose image file directory declares more entries than the
    /// data can hold is rejected, because ImageSharp 2.x loops on it without making progress
    /// (CVE-2026-106116, GHSA-wmxv-xphr-5c9g). On .NET 6 and .NET 8 the referenced ImageSharp versions
    /// are patched and these methods behave exactly like <see cref="Image.Load(byte[])"/>.</para>
    /// <para>On .NET Framework, reference SixLabors.ImageSharp 2.x in your project to use this class (it is not a
    /// dependency of this package there).</para>
    /// </summary>
    public static class ImageSharpLoader
    {
        /// <summary>
        /// Decodes an image from <paramref name="data"/>, like <see cref="Image.Load(byte[])"/>.
        /// </summary>
        /// <param name="data">The encoded image.</param>
        /// <returns>The decoded image.</returns>
        /// <exception cref="InvalidImageContentException">The data is a malformed BigTIFF (.NET Standard 2.0 and .NET Framework only), or ImageSharp rejects it.</exception>
        public static Image Load(byte[] data)
        {
            ThrowIfUnsafe(data);
            return Image.Load(data);
        }

        /// <summary>
        /// Decodes an image from <paramref name="data"/>, like <see cref="Image.Load{TPixel}(byte[])"/>.
        /// </summary>
        /// <typeparam name="TPixel">The pixel format to decode to.</typeparam>
        /// <param name="data">The encoded image.</param>
        /// <returns>The decoded image.</returns>
        /// <exception cref="InvalidImageContentException">The data is a malformed BigTIFF (.NET Standard 2.0 and .NET Framework only), or ImageSharp rejects it.</exception>
        public static Image<TPixel> Load<TPixel>(byte[] data) where TPixel : unmanaged, IPixel<TPixel>
        {
            ThrowIfUnsafe(data);
#if NETFRAMEWORK
            // The net462 build strips the IPixel<TPixel> constraint from this method (see the top of this file), and
            // the .NET Framework JIT then rejects a direct Image.Load<TPixel> call (VerificationException): it checks
            // calls against the declared constraints. Calling it through reflection checks the actual type instead.
            // The build also removes this cast (the JIT would reject Image<TPixel> the same way): keep it directly
            // on the LoadAs call, which is how the build finds it.
            return (Image<TPixel>)LoadAs(typeof(TPixel), data);
#else
            return Image.Load<TPixel>(data);
#endif
        }

#if NETFRAMEWORK
        private static System.Reflection.MethodInfo genericLoad;

        private static object LoadAs(Type pixelType, byte[] data)
        {
            System.Reflection.MethodInfo load = genericLoad;
            if (load == null)
            {
                foreach (System.Reflection.MethodInfo method in typeof(Image).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                {
                    if (method.Name == nameof(Image.Load) && method.IsGenericMethodDefinition && method.GetGenericArguments().Length == 1)
                    {
                        System.Reflection.ParameterInfo[] parameters = method.GetParameters();
                        if (parameters.Length == 1 && parameters[0].ParameterType == typeof(byte[]))
                        {
                            load = method;
                            break;
                        }
                    }
                }

                genericLoad = load ?? throw new MissingMethodException(typeof(Image).FullName, "Load<TPixel>(byte[])");
            }

            try
            {
                return load.MakeGenericMethod(pixelType).Invoke(null, new object[] { data });
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
#endif

        /// <summary>
        /// Decodes an image from the current position of <paramref name="stream"/>, like
        /// <see cref="Image.Load(Stream)"/>. The remaining stream content is read into memory first.
        /// </summary>
        /// <param name="stream">The stream containing the encoded image.</param>
        /// <returns>The decoded image.</returns>
        /// <exception cref="InvalidImageContentException">The data is a malformed BigTIFF (.NET Standard 2.0 and .NET Framework only), or ImageSharp rejects it.</exception>
        public static Image Load(Stream stream)
        {
            return Load(ReadToEnd(stream));
        }

        /// <summary>
        /// Decodes an image from the current position of <paramref name="stream"/>, like
        /// <see cref="Image.Load{TPixel}(Stream)"/>. The remaining stream content is read into memory first.
        /// </summary>
        /// <typeparam name="TPixel">The pixel format to decode to.</typeparam>
        /// <param name="stream">The stream containing the encoded image.</param>
        /// <returns>The decoded image.</returns>
        /// <exception cref="InvalidImageContentException">The data is a malformed BigTIFF (.NET Standard 2.0 and .NET Framework only), or ImageSharp rejects it.</exception>
        public static Image<TPixel> Load<TPixel>(Stream stream) where TPixel : unmanaged, IPixel<TPixel>
        {
            return Load<TPixel>(ReadToEnd(stream));
        }

        private static byte[] ReadToEnd(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        /// <summary>
        /// Rejects BigTIFF data whose image file directory declares more entries than the data can
        /// hold, applying the same bound as the ImageSharp 3.2.0 / 4.1.2 fix. No-op on .NET 6 and later.
        /// </summary>
        /// <exception cref="InvalidImageContentException">A BigTIFF directory entry count exceeds the available data.</exception>
        internal static void ThrowIfUnsafe(byte[] data)
        {
#if !NET6_0_OR_GREATER
            bool littleEndian;
            if (data == null || data.Length < 16)
            {
                return;
            }
            else if (data[0] == 0x49 && data[1] == 0x49 && data[2] == 0x2B && data[3] == 0x00)
            {
                littleEndian = true;
            }
            else if (data[0] == 0x4D && data[1] == 0x4D && data[2] == 0x00 && data[3] == 0x2B)
            {
                littleEndian = false;
            }
            else
            {
                return; // not a BigTIFF
            }

            ulong ReadUInt64(long position)
            {
                ReadOnlySpan<byte> bytes = data.AsSpan((int)position, 8);
                return littleEndian
                    ? System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes)
                    : System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes);
            }

            // Walk the directory chain the way ImageSharp 2.x does: stop at a zero or out-of-range
            // offset, and leave non-increasing (circular) offsets to ImageSharp, which rejects them.
            ulong offset = ReadUInt64(8);
            for (int directory = 0; offset != 0 && offset < (ulong)data.Length && directory < 1000; directory++)
            {
                // Same bound as the upstream fix: an 8-byte entry count, 20 bytes per entry and an
                // 8-byte next-directory offset must all fit in the data after the directory start.
                long remaining = data.Length - (long)offset - 8;
                ulong count = remaining >= 0 ? ReadUInt64((long)offset) : 0;
                if (remaining < 8 || count > (ulong)((remaining - 8) / 20))
                {
                    throw new InvalidImageContentException("The BigTIFF directory entry count exceeds the available data.");
                }

                ulong next = ReadUInt64((long)offset + 8 + ((long)count * 20));
                if (next <= offset)
                {
                    return;
                }

                offset = next;
            }
#endif
        }
    }
}
