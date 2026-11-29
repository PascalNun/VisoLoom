using System.Net;

namespace VisoLoom.Providers;

public static class EndpointPolicy
{
    public static void RequireLocalEndpoint(Uri endpoint)
    {
        // Literal loopback keeps automatic engine discovery on this computer.
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") || !IPAddress.TryParse(endpoint.Host.Trim('[', ']'), out var address) || !IPAddress.IsLoopback(address) || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/")
            throw new ArgumentException("Use an explicit loopback origin such as http://127.0.0.1:5179.");
    }

    public static string RequireOutputPath(string path, Guid jobId, string outputId)
    {
        var expected = $"/api/v1/jobs/{jobId:D}/outputs/{outputId}";
        if (outputId is not ("reference" or "result") || !string.Equals(path, expected, StringComparison.Ordinal))
            throw new ProviderException("unsafeOutputUrl", "The server returned an untrusted output location.", jobId);
        return expected;
    }

    public static void RequireUserServerEndpoint(Uri endpoint)
    {
        // A server under Your server is a deliberate remote destination the user
        // enters; it shares none of the automatic loopback handoff's trust.
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.Host.Length == 0
            || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/")
            throw new ArgumentException("Enter an HTTPS server address, for example https://studio.example.");
    }
}
