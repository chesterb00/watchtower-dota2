using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Watchtower.Guardrails.Tests;

/// <summary>
/// Network fair-play layer: reads the compiled metadata of every Watchtower assembly and checks which
/// networking types it references. Outbound HTTP exists only in Watchtower.Draft.Data, where every
/// request passes the host/path allowlist (MetaHttpPolicy: aggregate hero statistics, never player or
/// match data). Sockets exist only in Watchtower.Gsi, for the loopback GSI listener. Nothing captures
/// packets or opens raw sockets anywhere (see also eng/BannedSymbols.txt).
/// </summary>
public sealed class NetworkPolicyTests
{
    /// <summary>Types that send requests to other machines.</summary>
    private static readonly HashSet<string> OutboundHttpTypes = new(StringComparer.Ordinal)
    {
        "System.Net.Http.HttpClient",
        "System.Net.Http.HttpMessageInvoker",
        "System.Net.Http.SocketsHttpHandler",
        "System.Net.Http.HttpClientHandler",
        "System.Net.Http.WinHttpHandler",
        "System.Net.WebClient",
        "System.Net.WebRequest",
        "System.Net.HttpWebRequest",
        "System.Net.FtpWebRequest",
        "System.Net.WebSockets.ClientWebSocket",
        "System.Net.Quic.QuicConnection",
    };

    /// <summary>Socket types: allowed only for the loopback GSI listener.</summary>
    private static readonly HashSet<string> SocketTypes = new(StringComparer.Ordinal)
    {
        "System.Net.Sockets.Socket",
        "System.Net.Sockets.TcpListener",
        "System.Net.Sockets.TcpClient",
        "System.Net.Sockets.UdpClient",
        "System.Net.Sockets.RawSocket",
    };

    private const string HttpAssembly = "Watchtower.Draft.Data";
    private const string SocketAssembly = "Watchtower.Gsi";

    [Fact]
    public void Outbound_http_exists_only_in_the_meta_data_library()
    {
        var violations = References(OutboundHttpTypes).Where(r => r.Assembly != HttpAssembly).Select(r => $"{r.Assembly}: {r.Type}").ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void Sockets_exist_only_in_the_GSI_listener()
    {
        var violations = References(SocketTypes).Where(r => r.Assembly != SocketAssembly).Select(r => $"{r.Assembly}: {r.Type}").ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void The_meta_data_library_really_is_where_http_lives()
    {
        // Guards the two tests above against silently scanning nothing.
        Assert.Contains(References(OutboundHttpTypes), r => r.Assembly == HttpAssembly && r.Type == "System.Net.Http.HttpClient");
        Assert.Contains(References(SocketTypes), r => r.Assembly == SocketAssembly && r.Type == "System.Net.Sockets.TcpListener");
    }

    [Fact]
    public void HttpClient_is_created_in_one_place_only()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(f => File.ReadAllText(f).Contains("new HttpClient(", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepoPaths.Root, f).Replace('\\', '/'))
            .ToList();

        Assert.Equal(["src/Watchtower.Draft.Data/Http/MetaHttpClient.cs"], files);
        Assert.Contains("new FairPlayHttpHandler(", File.ReadAllText(Path.Combine(RepoPaths.Root, "src", "Watchtower.Draft.Data", "Http", "MetaHttpClient.cs")), StringComparison.Ordinal);
    }

    private static List<(string Assembly, string Type)> References(HashSet<string> types)
    {
        var hits = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Watchtower*.dll")
                     .Where(path => !Path.GetFileName(path).Contains(".Tests", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            var md = pe.GetMetadataReader();
            var assembly = md.GetString(md.GetAssemblyDefinition().Name);
            foreach (var handle in md.TypeReferences)
            {
                var reference = md.GetTypeReference(handle);
                var name = $"{md.GetString(reference.Namespace)}.{md.GetString(reference.Name)}";
                if (types.Contains(name))
                {
                    hits.Add((assembly, name));
                }
            }

            foreach (var handle in md.TypeDefinitions)
            {
                var definition = md.GetTypeDefinition(handle);
                if (!definition.BaseType.IsNil && definition.BaseType.Kind == HandleKind.TypeReference)
                {
                    var baseType = md.GetTypeReference((TypeReferenceHandle)definition.BaseType);
                    var name = $"{md.GetString(baseType.Namespace)}.{md.GetString(baseType.Name)}";
                    if (types.Contains(name))
                    {
                        hits.Add((assembly, name));
                    }
                }
            }
        }

        return hits;
    }
}
