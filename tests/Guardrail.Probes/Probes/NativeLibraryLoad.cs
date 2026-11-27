using System.Runtime.InteropServices;

namespace Guardrail.Probes;

// Expect RS0030: dynamic native loading would bypass the P/Invoke allowlist.
internal static class NativeLibraryLoadProbe
{
    internal static nint Load() => NativeLibrary.Load("kernel32.dll");
}
