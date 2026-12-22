#if NET48
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace IronSoftware.Drawing.Common.Tests.UnitTests
{
    /// <summary>
    /// The .NET Framework build renders SVG with Svg.Skia, which by default loads whatever the file links to, from the
    /// web or from disk. An untrusted SVG must not be able to do that; content inside the SVG itself must still render.
    /// </summary>
    public class SvgExternalResourceFunctionality : TestsBase, IDisposable
    {
        private const string Header = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"40\" height=\"40\">";
        private readonly string folder = Path.Combine(Path.GetTempPath(), "IronDrawingSvg_" + Guid.NewGuid().ToString("N"));

        public SvgExternalResourceFunctionality(ITestOutputHelper output) : base(output)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "red.png"), RedPng());
            File.WriteAllText(Path.Combine(folder, "red.svg"), Header + "<rect id=\"r\" width=\"40\" height=\"40\" fill=\"red\"/></svg>");
        }

        public void Dispose()
        {
            Directory.Delete(folder, true);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData("<image width=\"40\" height=\"40\" xlink:href=\"red.png\"/>")]
        [InlineData("<image width=\"40\" height=\"40\" xlink:href=\"{folder}/red.png\"/>")]
        [InlineData("<image width=\"40\" height=\"40\" xlink:href=\"red.svg\"/>")]
        [InlineData("<use xlink:href=\"red.svg#r\"/>")]
        public void LocalFile_IsNotLoaded(string content)
        {
            using AnyBitmap bitmap = Render(content);

            // Svg.Skia draws a grey broken-image marker for a blocked picture, so look for the linked content itself.
            for (int y = 0; y < bitmap.Height; y++)
            {
                for (int x = 0; x < bitmap.Width; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    Assert.True(pixel.R == pixel.G && pixel.G == pixel.B, $"The linked file was drawn at ({x},{y}): {pixel}.");
                }
            }
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData("<image width=\"40\" height=\"40\" xlink:href=\"{url}/red.png\"/>")]
        [InlineData("<use xlink:href=\"{url}/red.svg#r\"/>")]
        [InlineData("<filter id=\"f\"><feImage xlink:href=\"{url}/red.png\"/></filter><rect width=\"40\" height=\"40\" filter=\"url(#f)\"/>")]
        [InlineData("<style>@font-face{font-family:X;src:url({url}/x.ttf)}</style><text y=\"20\" font-family=\"X\">A</text>")]
        public void WebAddress_IsNotRequested(string content)
        {
            int connections = 0;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Task server = Task.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        using TcpClient client = listener.AcceptTcpClient();
                        Interlocked.Increment(ref connections);
                        byte[] reply = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        client.GetStream().Write(reply, 0, reply.Length);
                    }
                }
                catch (Exception e) when (e is SocketException || e is IOException || e is InvalidOperationException)
                {
                    // The listener was stopped: while waiting (SocketException) or between two requests (InvalidOperationException).
                }
            });

            try
            {
                using AnyBitmap bitmap = Render(content.Replace("{url}", "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port));
            }
            finally
            {
                listener.Stop();
                server.Wait(TimeSpan.FromSeconds(10));
            }

            Assert.Equal(0, connections);
        }

        [TheoryWithAutomaticDisplayName]
        [InlineData("<image width=\"40\" height=\"40\" xlink:href=\"data:image/png;base64,{png}\"/>")]
        [InlineData("<defs><rect id=\"r\" width=\"40\" height=\"40\" fill=\"red\"/></defs><use xlink:href=\"#r\"/>")]
        [InlineData("<defs><linearGradient id=\"g\"><stop stop-color=\"red\"/></linearGradient></defs><rect width=\"40\" height=\"40\" fill=\"url(#g)\"/>")]
        [InlineData("<style>.a{fill:red}</style><rect class=\"a\" width=\"40\" height=\"40\"/>")]
        public void ContentInsideTheSvg_StillRenders(string content)
        {
            using AnyBitmap bitmap = Render(content);

            Assert.Equal(Color.Red.ToArgb(), bitmap.GetPixel(20, 20).ToArgb());
        }

        private AnyBitmap Render(string content)
        {
            string path = Path.Combine(folder, "test.svg");
            content = content.Replace("{png}", Convert.ToBase64String(RedPng())).Replace("{folder}", new Uri(folder).AbsoluteUri);
            File.WriteAllText(path, Header + content + "</svg>");
            return AnyBitmap.FromFile(path);
        }

        private static byte[] RedPng()
        {
            using var bitmap = new AnyBitmap(40, 40, Color.Red);
            return bitmap.ExportBytes(AnyBitmap.ImageFormat.Png);
        }
    }
}
#endif
