using System;
using System.Collections.Generic;

namespace Watchtower.FairPlay;

/// <summary>
/// Pure string rules shared by the WT analyzer and the guardrail tests (linked as source into both),
/// so compile-time and binary-level checks can never disagree.
/// </summary>
internal static class NativeApiRules
{
    /// <summary>The only assembly allowed to declare P/Invoke methods.</summary>
    public const string InteropAssemblyName = "Watchtower.Interop";

    public const string AllowlistFileName = "PInvokeAllowlist.txt";

    /// <summary>
    /// Entry points that are never allowed, whatever the allowlist says. Matched case-insensitively,
    /// ignoring the module and an ANSI/Unicode (A/W) suffix, so a renamed module cannot bypass them.
    /// </summary>
    private static readonly Dictionary<string, string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        // Process memory access (what Valve's 2023 honeypot caught).
        ["OpenProcess"] = "opens another process",
        ["NtOpenProcess"] = "opens another process",
        ["DuplicateHandle"] = "can copy a handle into or out of another process",
        ["NtDuplicateObject"] = "can copy a handle into or out of another process",
        ["ReadProcessMemory"] = "reads another process's memory",
        ["NtReadVirtualMemory"] = "reads another process's memory",
        ["ZwReadVirtualMemory"] = "reads another process's memory",
        ["WriteProcessMemory"] = "writes another process's memory",
        ["NtWriteVirtualMemory"] = "writes another process's memory",
        ["ZwWriteVirtualMemory"] = "writes another process's memory",
        ["VirtualAllocEx"] = "allocates memory in another process",
        ["VirtualAlloc2"] = "can allocate memory in another process",
        ["VirtualFreeEx"] = "manipulates another process's memory",
        ["VirtualProtectEx"] = "manipulates another process's memory",
        ["VirtualQueryEx"] = "inspects another process's memory",
        ["MiniDumpWriteDump"] = "dumps process memory",
        ["DebugActiveProcess"] = "attaches a debugger to another process",
        // Code injection / remote threads.
        ["CreateRemoteThread"] = "code injection",
        ["CreateRemoteThreadEx"] = "code injection",
        ["NtCreateThreadEx"] = "code injection",
        ["RtlCreateUserThread"] = "code injection",
        ["QueueUserAPC"] = "code injection",
        ["NtQueueApcThread"] = "code injection",
        ["OpenThread"] = "manipulates foreign threads",
        ["SuspendThread"] = "manipulates foreign threads",
        ["SetThreadContext"] = "manipulates foreign threads",
        ["GetThreadContext"] = "inspects foreign threads",
        // Hooks (in-context hooks inject DLLs into other processes).
        ["SetWindowsHookEx"] = "installs a hook that can inject into or intercept the game",
        ["SetWinEventHook"] = "in-context event hooks inject DLLs; Watchtower polls instead",
        // Input automation / focus stealing.
        ["SendInput"] = "input automation",
        ["keybd_event"] = "input automation",
        ["mouse_event"] = "input automation",
        ["BlockInput"] = "input interference",
        ["PostMessage"] = "can send synthetic input to the game window",
        ["SendMessage"] = "can send synthetic input to the game window",
        ["SendMessageTimeout"] = "can send synthetic input to the game window",
        ["SendNotifyMessage"] = "can send synthetic input to the game window",
        ["PostThreadMessage"] = "can send synthetic input to the game",
        ["AttachThreadInput"] = "input/focus manipulation",
        ["SetForegroundWindow"] = "overlays must never steal focus",
        ["PrintWindow"] = "makes the target window's process draw itself (WM_PRINT); draft capture copies the desktop instead",
        ["GetWindowDC"] = "opens another window's device context; draft capture copies the desktop instead",
        ["GetDCEx"] = "can open another window's device context; draft capture copies the desktop instead",
        // Process / module enumeration.
        ["CreateToolhelp32Snapshot"] = "process enumeration",
        ["Process32First"] = "process enumeration",
        ["Process32Next"] = "process enumeration",
        ["Module32First"] = "module enumeration",
        ["Module32Next"] = "module enumeration",
        ["EnumProcesses"] = "process enumeration",
        ["K32EnumProcesses"] = "process enumeration",
        ["EnumProcessModules"] = "module enumeration of another process",
        ["EnumProcessModulesEx"] = "module enumeration of another process",
        ["K32EnumProcessModules"] = "module enumeration of another process",
        ["K32EnumProcessModulesEx"] = "module enumeration of another process",
        ["NtQuerySystemInformation"] = "system-wide process inspection",
        // Dynamic native loading (would bypass this allowlist).
        ["LoadLibrary"] = "dynamic native loading bypasses the allowlist",
        ["LoadLibraryEx"] = "dynamic native loading bypasses the allowlist",
        ["LdrLoadDll"] = "dynamic native loading bypasses the allowlist",
        ["GetProcAddress"] = "dynamic native loading bypasses the allowlist",
        // Drivers and packet capture.
        ["DeviceIoControl"] = "talks to drivers; Watchtower uses no drivers",
        ["WSAIoctl"] = "SIO_RCVALL packet capture",
        ["pcap_open"] = "packet capture",
        ["pcap_open_live"] = "packet capture",
        ["pcap_findalldevs"] = "packet capture",
        ["pcap_findalldevs_ex"] = "packet capture",
        ["WinDivertOpen"] = "packet capture/injection",
    };

    /// <summary>Returns the reason an entry point is permanently forbidden, or null if it is not.</summary>
    public static string? GetForbiddenReason(string entryPoint)
    {
        if (string.IsNullOrEmpty(entryPoint))
        {
            return null;
        }

        if (Forbidden.TryGetValue(entryPoint, out var reason))
        {
            return reason;
        }

        var last = char.ToUpperInvariant(entryPoint[entryPoint.Length - 1]);
        if (entryPoint.Length > 1 && (last == 'A' || last == 'W') &&
            Forbidden.TryGetValue(entryPoint.Substring(0, entryPoint.Length - 1), out reason))
        {
            return reason;
        }

        return null;
    }

    /// <summary>Normalizes a DLL name: lower-case, no directory, no ".dll" suffix.</summary>
    public static string NormalizeModule(string module)
    {
        var name = module.Trim();
        var slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0)
        {
            name = name.Substring(slash + 1);
        }

        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring(0, name.Length - 4);
        }

        return name.ToLowerInvariant();
    }

    public static string Key(string module, string entryPoint) => NormalizeModule(module) + "!" + entryPoint;

    /// <summary>Parses the allowlist text into a set of normalized <c>module!EntryPoint</c> keys.</summary>
    public static HashSet<string> ParseAllowlist(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine;
            var hash = line.IndexOf('#');
            if (hash >= 0)
            {
                line = line.Substring(0, hash);
            }

            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var bang = line.IndexOf('!');
            if (bang <= 0 || bang == line.Length - 1)
            {
                continue;
            }

            set.Add(Key(line.Substring(0, bang), line.Substring(bang + 1).Trim()));
        }

        return set;
    }
}
