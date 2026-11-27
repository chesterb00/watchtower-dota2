using System.Net;

namespace Watchtower.Draft.Data.Http;

/// <summary>The network is off limits right now (a match is in progress); nothing was sent.</summary>
public sealed class NetworkBlockedException(string message) : Exception(message);

/// <summary>A request broke <see cref="MetaHttpPolicy"/>; nothing was sent. Always a programming error.</summary>
public sealed class MetaRequestRefusedException(string message) : Exception(message);

/// <summary>A server answered with an error after all retries.</summary>
public sealed class MetaHttpException(string message, HttpStatusCode? status = null, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;
}
