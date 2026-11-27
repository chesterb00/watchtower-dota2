using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Matching;

namespace Watchtower.App.Draft;

/// <summary>
/// Wires the draft assistant together: each scan of the capture service goes to the recognizer, and each
/// recognition to the assistant. When a slot matches a hero for the first time, a confirmation scan follows
/// <see cref="ConfirmDelay"/> later instead of waiting a whole interval, so a pick locks (and the panel
/// updates) about 1.25 s after it appears at worst.
/// </summary>
internal sealed class DraftPipeline : IDisposable
{
    public static readonly TimeSpan DefaultConfirmDelay = TimeSpan.FromMilliseconds(250);

    private readonly DraftCaptureService _capture;
    private readonly DraftRecognizer _recognizer;
    private readonly DraftAssistant _assistant;
    private int _confirmPending;

    public DraftPipeline(DraftCaptureService capture, DraftRecognizer recognizer, DraftAssistant assistant, TimeSpan? confirmDelay = null)
    {
        _capture = capture;
        _recognizer = recognizer;
        _assistant = assistant;
        ConfirmDelay = confirmDelay ?? DefaultConfirmDelay;
        _capture.FrameCaptured += OnFrame;
        _recognizer.Updated += OnRecognition;
    }

    public TimeSpan ConfirmDelay { get; }

    public void Dispose()
    {
        _capture.FrameCaptured -= OnFrame;
        _recognizer.Updated -= OnRecognition;
    }

    private void OnFrame(object? sender, DraftFrame frame) => _recognizer.Process(frame);

    private void OnRecognition(object? sender, DraftRecognition recognition)
    {
        if (recognition.Slots.Any(s => s.Status == SlotStatus.Candidate) && Interlocked.Exchange(ref _confirmPending, 1) == 0)
        {
            _ = Task.Delay(ConfirmDelay).ContinueWith(
                _ =>
                {
                    Interlocked.Exchange(ref _confirmPending, 0);
                    _capture.RequestRescan();
                },
                TaskScheduler.Default);
        }

        _assistant.OnRecognition(recognition);
    }
}
