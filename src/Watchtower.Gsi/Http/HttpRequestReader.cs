using System.Globalization;
using System.Text;

namespace Watchtower.Gsi.Http;

internal sealed class HttpProtocolException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record HttpRequestData(string Method, string Target, string Version, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public bool KeepAlive
    {
        get
        {
            Headers.TryGetValue("Connection", out var connection);
            if (string.Equals(Version, "HTTP/1.1", StringComparison.OrdinalIgnoreCase))
            {
                return connection is null || !connection.Contains("close", StringComparison.OrdinalIgnoreCase);
            }

            return connection is not null && connection.Contains("keep-alive", StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>
/// Minimal, bounded HTTP/1.1 request reader for GSI: request line, headers, Content-Length or chunked body.
/// Supports keep-alive (several requests per connection). Hard limits stop a misbehaving local client from
/// exhausting memory.
/// </summary>
internal sealed class HttpRequestReader(Stream stream)
{
    public const int MaxHeaderBytes = 16 * 1024;
    public const int MaxBodyBytes = 4 * 1024 * 1024;
    private const int MaxLineBytes = 1024;

    private byte[] _buffer = new byte[8 * 1024];
    private int _start;
    private int _end;

    /// <summary>Reads the next request, or returns null if the client closed the connection cleanly.</summary>
    public async ValueTask<HttpRequestData?> ReadAsync(CancellationToken cancellationToken)
    {
        int headerEnd;
        while ((headerEnd = IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (_end - _start >= MaxHeaderBytes)
            {
                throw new HttpProtocolException(431, "Request headers too large");
            }

            if (await FillAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                if (_end == _start)
                {
                    return null;
                }

                throw new HttpProtocolException(400, "Connection closed inside request headers");
            }
        }

        var head = Encoding.ASCII.GetString(_buffer, _start, headerEnd - _start);
        _start = headerEnd + 4;

        var lines = head.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            throw new HttpProtocolException(400, "Malformed request line");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                throw new HttpProtocolException(400, "Malformed header");
            }

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        byte[] body;
        if (headers.TryGetValue("Transfer-Encoding", out var encoding) && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (headers.TryGetValue("Content-Length", out var lengthText))
        {
            if (!int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            {
                throw new HttpProtocolException(400, "Invalid Content-Length");
            }

            if (length > MaxBodyBytes)
            {
                throw new HttpProtocolException(413, "Body too large");
            }

            body = await ReadExactAsync(length, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            body = [];
        }

        return new HttpRequestData(requestLine[0], requestLine[1], requestLine[2], headers, body);
    }

    private int IndexOf(ReadOnlySpan<byte> pattern)
    {
        var index = _buffer.AsSpan(_start, _end - _start).IndexOf(pattern);
        return index < 0 ? -1 : _start + index;
    }

    private async ValueTask<int> FillAsync(CancellationToken cancellationToken)
    {
        if (_start > 0)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }

        var read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
        _end += read;
        return read;
    }

    private async ValueTask<byte[]> ReadExactAsync(int length, CancellationToken cancellationToken)
    {
        var body = new byte[length];
        var buffered = Math.Min(length, _end - _start);
        Buffer.BlockCopy(_buffer, _start, body, 0, buffered);
        _start += buffered;

        var offset = buffered;
        while (offset < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new HttpProtocolException(400, "Connection closed inside request body");
            }

            offset += read;
        }

        return body;
    }

    private async ValueTask<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        int lineEnd;
        while ((lineEnd = IndexOf("\r\n"u8)) < 0)
        {
            if (_end - _start >= MaxLineBytes)
            {
                throw new HttpProtocolException(400, "Chunk line too long");
            }

            if (await FillAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new HttpProtocolException(400, "Connection closed inside chunked body");
            }
        }

        var line = Encoding.ASCII.GetString(_buffer, _start, lineEnd - _start);
        _start = lineEnd + 2;
        return line;
    }

    private async ValueTask<byte[]> ReadChunkedAsync(CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        while (true)
        {
            var sizeText = (await ReadLineAsync(cancellationToken).ConfigureAwait(false)).Split(';')[0].Trim();
            if (!int.TryParse(sizeText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size) || size < 0)
            {
                throw new HttpProtocolException(400, "Invalid chunk size");
            }

            if (size == 0)
            {
                while ((await ReadLineAsync(cancellationToken).ConfigureAwait(false)).Length > 0)
                {
                    // Discard trailers.
                }

                return body.ToArray();
            }

            if (body.Length + size > MaxBodyBytes)
            {
                throw new HttpProtocolException(413, "Body too large");
            }

            var chunk = await ReadExactAsync(size, cancellationToken).ConfigureAwait(false);
            body.Write(chunk);
            if ((await ReadLineAsync(cancellationToken).ConfigureAwait(false)).Length != 0)
            {
                throw new HttpProtocolException(400, "Missing CRLF after chunk");
            }
        }
    }
}
