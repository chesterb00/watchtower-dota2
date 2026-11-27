using System.Diagnostics;

namespace Guardrail.Probes;

// Expect RS0030: no process enumeration.
internal static class GetProcessesByNameProbe
{
    internal static int Count() => Process.GetProcessesByName("dota2").Length;
}
