using System.Net;

namespace MerakiMcp.Modules.Meraki.Services;

/// <summary>
/// A failed Meraki call. The message carries the operation, the status code and at most Meraki's cleaned
/// error text, so it is safe to show to MCP clients.
/// </summary>
internal sealed class MerakiApiException : HttpRequestException {
    public MerakiApiException() { }

    public MerakiApiException(string message) : base(message) { }

    public MerakiApiException(string message, Exception innerException) : base(message, innerException) { }

    public MerakiApiException(string message, HttpStatusCode statusCode) : base(message, inner: null, statusCode) { }
}
