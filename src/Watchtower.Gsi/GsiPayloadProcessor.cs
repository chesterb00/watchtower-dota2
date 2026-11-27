using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Watchtower.Gsi.Http;
using Watchtower.Gsi.Recording;
using Watchtower.Gsi.State;

namespace Watchtower.Gsi;

/// <summary>Authenticates, parses, (optionally) records and stores each GSI payload.</summary>
public sealed class GsiPayloadProcessor : IGsiPayloadSink
{
    private readonly byte[] _expectedToken;
    private readonly GameStateStore _store;
    private readonly GsiSessionRecorder? _recorder;
    private readonly TimeProvider _time;

    public GsiPayloadProcessor(string expectedToken, GameStateStore store, GsiSessionRecorder? recorder = null, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedToken);
        _expectedToken = Encoding.UTF8.GetBytes(expectedToken);
        _store = store;
        _recorder = recorder;
        _time = time ?? TimeProvider.System;
    }

    public GsiProcessResult Process(ReadOnlyMemory<byte> body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return GsiProcessResult.Malformed;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return GsiProcessResult.Malformed;
            }

            if (!TokenMatches(root))
            {
                return GsiProcessResult.Unauthorized;
            }

            var state = GsiPayloadParser.Parse(root, _time.GetUtcNow());
            _recorder?.Record(root);
            _store.Update(state);
            return GsiProcessResult.Accepted;
        }
    }

    private bool TokenMatches(JsonElement root)
    {
        if (!root.TryGetProperty("auth", out var auth) || auth.ValueKind != JsonValueKind.Object
            || !auth.TryGetProperty("token", out var token) || token.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token.GetString() ?? string.Empty), _expectedToken);
    }
}
