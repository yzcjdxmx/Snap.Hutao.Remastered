// Licensed under the MIT license.
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Remastered;

// Runs inside the redirect handler and outside retries. Do not replace the
// authority on a live request: it might already carry account credentials.
internal sealed class HutaoServiceHandler(bool paused) : DelegatingHandler
{
    internal static bool IsOriginalHost(Uri uri)
    {
        string host = uri.IdnHost.TrimEnd('.');
        return Matches(host, "snaphutaorp.org") || Matches(host, "hutaorp.org") ||
            Matches(host, "alpha.snapgenshin.cn");

        static bool Matches(string host, string root) =>
            host.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("." + root, StringComparison.OrdinalIgnoreCase);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        EnsureAllowed(request, cancellationToken);
        return base.SendAsync(request, cancellationToken);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        EnsureAllowed(request, cancellationToken);
        return base.Send(request, cancellationToken);
    }

    private void EnsureAllowed(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!paused || request.RequestUri is not { IsAbsoluteUri: true } uri || !IsOriginalHost(uri))
        {
            return;
        }

        // Keep the original eligibility request and response handling intact.
        if (request.Method == HttpMethod.Get && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            uri.PathAndQuery == "/mgnt/am-i-banned" && request.Headers.Contains("x-hutao-island-identifier") &&
            uri.IdnHost.ToLowerInvariant() is "api.snaphutaorp.org" or "api.hutaorp.org" or "alpha.snapgenshin.cn")
        {
            return;
        }

        throw new HttpRequestException("原胡桃在线服务已暂停，可在设置的网络区域恢复后重启胡桃。");
    }
}
