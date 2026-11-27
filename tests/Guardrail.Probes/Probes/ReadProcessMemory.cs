using System.Runtime.InteropServices;

namespace Guardrail.Probes;

// Expect WT0003: reading another process's memory is permanently forbidden.
internal static class ReadProcessMemoryProbe
{
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
}
