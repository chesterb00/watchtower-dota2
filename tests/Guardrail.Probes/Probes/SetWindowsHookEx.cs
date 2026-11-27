using System.Runtime.InteropServices;

namespace Guardrail.Probes;

// Expect WT0003: hooks are permanently forbidden.
internal static class SetWindowsHookExProbe
{
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    internal static extern nint Hook(int id, nint proc, nint module, uint threadId);
}
