using System.Net.Sockets;

namespace Guardrail.Probes;

// Expect RS0030: raw sockets (packet sniffing) are forbidden.
internal static class RawSocketProbe
{
    internal static Socket Open() => new(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
}
