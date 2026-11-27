using System.Net.Http.Headers;

namespace Watchtower.Draft.Data.Http;

/// <summary>
/// The outermost handler of every Watchtower HTTP request. Before anything is sent it checks that the
/// network may be used now (never during a match) and that the request is on <see cref="MetaHttpPolicy"/>.
/// It also sets the User-Agent: STRATZ requires <c>STRATZ_API</c>; others get a generic name with no
/// personal details.
/// </summary>
internal sealed class FairPlayHttpHandler(Func<bool> canUseNetwork) : DelegatingHandler
{
    public const string GenericUserAgent = "Watchtower-Dota-Overlay/0.1";
    public const string StratzUserAgent = "STRATZ_API";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!canUseNetwork())
        {
            throw new NetworkBlockedException("Downloads pause while a match is in progress.");
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!MetaHttpPolicy.IsAllowed(request, body, out var reason))
        {
            throw new MetaRequestRefusedException($"Request refused by the fair-play network policy: {reason}.");
        }

        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(ProductInfoHeaderValue.Parse(
            string.Equals(request.RequestUri!.IdnHost, MetaHosts.Stratz, StringComparison.OrdinalIgnoreCase) ? StratzUserAgent : GenericUserAgent));
        request.Headers.Remove("Cookie");
        request.Headers.Referrer = null;
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
