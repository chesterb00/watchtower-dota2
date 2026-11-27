using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Configuration;
using Watchtower.Core.Hotkeys;
using Watchtower.Interop;

namespace Watchtower.App.Hotkeys;

internal sealed record HotkeyBindResult(bool Success, string Message, string? Warning = null);

internal sealed record HotkeyStatus(HotkeyAction Action, string? Gesture, bool Registered, string? Error, string? Warning);

/// <summary>
/// Owns Watchtower's global hotkeys. Bindings change live: a new combination is validated (format, safety rules,
/// duplicates) and registered before the old one is dropped, so a failed rebind never leaves an action unbound.
/// While the Settings recorder has focus, all hotkeys are suspended so the recorder can see the keys.
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private static readonly nint MessageOnlyParent = -3; // HWND_MESSAGE

    private readonly HwndSource _window;
    private readonly ILogger _log;
    private readonly Dictionary<HotkeyAction, HotkeyGesture> _bindings = [];
    private readonly Dictionary<HotkeyAction, string> _errors = [];
    private readonly Dictionary<HotkeyAction, string> _warnings = [];
    private readonly HashSet<HotkeyAction> _registered = [];
    private bool _suspended;

    public HotkeyManager(ILogger log)
    {
        _log = log;
        _window = new HwndSource(new HwndSourceParameters("Watchtower hotkeys")
        {
            ParentWindow = MessageOnlyParent,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WndProc);
    }

    /// <summary>Raised on the UI thread when a registered hotkey is pressed.</summary>
    public event EventHandler<HotkeyAction>? Pressed;

    public bool IsSuspended => _suspended;

    /// <summary>Binds every action from settings at startup. Returns human-readable problems.</summary>
    public IReadOnlyList<string> ApplyAll(HotkeySettings settings)
    {
        var problems = new List<string>();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var result = Bind(action, settings.Get(action), rememberOnFailure: true);
            if (!result.Success)
            {
                problems.Add($"{HotkeyDefaults.DisplayName(action)} ({settings.Get(action)}): {result.Message}");
            }
        }

        return problems;
    }

    /// <summary>Drops every binding and applies <paramref name="settings"/> from scratch (import / reset).</summary>
    public IReadOnlyList<string> RebindAll(HotkeySettings settings)
    {
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            Bind(action, null);
        }

        return ApplyAll(settings);
    }

    /// <summary>
    /// Changes one binding. Null/empty disables the action. On failure the previous binding stays active, unless
    /// <paramref name="rememberOnFailure"/> (startup), where the requested gesture is kept and marked as an error.
    /// </summary>
    public HotkeyBindResult Bind(HotkeyAction action, string? text, bool rememberOnFailure = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            UnregisterNative(action);
            _bindings.Remove(action);
            _errors.Remove(action);
            _warnings.Remove(action);
            _log.LogInformation("Hotkey {Action} disabled", action);
            return new HotkeyBindResult(true, "Disabled.");
        }

        if (!HotkeyGesture.TryParse(text, out var gesture, out var parseError))
        {
            return Fail(action, parseError!, null, rememberOnFailure);
        }

        var (ruleError, warning) = HotkeyRules.Check(gesture);
        if (ruleError is not null)
        {
            return Fail(action, ruleError, gesture, rememberOnFailure);
        }

        foreach (var (other, existing) in _bindings)
        {
            if (other != action && existing.Modifiers == gesture.Modifiers && existing.VirtualKey == gesture.VirtualKey)
            {
                return Fail(action, $"{gesture} is already used for \"{HotkeyDefaults.DisplayName(other)}\".", gesture, rememberOnFailure);
            }
        }

        if (_bindings.TryGetValue(action, out var current) && current == gesture && (_registered.Contains(action) || _suspended))
        {
            return new HotkeyBindResult(true, "Unchanged.", warning);
        }

        var hadOld = _bindings.TryGetValue(action, out var old);
        var oldWasRegistered = _registered.Contains(action);
        UnregisterNative(action);

        var (ok, error) = HotkeyInterop.Register(_window.Handle, IdFor(action), (uint)gesture.Modifiers, gesture.VirtualKey);
        if (!ok)
        {
            if (hadOld && oldWasRegistered)
            {
                RegisterNative(action, old);
            }

            var reason = error == HotkeyInterop.ErrorHotkeyAlreadyRegistered
                ? $"{gesture} is already used by another program. Pick a different combination."
                : $"Windows refused {gesture} (error {error}).";
            return Fail(action, reason, gesture, rememberOnFailure);
        }

        if (_suspended)
        {
            // Availability confirmed; stay unregistered until Resume().
            HotkeyInterop.Unregister(_window.Handle, IdFor(action));
        }
        else
        {
            _registered.Add(action);
        }

        _bindings[action] = gesture;
        _errors.Remove(action);
        SetWarning(action, warning);
        _log.LogInformation("Hotkey {Action} = {Gesture}", action, gesture);
        return new HotkeyBindResult(true, "Saved.", warning);
    }

    /// <summary>Releases every hotkey (e.g. while the Settings recorder listens for a new combination).</summary>
    public void Suspend()
    {
        if (_suspended)
        {
            return;
        }

        foreach (var action in _registered.ToList())
        {
            UnregisterNative(action);
        }

        _suspended = true;
    }

    public void Resume()
    {
        if (!_suspended)
        {
            return;
        }

        _suspended = false;
        foreach (var (action, gesture) in _bindings.ToList())
        {
            if (!RegisterNative(action, gesture))
            {
                _errors[action] = $"{gesture} is no longer available (another program took it).";
            }
        }
    }

    public IReadOnlyList<HotkeyStatus> Status() =>
        Enum.GetValues<HotkeyAction>()
            .Select(a => new HotkeyStatus(
                a,
                _bindings.TryGetValue(a, out var g) ? g.ToString() : null,
                _registered.Contains(a),
                _errors.GetValueOrDefault(a),
                _warnings.GetValueOrDefault(a)))
            .ToList();

    public void Dispose()
    {
        foreach (var action in _registered.ToList())
        {
            UnregisterNative(action);
        }

        _window.RemoveHook(WndProc);
        _window.Dispose();
    }

    /// <summary>Dispatches a WM_HOTKEY id (internal so tests can exercise dispatch without sending input).</summary>
    internal bool Dispatch(int id)
    {
        var action = (HotkeyAction)(id - 1);
        if (!Enum.IsDefined(action) || !_registered.Contains(action))
        {
            return false;
        }

        _log.LogInformation("Hotkey pressed: {Action}", action);
        Pressed?.Invoke(this, action);
        return true;
    }

    private static int IdFor(HotkeyAction action) => (int)action + 1;

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == HotkeyInterop.WmHotkey)
        {
            handled = Dispatch((int)wParam);
        }

        return 0;
    }

    private HotkeyBindResult Fail(HotkeyAction action, string message, HotkeyGesture? gesture, bool remember)
    {
        if (remember)
        {
            UnregisterNative(action);
            if (gesture is { } g)
            {
                _bindings[action] = g;
            }

            _errors[action] = message;
        }

        _log.LogWarning("Hotkey {Action} not bound: {Reason}", action, message);
        return new HotkeyBindResult(false, message);
    }

    private bool RegisterNative(HotkeyAction action, HotkeyGesture gesture)
    {
        var (ok, _) = HotkeyInterop.Register(_window.Handle, IdFor(action), (uint)gesture.Modifiers, gesture.VirtualKey);
        if (ok)
        {
            _registered.Add(action);
        }

        return ok;
    }

    private void UnregisterNative(HotkeyAction action)
    {
        if (_registered.Remove(action))
        {
            HotkeyInterop.Unregister(_window.Handle, IdFor(action));
        }
    }

    private void SetWarning(HotkeyAction action, string? warning)
    {
        if (warning is null)
        {
            _warnings.Remove(action);
        }
        else
        {
            _warnings[action] = warning;
        }
    }
}
