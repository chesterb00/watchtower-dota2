using System.Diagnostics;

namespace Guardrail.Probes;

// Expect RS0030: Process.MainModule reads process memory internally.
internal static class ProcessMainModuleProbe
{
    internal static string? Path() => Process.GetCurrentProcess().MainModule?.FileName;
}
