#if NET48
using FluentAssertions;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>
    /// The net462 build references SixLabors.ImageSharp at compile time only. This test runs the built assembly in an
    /// AppDomain whose folder has every test dependency except SixLabors.ImageSharp*.dll, and checks that every type
    /// loads, that AnyBitmap works, and that ImageSharp is never loaded. Code that uses the ImageSharp members fails
    /// with FileNotFoundException for SixLabors.ImageSharp while the runtime compiles that code (the caller's method, not
    /// a Drawing method), so Drawing cannot replace that error with its own message. (The test project itself references ImageSharp, so no other test can catch a regression here.)
    /// </summary>
    public class NoImageSharpFunctionality : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "IronDrawingNoImageSharp_" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                // The AppDomain is unloaded, but native DLLs it loaded can stay locked until the process exits.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        [FactWithAutomaticDisplayName]
        public void NetFrameworkBuild_WorksWithoutImageSharp()
        {
            string source = AppDomain.CurrentDomain.BaseDirectory;
            CopyFolder(source, folder);
            Directory.GetFiles(folder, "SixLabors.ImageSharp*.dll").Should().BeEmpty();
            File.Exists(Path.Combine(folder, "IronSoftware.Drawing.Common.dll")).Should().BeTrue();

            string config = Path.Combine(folder, Path.GetFileName(typeof(NoImageSharpFunctionality).Assembly.Location) + ".config");
            var setup = new AppDomainSetup
            {
                ApplicationBase = folder,
                ConfigurationFile = File.Exists(config) ? config : null,
                ShadowCopyFiles = "false",
            };

            AppDomain domain = AppDomain.CreateDomain("NoImageSharp", null, setup);
            try
            {
                domain.DoCallBack(Probe.Run);
                string error = (string)domain.GetData(Probe.ErrorKey);
                error.Should().BeNull();
                ((string)domain.GetData(Probe.ReportKey)).Should().Contain("cast: FileNotFoundException").And.Contain("loader: FileNotFoundException");
            }
            finally
            {
                AppDomain.Unload(domain);
            }
        }

        // The AppDomain only loads assemblies, their configs and native libraries. Other tests run in parallel and write
        // and delete scratch files (result.png, ...) in this same output folder, so copy only those file types, and skip
        // a file that is deleted (FileNotFoundException) or locked by its writer (IOException) at the time of the copy.
        private static readonly string[] CopiedExtensions = { ".dll", ".exe", ".config", ".json" };

        private static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith("SixLabors.ImageSharp", StringComparison.OrdinalIgnoreCase)
                    || !CopiedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    File.Copy(file, Path.Combine(to, name));
                }
                catch (IOException)
                {
                }
            }

            foreach (string directory in new[] { "x64", "x86" })
            {
                string path = Path.Combine(from, directory);
                if (Directory.Exists(path))
                {
                    CopyFolder(path, Path.Combine(to, directory));
                }
            }
        }

        /// <summary>
        /// Runs inside the AppDomain without ImageSharp. Must not use ImageSharp types itself, except in the
        /// NoInlining helpers, which the runtime compiles only when they are called.
        /// </summary>
        private static class Probe
        {
            public const string ErrorKey = "error";
            public const string ReportKey = "report";

            public static void Run()
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    Assembly drawing = typeof(AnyBitmap).Assembly;
                    Type[] types;
                    try
                    {
                        types = drawing.GetTypes();
                    }
                    catch (ReflectionTypeLoadException e)
                    {
                        throw new Exception("GetTypes failed: " + string.Join(" | ", e.LoaderExceptions.Select(l => l.Message)));
                    }

                    report.AppendLine(types.Length + " types");
                    foreach (Type type in types)
                    {
                        // Also resolves member signatures that do not mention ImageSharp.
                        _ = type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    }

                    using (var bitmap = new AnyBitmap(8, 8, Color.Red))
                    {
                        byte[] png = bitmap.ExportBytes(AnyBitmap.ImageFormat.Png);
                        using var reloaded = AnyBitmap.FromBytes(png);
                        if (reloaded.Width != 8 || reloaded.GetPixel(1, 1) != Color.Red)
                        {
                            throw new Exception("AnyBitmap round trip failed");
                        }
                    }

                    AssertImageSharpNotLoaded("after using AnyBitmap");

                    try
                    {
                        CastToImageSharp();
                        throw new Exception("cast did not throw");
                    }
                    catch (FileNotFoundException e) when (e.FileName != null && e.FileName.StartsWith("SixLabors.ImageSharp,", StringComparison.Ordinal))
                    {
                        report.AppendLine("cast: FileNotFoundException");
                    }

                    try
                    {
                        LoadWithImageSharpLoader();
                        throw new Exception("loader did not throw");
                    }
                    catch (FileNotFoundException e) when (e.FileName != null && e.FileName.StartsWith("SixLabors.ImageSharp,", StringComparison.Ordinal))
                    {
                        report.AppendLine("loader: FileNotFoundException");
                    }

                    AssertImageSharpNotLoaded("after the ImageSharp members failed");
                }
                catch (Exception e)
                {
                    AppDomain.CurrentDomain.SetData(ErrorKey, e.ToString());
                }

                AppDomain.CurrentDomain.SetData(ReportKey, report.ToString());
            }

            private static void AssertImageSharpNotLoaded(string when)
            {
                if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name.StartsWith("SixLabors.ImageSharp", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new Exception("SixLabors.ImageSharp was loaded " + when);
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object CastToImageSharp()
            {
                using var bitmap = new AnyBitmap(4, 4, Color.Blue);
                return CastToImageSharpCore(bitmap);
            }

            // The runtime fails to load ImageSharp while compiling this method, which calls an operator with an
            // ImageSharp return type; CastToImageSharp sees the FileNotFoundException.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object CastToImageSharpCore(AnyBitmap bitmap)
            {
                return (SixLabors.ImageSharp.Image)bitmap;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object LoadWithImageSharpLoader()
            {
                return ImageSharpLoader.Load(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            }
        }
    }
}
#endif
