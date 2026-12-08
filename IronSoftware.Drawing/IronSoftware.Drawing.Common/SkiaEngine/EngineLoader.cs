#if NETFRAMEWORK
namespace IronSoftware.Drawing.SkiaEngine
{
    /// <summary>
    /// The decoder AnyBitmap uses on .NET Framework, in place of IronSoftware.Drawing.ImageSharpLoader on the other
    /// targets, so AnyBitmap keeps one code path. (The public ImageSharpLoader also exists on .NET Framework, for
    /// callers that reference SixLabors.ImageSharp themselves; AnyBitmap must not use it, or every load would need ImageSharp.) TIFF goes through BitMiracle.LibTiff and everything else through SkiaSharp, neither of which
    /// has ImageSharp 2.x's BigTIFF directory loop (CVE-2026-106116).
    /// </summary>
    internal static class EngineLoader
    {
        public static Image Load(byte[] data) => Image.Load(data);

        public static Image<TPixel> Load<TPixel>(byte[] data) where TPixel : unmanaged, IPixel<TPixel> => Image.Load<TPixel>(data);
    }
}
#endif
