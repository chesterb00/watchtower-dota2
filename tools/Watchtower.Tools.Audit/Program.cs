using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Watchtower.FairPlay;

// WatchtowerAudit: checks the shipped single-file Watchtower.exe against the fair-play rules.
//
//   WatchtowerAudit [<Watchtower.exe>] [--allowlist <eng/PInvokeAllowlist.txt>] [--report <file.md>]
//
// It reads the bundle manifest embedded in the exe and inspects every file in it, without running or
// loading anything:
//   * Watchtower's own assemblies: every native call must be on the allowlist and none on the denylist;
//     outbound HTTP only in Watchtower.Draft.Data; sockets only in Watchtower.Gsi; System.Diagnostics.Process
//     used only for its own process and for opening files/links (never to reach another process).
//   * Native code (the exe's host and Microsoft's bundled runtime libraries): imported functions are listed;
//     denylisted ones must be explained (they belong to the .NET runtime, not to Watchtower), and WPF's
//     pen/touch component must not be shipped.
//   * Clean machine: the runtime must be inside the exe, and every DLL native code loads must be part of
//     Windows or inside the exe (no Visual C++ redistributable, no installed .NET).

var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var positional = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
    {
        options[args[i][2..]] = args[++i];
    }
    else
    {
        positional.Add(args[i]);
    }
}

var root = FindRepoRoot();
var exePath = Path.GetFullPath(positional.FirstOrDefault() ?? Path.Combine(root, "artifacts", "publish", "win-x64", "Watchtower.exe"));
var allowlist = NativeApiRules.ParseAllowlist(File.ReadAllText(options.GetValueOrDefault("allowlist") ?? Path.Combine(root, "eng", NativeApiRules.AllowlistFileName)));
var image = File.ReadAllBytes(exePath);
var report = new StringBuilder();
var failures = new List<string>();

void Line(string text = "")
{
    Console.WriteLine(text);
    report.AppendLine(text);
}

Line($"# Watchtower release audit");
Line();
Line($"- File: `{Path.GetFileName(exePath)}`, {image.Length / 1048576.0:0.0} MB, SHA-256 `{Convert.ToHexString(SHA256.HashData(image))}`");
Line($"- Audited: {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}, against `eng/{NativeApiRules.AllowlistFileName}` ({allowlist.Count} entries) and the hard denylist in `NativeApiRules`");

var bundle = Bundle.Read(image);
if (bundle is null)
{
    Line("- Not a single-file bundle: nothing to inspect.");
    return 2;
}

Line($"- Bundle format {bundle.Major}.{bundle.Minor}: {bundle.Files.Count} embedded files ({bundle.Files.Count(f => f.Type == 1)} assemblies, {bundle.Files.Count(f => f.Type == 2)} native libraries)");
Line();

// 1. Watchtower's own assemblies.
Line("## Watchtower's own code");
Line();
var ownAssemblies = bundle.Files.Where(f => f.Type == 1 && Path.GetFileName(f.Path).StartsWith("Watchtower", StringComparison.OrdinalIgnoreCase)).ToList();
var ownImports = new List<(string Assembly, string Key)>();
var httpUsers = new SortedSet<string>();
var socketUsers = new SortedSet<string>();
var processMembers = new SortedSet<string>();
foreach (var file in ownAssemblies)
{
    var scan = Managed.Scan(bundle.Bytes(file));
    foreach (var (module, entry) in scan.PInvokes)
    {
        var key = NativeApiRules.Key(module, entry);
        ownImports.Add((scan.Name, key));
        if (NativeApiRules.GetForbiddenReason(entry) is { } reason)
        {
            failures.Add($"{scan.Name}: {key} is denylisted ({reason})");
        }
        else if (!allowlist.Contains(key))
        {
            failures.Add($"{scan.Name}: {key} is not on the allowlist");
        }
        else if (scan.Name != NativeApiRules.InteropAssemblyName)
        {
            failures.Add($"{scan.Name}: {key} is declared outside {NativeApiRules.InteropAssemblyName}");
        }
    }

    if (scan.TypeReferences.Overlaps(Managed.OutboundHttpTypes))
    {
        httpUsers.Add(scan.Name);
    }

    if (scan.TypeReferences.Overlaps(Managed.SocketTypes))
    {
        socketUsers.Add(scan.Name);
    }

    foreach (var member in scan.ProcessMembers)
    {
        processMembers.Add(member);
    }
}

Line($"- Assemblies: {string.Join(", ", ownAssemblies.Select(f => Path.GetFileNameWithoutExtension(f.Path)).Order())}");
Line($"- Native calls ({ownImports.Count}), all in `{NativeApiRules.InteropAssemblyName}`: {string.Join(", ", ownImports.Select(i => $"`{i.Key}`").Distinct().Order())}");
Check(ownImports.All(i => allowlist.Contains(i.Key)), "Every native call is on the allowlist");
Check(ownImports.All(i => NativeApiRules.GetForbiddenReason(i.Key[(i.Key.IndexOf('!') + 1)..]) is null), "No native call is on the hard denylist (process memory, injection, hooks, input, process enumeration, packet capture, window capture)");
Check(httpUsers.SetEquals(["Watchtower.Draft.Data"]), $"Outbound HTTP only in Watchtower.Draft.Data (found: {string.Join(", ", httpUsers)})");
Check(socketUsers.SetEquals(["Watchtower.Gsi"]), $"Sockets only in Watchtower.Gsi, the loopback GSI listener (found: {string.Join(", ", socketUsers)})");
var reachesOtherProcesses = processMembers.Where(m => !Managed.AllowedProcessMembers.Contains(m)).ToList();
Check(reachesOtherProcesses.Count == 0, $"System.Diagnostics.Process is used only for its own process and to open files/links: {string.Join(", ", processMembers)}{(reachesOtherProcesses.Count > 0 ? $" (NOT allowed: {string.Join(", ", reachesOtherProcesses)})" : string.Empty)}");
Line("- So Watchtower cannot obtain a handle to `dota2.exe`: it never calls OpenProcess / NtOpenProcess / DuplicateHandle (denylisted, and absent above) or the Process APIs that open other processes (GetProcessesByName, GetProcessById, Handle, MainModule, Modules).");
Line();

// 2. Native code shipped in the exe.
Line("## Native code in the exe (Microsoft .NET runtime and WPF)");
Line();
Line("In a self-contained single-file exe, the host *is* the .NET runtime (statically linked), so its imports are the runtime's. " +
    "Microsoft's native libraries import some functions that are on Watchtower's denylist for their own process (pausing the app's own threads for garbage collection, loading their own DLLs). " +
    "They are listed with the reason; an import that is not explained fails the audit.");
Line();
Line("| Native code | Imports | Denylisted imports, and why the runtime has them |");
Line("|---|---|---|");
var unexplained = new SortedSet<string>();
void NativeRow(string name, List<(string Dll, string Function)> imports)
{
    var flagged = imports.Where(i => NativeApiRules.GetForbiddenReason(i.Function) is not null).Select(i => i.Function).Distinct().Order().ToList();
    foreach (var function in flagged.Where(f => !RuntimeImports.Explained.ContainsKey(f)))
    {
        unexplained.Add($"{name}: {function}");
    }

    Line($"| `{name}` | {imports.Count} | {(flagged.Count == 0 ? "none" : string.Join("; ", flagged.Select(f => $"`{f}`: {RuntimeImports.Explained.GetValueOrDefault(f, "**unexplained**")}")))} |");
}

NativeRow("Watchtower.exe (runtime host)", Native.Imports(image));
foreach (var file in bundle.Files.Where(f => f.Type == 2).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
{
    NativeRow(file.Path, Native.Imports(bundle.Bytes(file)));
}

Line();
Check(unexplained.Count == 0, $"Every denylisted import in Microsoft's native code is explained{(unexplained.Count > 0 ? ": unexplained " + string.Join(", ", unexplained) : string.Empty)}");
Check(!bundle.Files.Any(f => Path.GetFileName(f.Path).StartsWith("PenImc", StringComparison.OrdinalIgnoreCase)),
    "WPF's pen/touch component (PenImc_cor3.dll, the only runtime part that can set a window hook) is not shipped; stylus support is switched off");
Line();

// 3. Nothing to install: the exe must run on a clean Windows 11.
Line("## Dependencies outside the exe (clean Windows 11)");
Line();
var runtimeConfig = bundle.Files.FirstOrDefault(f => f.Type == 4) is { } configFile ? Encoding.UTF8.GetString(bundle.Bytes(configFile)) : string.Empty;
var bundledNames = bundle.Files.Select(f => Path.GetFileName(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
var dependencies = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var (_, dll) in new[] { ("host", image) }.Concat(bundle.Files.Where(f => f.Type == 2).Select(f => (f.Path, bundle.Bytes(f))))
    .SelectMany(n => Native.Imports(n.Item2).Select(i => (n.Item1, i.Dll))))
{
    dependencies[dll] = bundledNames.Contains(dll) ? "inside the exe"
        : Dependencies.IsApiSet(dll) ? "Windows API set"
        : Dependencies.IsRedistributable(dll) ? "**Visual C++ redistributable: not on a clean Windows**"
        : File.Exists(Path.Combine(system32, dll)) ? "Windows"
        : "**not found**";
}

Line($"- Runtime: {(runtimeConfig.Contains("\"includedFrameworks\"", StringComparison.Ordinal) ? "self-contained (.NET and WPF are inside the exe)" : "**needs an installed .NET**")}");
Line($"- DLLs the native code loads: {string.Join(", ", dependencies.Select(d => $"`{d.Key}` ({d.Value})"))}");
Check(runtimeConfig.Contains("\"includedFrameworks\"", StringComparison.Ordinal), "The .NET runtime and WPF are inside the exe; no .NET install is needed");
var external = dependencies.Where(d => d.Value.StartsWith("**", StringComparison.Ordinal)).Select(d => d.Key).ToList();
Check(external.Count == 0, $"Every DLL the native code loads is part of Windows or inside the exe (no Visual C++ redistributable){(external.Count > 0 ? ": missing " + string.Join(", ", external) : string.Empty)}");

Line();
Line($"## Result: {(failures.Count == 0 ? "PASS" : "FAIL")}");
foreach (var failure in failures)
{
    Line($"- {failure}");
}

if (options.GetValueOrDefault("report") is { } reportPath)
{
    File.WriteAllText(reportPath, report.ToString());
}

return failures.Count == 0 ? 0 : 1;

void Check(bool ok, string text)
{
    Line($"- {(ok ? "PASS" : "FAIL")}: {text}");
    if (!ok)
    {
        failures.Add(text);
    }
}

static string FindRepoRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Watchtower.slnx")))
        {
            return dir.FullName;
        }
    }

    return Environment.CurrentDirectory;
}

/// <summary>Classifies the DLLs native code imports, for the clean-machine check.</summary>
internal static class Dependencies
{
    public static bool IsApiSet(string dll) =>
        dll.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase) || dll.StartsWith("ext-ms-win-", StringComparison.OrdinalIgnoreCase);

    // Present in System32 only when a Visual C++ redistributable was installed (ucrtbase.dll is part of Windows 10+).
    public static bool IsRedistributable(string dll) =>
        System.Text.RegularExpressions.Regex.IsMatch(dll, @"^(msvcp|vcruntime|vcomp|concrt|vccorlib|mfc)\d", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

/// <summary>Denylisted functions Microsoft's runtime libraries import for their own process, with the reason.</summary>
internal static class RuntimeImports
{
    private const string Loading = "the runtime and WPF load their own components and Windows DLLs";
    private const string Threads = "the garbage collector and debugger support pause and inspect the app's own threads";

    public static readonly IReadOnlyDictionary<string, string> Explained = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["LoadLibraryA"] = Loading,
        ["LoadLibraryW"] = Loading,
        ["LoadLibraryExA"] = Loading,
        ["LoadLibraryExW"] = Loading,
        ["GetProcAddress"] = "finds functions in the DLLs it loaded",
        ["SuspendThread"] = Threads,
        ["GetThreadContext"] = Threads,
        ["SetThreadContext"] = Threads,
        ["QueueUserAPC"] = "wakes the app's own threads (Thread.Interrupt, async I/O)",
        ["DuplicateHandle"] = "copies handles of the app's own threads and events",
        ["NtQuerySystemInformation"] = "reads system information such as processor count (no process memory)",
        ["GetWindowDC"] = "WPF draws the app's own windows",
        ["PostMessageW"] = "WPF posts messages between the app's own threads and windows",
        ["DeviceIoControl"] = "Direct3D shader compiler; never loaded, since Watchtower renders on the CPU (software rendering)",
    };
}

/// <summary>The .NET single-file bundle manifest (format used by Microsoft.NET.HostModel).</summary>
internal sealed record Bundle(uint Major, uint Minor, IReadOnlyList<BundleFile> Files, byte[] Image)
{
    private static readonly byte[] Signature =
    [
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    ];

    public static Bundle? Read(byte[] image)
    {
        var at = image.AsSpan().IndexOf(Signature);
        if (at < 8)
        {
            return null;
        }

        var headerOffset = BinaryPrimitives.ReadInt64LittleEndian(image.AsSpan(at - 8));
        if (headerOffset <= 0 || headerOffset >= image.Length)
        {
            return null;
        }

        using var reader = new BinaryReader(new MemoryStream(image, (int)headerOffset, image.Length - (int)headerOffset), Encoding.UTF8);
        var major = reader.ReadUInt32();
        var minor = reader.ReadUInt32();
        var count = reader.ReadInt32();
        reader.ReadString(); // bundle id
        if (major >= 2)
        {
            for (var i = 0; i < 4; i++)
            {
                reader.ReadInt64(); // deps.json and runtimeconfig.json locations
            }

            reader.ReadUInt64(); // flags
        }

        var files = new List<BundleFile>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = reader.ReadInt64();
            var size = reader.ReadInt64();
            var compressed = major >= 6 ? reader.ReadInt64() : 0;
            var type = reader.ReadByte();
            var path = reader.ReadString();
            files.Add(new BundleFile(path, type, offset, size, compressed));
        }

        return new Bundle(major, minor, files, image);
    }

    public byte[] Bytes(BundleFile file)
    {
        if (file.CompressedSize != 0)
        {
            throw new NotSupportedException($"{file.Path} is compressed; publish without EnableCompressionInSingleFile.");
        }

        return Image.AsSpan((int)file.Offset, (int)file.Size).ToArray();
    }
}

/// <summary>An embedded file. Type: 1 assembly, 2 native library, 3 deps.json, 4 runtimeconfig.json, 5 symbols.</summary>
internal sealed record BundleFile(string Path, byte Type, long Offset, long Size, long CompressedSize);

internal static class Managed
{
    public static readonly IReadOnlySet<string> OutboundHttpTypes = new HashSet<string>
    {
        "System.Net.Http.HttpClient", "System.Net.Http.HttpMessageInvoker", "System.Net.Http.SocketsHttpHandler",
        "System.Net.Http.HttpClientHandler", "System.Net.WebClient", "System.Net.WebRequest", "System.Net.HttpWebRequest",
        "System.Net.WebSockets.ClientWebSocket",
    };

    public static readonly IReadOnlySet<string> SocketTypes = new HashSet<string>
    {
        "System.Net.Sockets.Socket", "System.Net.Sockets.TcpListener", "System.Net.Sockets.TcpClient", "System.Net.Sockets.UdpClient",
    };

    /// <summary>Process members that only touch the own process or start a shell open of a file/link.</summary>
    public static readonly IReadOnlySet<string> AllowedProcessMembers = new HashSet<string>
    {
        "Start", "GetCurrentProcess", "Dispose", "get_PrivateMemorySize64", "get_WorkingSet64", "get_Threads", "get_Id", "get_TotalProcessorTime",
    };

    public sealed record Result(string Name, List<(string Module, string Entry)> PInvokes, HashSet<string> TypeReferences, HashSet<string> ProcessMembers);

    public static Result Scan(byte[] assembly)
    {
        using var pe = new PEReader(new MemoryStream(assembly));
        var md = pe.GetMetadataReader();
        var name = md.GetString(md.GetAssemblyDefinition().Name);
        var imports = new List<(string, string)>();
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0)
            {
                continue;
            }

            var import = method.GetImport();
            var module = import.Module.IsNil ? "?" : md.GetString(md.GetModuleReference(import.Module).Name);
            var entry = import.Name.IsNil ? md.GetString(method.Name) : md.GetString(import.Name);
            imports.Add((module, entry));
        }

        var types = new HashSet<string>();
        foreach (var handle in md.TypeReferences)
        {
            var type = md.GetTypeReference(handle);
            types.Add($"{md.GetString(type.Namespace)}.{md.GetString(type.Name)}");
        }

        var processMembers = new HashSet<string>();
        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference)
            {
                var parent = md.GetTypeReference((TypeReferenceHandle)member.Parent);
                if (md.GetString(parent.Namespace) == "System.Diagnostics" && md.GetString(parent.Name) == "Process")
                {
                    processMembers.Add(md.GetString(member.Name));
                }
            }
        }

        return new Result(name, imports, types, processMembers);
    }
}

internal static class Native
{
    /// <summary>Imported functions (normal and delay-loaded) of a PE image; empty when it is not one.</summary>
    public static List<(string Dll, string Function)> Imports(byte[] image)
    {
        var result = new List<(string, string)>();
        try
        {
            using var pe = new PEReader(new MemoryStream(image));
            var headers = pe.PEHeaders;
            if (headers.PEHeader is not { } header)
            {
                return result;
            }

            var is64 = header.Magic == PEMagic.PE32Plus;
            int? Offset(int rva)
            {
                foreach (var section in headers.SectionHeaders)
                {
                    if (rva >= section.VirtualAddress && rva < section.VirtualAddress + Math.Max(section.VirtualSize, section.SizeOfRawData))
                    {
                        return rva - section.VirtualAddress + section.PointerToRawData;
                    }
                }

                return null;
            }

            string Ascii(int rva)
            {
                var at = Offset(rva) ?? -1;
                if (at < 0)
                {
                    return "?";
                }

                var end = Array.IndexOf(image, (byte)0, at);
                return Encoding.ASCII.GetString(image, at, end - at);
            }

            void Thunks(string dll, int thunkRva)
            {
                var at = Offset(thunkRva);
                if (at is null)
                {
                    return;
                }

                for (var i = at.Value; ; i += is64 ? 8 : 4)
                {
                    var thunk = is64 ? BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(i)) : BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(i));
                    if (thunk == 0)
                    {
                        break;
                    }

                    var byOrdinal = is64 ? (thunk & 0x8000000000000000) != 0 : (thunk & 0x80000000) != 0;
                    result.Add((dll, byOrdinal ? $"#{thunk & 0xFFFF}" : Ascii((int)(thunk & 0x7FFFFFFF) + 2)));
                }
            }

            var imports = header.ImportTableDirectory;
            if (imports.RelativeVirtualAddress != 0 && Offset(imports.RelativeVirtualAddress) is { } start)
            {
                for (var d = start; ; d += 20)
                {
                    var lookup = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(d));
                    var nameRva = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(d + 12));
                    var firstThunk = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(d + 16));
                    if (nameRva == 0)
                    {
                        break;
                    }

                    Thunks(Ascii(nameRva), lookup != 0 ? lookup : firstThunk);
                }
            }

            var delay = header.DelayImportTableDirectory;
            if (delay.RelativeVirtualAddress != 0 && Offset(delay.RelativeVirtualAddress) is { } delayStart)
            {
                for (var d = delayStart; ; d += 32)
                {
                    var nameRva = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(d + 4));
                    var names = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(d + 16));
                    if (nameRva == 0)
                    {
                        break;
                    }

                    Thunks(Ascii(nameRva), names);
                }
            }
        }
        catch (BadImageFormatException)
        {
        }

        return result;
    }
}
