using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Watchtower.Core.Logging;

/// <summary>
/// Minimal daily-rolling file logger (<c>watchtower-yyyyMMdd.log</c>). Writes happen on a background task
/// so logging never blocks the UI or timer threads. Old files are deleted after the retention period.
/// Logging failures are swallowed: diagnostics must never crash the overlay.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const string FilePrefix = "watchtower-";
    public const string FileExtension = ".log";

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
    private readonly Task _writer;
    private volatile LogLevel _minimumLevel;
    private int _disposed;

    public FileLoggerProvider(string directory, int retentionDays = 7, LogLevel minimumLevel = LogLevel.Information, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _time = time ?? TimeProvider.System;
        _minimumLevel = minimumLevel;
        Directory.CreateDirectory(directory);
        DeleteExpired(Math.Max(1, retentionDays));
        _writer = Task.Run(WriteLoopAsync);
    }

    /// <summary>Can be changed at runtime (e.g. after settings load).</summary>
    public LogLevel MinimumLevel
    {
        get => _minimumLevel;
        set => _minimumLevel = value;
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, static (name, provider) => new FileLogger(provider, name), this);

    public string CurrentFilePath => PathFor(_time.GetLocalNow());

    internal DateTimeOffset Now => _time.GetLocalNow();

    internal void Enqueue(string line)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _queue.Writer.TryWrite(line);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _queue.Writer.TryComplete();
        try
        {
            _writer.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Never let shutdown fail because of logging.
        }
    }

    private string PathFor(DateTimeOffset when) =>
        Path.Combine(_directory, FilePrefix + when.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + FileExtension);

    private async Task WriteLoopAsync()
    {
        StreamWriter? writer = null;
        string? currentPath = null;
        var reader = _queue.Reader;
        try
        {
            // Drain everything available, then flush once per batch.
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                try
                {
                    while (reader.TryRead(out var line))
                    {
                        var path = PathFor(_time.GetLocalNow());
                        if (writer is null || path != currentPath)
                        {
                            if (writer is not null)
                            {
                                await writer.DisposeAsync().ConfigureAwait(false);
                            }

                            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                            currentPath = path;
                        }

                        await writer.WriteLineAsync(line).ConfigureAwait(false);
                    }

                    if (writer is not null)
                    {
                        await writer.FlushAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Drop the batch and reopen next time (e.g. disk full, file locked by an editor).
                    if (writer is not null)
                    {
                        await writer.DisposeAsync().ConfigureAwait(false);
                    }

                    writer = null;
                }
            }
        }
        finally
        {
            if (writer is not null)
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private void DeleteExpired(int retentionDays)
    {
        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        foreach (var file in Directory.EnumerateFiles(_directory, FilePrefix + "*" + FileExtension))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        private readonly string _shortCategory = category[(category.LastIndexOf('.') + 1)..];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= provider.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var builder = new StringBuilder(160)
                .Append(provider.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append(" [").Append(Abbreviate(logLevel)).Append("] ")
                .Append(_shortCategory).Append(": ")
                .Append(formatter(state, exception));
            if (exception is not null)
            {
                builder.AppendLine().Append(exception);
            }

            provider.Enqueue(builder.ToString());
        }

        private static string Abbreviate(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???",
        };
    }
}
