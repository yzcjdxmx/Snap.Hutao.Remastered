// Licensed under the MIT license.
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Remastered.Test.BaseClassLibrary;

[TestClass]
public sealed class HutaoServiceHandlerTests
{
    [TestMethod]
    public async Task PausedRequestsNeverReachTransport()
    {
        Probe probe = new();
        using HttpClient client = new(new HutaoServiceHandler(true) { InnerHandler = probe });
        foreach (string url in new[]
        {
            "https://snaphutaorp.org", "https://api.snaphutaorp.org/patch", "https://homa.hutaorp.org/",
            "https://static.snaphutaorp.org./icon", "http://cnccgit.snaphutaorp.org:19011/test",
            "https://ALPHA.snapgenshin.cn/cn/patch", "https://package.hutaorp.org/app",
            "https://api.snaphutaorp.org/mgnt/other", "https://api.hutaorp.org/mgnt/am-i-banned",
        })
        {
            try
            {
                using HttpResponseMessage unexpected = await client.GetAsync(url);
                throw new InvalidOperationException("Original server reached");
            }
            catch (HttpRequestException) { }
        }

        if (probe.Calls != 0) throw new InvalidOperationException("Blocked requests reached transport");
    }

    [TestMethod]
    public async Task IndependentServicesAndRestoredModeKeepWorking()
    {
        Probe probe = new();
        using HttpClient client = new(new HutaoServiceHandler(true) { InnerHandler = probe });
        foreach (string host in new[]
        {
            "hyp-api.mihoyo.com", "downloader-api.mihoyo.com", "autopatchcn.yuanshen.com",
            "sg-hyp-api.hoyoverse.com", "sg-downloader-api.hoyoverse.com", "autopatchhk.yuanshen.com",
            "github.com", "gitcode.com", "not-hutaorp.org", "api.snaphutaorp.org.example.org",
        })
        {
            using HttpResponseMessage response = await client.GetAsync($"https://{host}/?source=api.hutaorp.org");
        }

        using HttpRequestMessage verify = new(HttpMethod.Get, "https://api.snaphutaorp.org/mgnt/am-i-banned");
        verify.Headers.Add("x-hutao-island-identifier", "fixture");
        using HttpResponseMessage result = await client.SendAsync(verify);
        if (probe.Calls != 11 || result.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Service response changed");

        using HttpClient restored = new(new HutaoServiceHandler(false) { InnerHandler = new Probe() });
        using HttpResponseMessage original = await restored.GetAsync("https://api.snaphutaorp.org/patch");
        if (original.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Restored response changed");
    }

    private sealed class Probe : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
    }
}
