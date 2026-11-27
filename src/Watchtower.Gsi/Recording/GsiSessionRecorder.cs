using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchtower.Gsi.Recording;

/// <summary>
/// Optional diagnostics: writes every GSI payload, redacted by <see cref="GsiRedactor"/>, to a local JSONL file
/// (<c>{"t": ms-since-start, "payload": {...}}</c>). Used to learn exactly what Valve sends to players, and as
/// replayable test data. Files never leave the machine.
/// </summary>
public sealed class GsiSessionRecorder(string directory, TimeProvider? time = null) : IDisposable
{
    public const string FormatName = "watchtower-gsi";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private StreamWriter? _writer;
    private long _startTimestamp;

    public string Directory { get; } = directory;

    public string? CurrentFile { get; private set; }

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _writer is not null;
            }
        }
    }

    public string Start()
    {
        lock (_gate)
        {
            if (_writer is not null && CurrentFile is not null)
            {
                return CurrentFile;
            }

            System.IO.Directory.CreateDirectory(Directory);
            var stamp = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var path = Path.Combine(Directory, $"gsi-session-{stamp}.jsonl");
            _writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _startTimestamp = _time.GetTimestamp();
            var header = new JsonObject
            {
                ["recording"] = FormatName,
                ["version"] = 1,
                ["startedAt"] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                ["redacted"] = true,
            };
            _writer.WriteLine(header.ToJsonString());
            _writer.Flush();
            CurrentFile = path;
            return path;
        }
    }

    public void Record(JsonElement payload)
    {
        lock (_gate)
        {
            if (_writer is null)
            {
                return;
            }

            var node = JsonNode.Parse(payload.GetRawText());
            GsiRedactor.Redact(node);
            var line = new JsonObject
            {
                ["t"] = (long)_time.GetElapsedTime(_startTimestamp).TotalMilliseconds,
                ["payload"] = node,
            };
            _writer.WriteLine(line.ToJsonString());
            _writer.Flush();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    public void Dispose() => Stop();

    /// <summary>Reads a recording back as (offset, payload) pairs, skipping the header line.</summary>
    public static IEnumerable<(TimeSpan At, JsonObject Payload)> Read(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || JsonNode.Parse(line) is not JsonObject entry || entry.ContainsKey("recording"))
            {
                continue;
            }

            if (entry["payload"] is JsonObject payload && entry["t"]?.GetValue<long>() is { } ms)
            {
                entry.Remove("payload");
                yield return (TimeSpan.FromMilliseconds(ms), payload);
            }
        }
    }
}
