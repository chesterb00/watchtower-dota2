using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.App.Hotkeys;
using Watchtower.Core.Configuration;
using Watchtower.Core.Hotkeys;

namespace Watchtower.App.Tests;

/// <summary>
/// Real RegisterHotKey calls on Watchtower's message-only window. Only Ctrl+Alt+Shift+F21..F24 combinations
/// are used (keys no physical keyboard has), so nothing clashes with the running app or the user's programs.
/// </summary>
public sealed class HotkeyManagerTests
{
    [Fact]
    public void Binding_registers_and_presses_are_dispatched() => RunSta(() =>
    {
        using var manager = new HotkeyManager(NullLogger.Instance);
        var pressed = new List<HotkeyAction>();
        manager.Pressed += (_, action) => pressed.Add(action);

        var result = manager.Bind(HotkeyAction.RoshanKilled, "Ctrl+Alt+Shift+F24");

        Assert.True(result.Success, result.Message);
        Assert.True(manager.Status().Single(s => s.Action == HotkeyAction.RoshanKilled).Registered);
        Assert.True(manager.Dispatch((int)HotkeyAction.RoshanKilled + 1));
        Assert.Equal(new[] { HotkeyAction.RoshanKilled }, pressed);
        Assert.False(manager.Dispatch((int)HotkeyAction.Undo + 1)); // unbound action: ignored
    });

    [Fact]
    public void Duplicates_invalid_and_unsafe_combinations_are_refused_and_the_old_binding_stays() => RunSta(() =>
    {
        using var manager = new HotkeyManager(NullLogger.Instance);
        Assert.True(manager.Bind(HotkeyAction.RoshanKilled, "Ctrl+Alt+Shift+F24").Success);
        Assert.True(manager.Bind(HotkeyAction.TormentorKilled, "Ctrl+Alt+Shift+F23").Success);

        var duplicate = manager.Bind(HotkeyAction.TormentorKilled, "Ctrl+Alt+Shift+F24");
        var invalid = manager.Bind(HotkeyAction.TormentorKilled, "Ctrl+Nope");
        var plainKey = manager.Bind(HotkeyAction.TormentorKilled, "R");

        Assert.Contains("already used for \"Roshan killed\"", duplicate.Message, StringComparison.Ordinal);
        Assert.False(invalid.Success);
        Assert.Contains("Add Ctrl or Alt", plainKey.Message, StringComparison.Ordinal);
        var tormentor = manager.Status().Single(s => s.Action == HotkeyAction.TormentorKilled);
        Assert.Equal("Ctrl+Alt+Shift+F23", tormentor.Gesture);
        Assert.True(tormentor.Registered);
    });

    [Fact]
    public void A_combination_held_by_another_program_is_reported() => RunSta(() =>
    {
        using var other = new HotkeyManager(NullLogger.Instance); // stands in for "another program"
        using var manager = new HotkeyManager(NullLogger.Instance);
        Assert.True(other.Bind(HotkeyAction.Mute, "Ctrl+Alt+Shift+F22").Success);

        var result = manager.Bind(HotkeyAction.Mute, "Ctrl+Alt+Shift+F22");

        Assert.False(result.Success);
        Assert.Contains("already used by another program", result.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void Startup_keeps_taken_bindings_visible_as_errors() => RunSta(() =>
    {
        using var other = new HotkeyManager(NullLogger.Instance);
        Assert.True(other.Bind(HotkeyAction.Undo, "Ctrl+Alt+Shift+F21").Success);
        using var manager = new HotkeyManager(NullLogger.Instance);
        var settings = new HotkeySettings
        {
            RoshanKilled = "Ctrl+Alt+Shift+F24",
            TormentorKilled = null,
            Undo = "Ctrl+Alt+Shift+F21",
            Mute = null,
            DraftRescan = null,
            InteractiveMode = null,
        };

        var problems = manager.ApplyAll(settings);

        Assert.Contains("Undo last kill", Assert.Single(problems), StringComparison.Ordinal);
        var undo = manager.Status().Single(s => s.Action == HotkeyAction.Undo);
        Assert.Equal("Ctrl+Alt+Shift+F21", undo.Gesture);
        Assert.False(undo.Registered);
        Assert.NotNull(undo.Error);
        Assert.True(manager.Status().Single(s => s.Action == HotkeyAction.RoshanKilled).Registered);
    });

    [Fact]
    public void Clearing_unregisters_and_suspend_resume_round_trips() => RunSta(() =>
    {
        using var manager = new HotkeyManager(NullLogger.Instance);
        manager.Bind(HotkeyAction.RoshanKilled, "Ctrl+Alt+Shift+F24");
        manager.Bind(HotkeyAction.Undo, "Ctrl+Alt+Shift+F23");

        manager.Suspend();
        Assert.All(manager.Status(), s => Assert.False(s.Registered));
        Assert.False(manager.Dispatch((int)HotkeyAction.RoshanKilled + 1));

        manager.Resume();
        Assert.True(manager.Status().Single(s => s.Action == HotkeyAction.RoshanKilled).Registered);

        Assert.True(manager.Bind(HotkeyAction.Undo, null).Success);
        var undo = manager.Status().Single(s => s.Action == HotkeyAction.Undo);
        Assert.Null(undo.Gesture);
        Assert.False(undo.Registered);
    });

    [Fact]
    public void Rebinding_while_suspended_takes_effect_on_resume() => RunSta(() =>
    {
        using var manager = new HotkeyManager(NullLogger.Instance);
        manager.Bind(HotkeyAction.RoshanKilled, "Ctrl+Alt+Shift+F24");
        manager.Suspend();

        Assert.True(manager.Bind(HotkeyAction.RoshanKilled, "Ctrl+Alt+Shift+F23").Success);
        manager.Resume();

        var roshan = manager.Status().Single(s => s.Action == HotkeyAction.RoshanKilled);
        Assert.Equal("Ctrl+Alt+Shift+F23", roshan.Gesture);
        Assert.True(roshan.Registered);
    });

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
