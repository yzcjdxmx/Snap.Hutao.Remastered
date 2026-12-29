using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace Snap.Hutao.Remastered.Test.BaseClassLibrary;

[TestClass]
public sealed class HttpClientTest
{
    [TestMethod]
    public async Task RedirectionHeaderTest()
    {
        // Exercise the real HTTP handler without depending on the production download server.
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using HttpClientHandler handler = new()
        {
            UseCookies = false,
            UseProxy = false,
            AllowAutoRedirect = false,
        };
        using HttpClient client = new(handler);
        Uri source = new($"http://127.0.0.1:{port}/patch/hutao/download");
        Uri destination = new(source, "/fixture/package.msix");
        Task<HttpResponseMessage> pending = client.GetAsync(source, timeout.Token);
        using (TcpClient connection = await listener.AcceptTcpClientAsync(timeout.Token))
        {
            using NetworkStream stream = connection.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 })
            {
                // Finish reading the GET headers before returning the redirect.
            }

            byte[] reply = Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {destination}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(reply, timeout.Token);
        }

        using HttpResponseMessage response = await pending;
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual(destination, response.Headers.Location);
        Assert.AreEqual(source, response.RequestMessage?.RequestUri);
    }
}
