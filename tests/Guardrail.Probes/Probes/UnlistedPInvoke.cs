using System.Runtime.InteropServices;

namespace Guardrail.Probes;

// Expect WT0001 (not allowlisted) and WT0002 (outside Watchtower.Interop).
internal static class UnlistedPInvokeProbe
{
    [DllImport("user32.dll")]
    internal static extern bool MessageBeep(uint type);
}
