using System.Runtime.InteropServices;

namespace Guardrail.Probes;

// Expect WT0003: input automation is permanently forbidden (LibraryImport path).
internal static partial class SendInputProbe
{
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint SendInput(uint count, nint inputs, int size);
}
