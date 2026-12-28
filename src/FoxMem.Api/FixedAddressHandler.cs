namespace FoxMem.Api;

/// <summary>
/// Lets an online provider connect to one HTTPS address only, even if a package or an environment variable asks for
/// another. The API key and the chat are never sent anywhere else.
/// </summary>
internal sealed class FixedAddressHandler(string host, HttpMessageHandler network) : DelegatingHandler(network)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { Scheme: "https", IsDefaultPort: true, UserInfo: "" } uri || uri.Host != host)
        {
            throw new HttpRequestException("FoxMem refused to connect to an unexpected address.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
