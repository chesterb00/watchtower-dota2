namespace Guardrail.Probes;

// Expect RS0030: input automation is forbidden.
internal static class SendKeysProbe
{
    internal static void Press() => System.Windows.Forms.SendKeys.SendWait("{F9}");
}
