using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>The error for a picture that cannot be loaded says what is wrong with it.</summary>
    public class LoadErrorFunctionality : TestsBase
    {
        public LoadErrorFunctionality(ITestOutputHelper output) : base(output)
        {
        }

#if NETFRAMEWORK // On .NET 6 and later, ImageSharp already rejects these two in the constructor, with its own exception.
        [FactWithAutomaticDisplayName]
        public void EmptyData_SaysEmpty()
        {
            var error = Assert.Throws<NotSupportedException>(() => AnyBitmap.FromBytes(Array.Empty<byte>()).Width);

            Assert.Equal("Image could not be loaded. The image data is empty.", error.Message);
        }

        [FactWithAutomaticDisplayName]
        public void UnknownFormat_SaysNotSupported()
        {
            var error = Assert.Throws<NotSupportedException>(() => AnyBitmap.FromBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }).Width);

            Assert.Equal("Image could not be loaded. File format is not supported.", error.Message);
        }
#endif

        [FactWithAutomaticDisplayName]
        public void DamagedPng_SaysWhichFormatAndWhy()
        {
            byte[] png = File.ReadAllBytes(GetRelativeFilePath("24_bit.png"));

            var error = Assert.Throws<NotSupportedException>(() => AnyBitmap.FromBytes(png.Take(png.Length / 2).ToArray()).Width);

            Assert.StartsWith("Image could not be loaded. The PNG data is damaged, incomplete or not supported: ", error.Message);
            Assert.EndsWith(error.InnerException.Message, error.Message);
        }

#if NET48
        /// <summary>
        /// Runs in a new process: this one has libSkiaSharp loaded already, so removing the file would change nothing.
        /// The small exe built here only calls <see cref="MissingNativeProbe.Run"/> from a copy of the test folder.
        /// </summary>
        [TheoryWithAutomaticDisplayName]
        [InlineData(false, "Unable to load library 'libSkiaSharp'")]
        [InlineData(true, "is incompatible with this version of SkiaSharp")]
        public void MissingOrOldLibSkiaSharp_IsNamedInTheError(bool old, string reason)
        {
            string source = AppDomain.CurrentDomain.BaseDirectory;
            string folder = Path.Combine(Path.GetTempPath(), "IronDrawingNoNative_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                foreach (string file in Directory.GetFiles(source, "*.dll").Where(f => !Path.GetFileName(f).StartsWith("libSkiaSharp", StringComparison.OrdinalIgnoreCase)))
                {
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
                }

                string testAssembly = Path.GetFileName(typeof(LoadErrorFunctionality).Assembly.Location);
                string exe = Path.Combine(folder, "Probe.exe");
                File.Copy(Path.Combine(source, testAssembly + ".config"), exe + ".config");
                File.Copy(GetRelativeFilePath("24_bit.png"), Path.Combine(folder, "image.png"));
                if (old)
                {
                    File.Copy(Path.Combine(source, "OldSkiaSharp", "libSkiaSharp.dll"), Path.Combine(folder, "libSkiaSharp.dll"));
                }

                using (var compiler = new Microsoft.CSharp.CSharpCodeProvider())
                {
                    var options = new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = exe, CompilerOptions = "/platform:x64" };
                    var compiled = compiler.CompileAssemblyFromSource(options,
                        "class P { static void Main() { System.Reflection.Assembly.Load(\"" + Path.GetFileNameWithoutExtension(testAssembly) + "\")" +
                        ".GetType(\"" + typeof(MissingNativeProbe).FullName + "\").GetMethod(\"Run\").Invoke(null, null); } }");
                    Assert.False(compiled.Errors.HasErrors, string.Join("\n", compiled.Output.Cast<string>()));
                }

                var start = new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                start.EnvironmentVariables["PATH"] = Environment.SystemDirectory; // Windows also searches PATH, and build machines can have a libSkiaSharp.dll there.
                using var process = System.Diagnostics.Process.Start(start);
                string[] lines = process.StandardOutput.ReadToEnd().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                process.WaitForExit();

                Assert.Equal(new[] { "load", "cast to SKBitmap", "cast to SKImage", "export", "svg", "resize tiff", "multi-frame tiff", "multi-frame gif", "rotate", "redact" }, lines.Select(l => l.Split(':')[0]));
                Assert.All(lines, line => Assert.Contains(": DllNotFoundException: The SkiaSharp native library (libSkiaSharp) could not be loaded.", line));
                Assert.All(lines, line => Assert.Contains(reason, line));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
#endif
    }

#if NET48
    /// <summary>Called by the process that LoadErrorFunctionality starts.</summary>
    public static class MissingNativeProbe
    {
        public static void Run()
        {
            byte[] png = File.ReadAllBytes("image.png");
            File.WriteAllText("image.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"9\" height=\"9\"><rect width=\"9\" height=\"9\"/></svg>");
            Report("load", () => _ = AnyBitmap.FromBytes(png).Width);
            Report("cast to SKBitmap", () => { SkiaSharp.SKBitmap bitmap = AnyBitmap.FromBytes(png); });
            Report("cast to SKImage", () => { SkiaSharp.SKImage image = AnyBitmap.FromBytes(png); });
            Report("export", () => new AnyBitmap(5, 5).ExportBytes(AnyBitmap.ImageFormat.Jpeg));
            Report("svg", () => AnyBitmap.FromFile("image.svg"));

            // LibTiff reads a TIFF without SkiaSharp, so here the first call that needs libSkiaSharp is the one after loading.
            AnyBitmap tiff = AnyBitmap.FromBytes(new AnyBitmap(5, 5).ExportBytes(AnyBitmap.ImageFormat.Tiff));
            Report("resize tiff", () => _ = new AnyBitmap(tiff, 9, 9));
            Report("multi-frame tiff", () => AnyBitmap.CreateMultiFrameTiff(new[] { "image.png" }));
            Report("multi-frame gif", () => AnyBitmap.CreateMultiFrameGif(new[] { "image.png" }));
            Report("rotate", () => AnyBitmap.FromBytes(png).RotateFlip(AnyBitmap.RotateMode.Rotate90, AnyBitmap.FlipMode.None));
            Report("redact", () => AnyBitmap.FromBytes(png).Redact(new Rectangle(0, 0, 2, 2), Color.Red));
        }

        private static void Report(string name, Action action)
        {
            try
            {
                action();
                Console.WriteLine(name + ": no error");
            }
            catch (Exception e)
            {
                Console.WriteLine(name + ": " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
#endif
}
