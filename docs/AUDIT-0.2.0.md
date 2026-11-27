# Watchtower release audit

- File: `Watchtower.exe`, 150.9 MB, SHA-256 `002DF87302860619EA627065EB835ED38A4D24067D1D26DF75AEF5C0C6EA5DA5`
- Audited: 2026-11-27 14:56 +02:00, against `eng/PInvokeAllowlist.txt` (23 entries) and the hard denylist in `NativeApiRules`
- Bundle format 6.0: 254 embedded files (248 assemblies, 4 native libraries)

## Watchtower's own code

- Assemblies: Watchtower, Watchtower.Audio, Watchtower.Core, Watchtower.Draft.Data, Watchtower.Draft.Scoring, Watchtower.Draft.Vision, Watchtower.Gsi, Watchtower.Interop, Watchtower.Timers
- Native calls (23), all in `Watchtower.Interop`: `gdi32!BitBlt`, `gdi32!CreateCompatibleDC`, `gdi32!CreateDIBSection`, `gdi32!DeleteDC`, `gdi32!DeleteObject`, `gdi32!SelectObject`, `user32!ClientToScreen`, `user32!FindWindowW`, `user32!GetClientRect`, `user32!GetDC`, `user32!GetForegroundWindow`, `user32!GetWindowDisplayAffinity`, `user32!GetWindowLongPtrW`, `user32!GetWindowRect`, `user32!GetWindowThreadProcessId`, `user32!IsIconic`, `user32!IsWindow`, `user32!RegisterHotKey`, `user32!ReleaseDC`, `user32!SetWindowDisplayAffinity`, `user32!SetWindowLongPtrW`, `user32!SetWindowPos`, `user32!UnregisterHotKey`
- PASS: Every native call is on the allowlist
- PASS: No native call is on the hard denylist (process memory, injection, hooks, input, process enumeration, packet capture, window capture)
- PASS: Outbound HTTP only in Watchtower.Draft.Data (found: Watchtower.Draft.Data)
- PASS: Sockets only in Watchtower.Gsi, the loopback GSI listener (found: Watchtower.Gsi)
- PASS: System.Diagnostics.Process is used only for its own process and to open files/links: get_PrivateMemorySize64, get_Threads, GetCurrentProcess, Start
- So Watchtower cannot obtain a handle to `dota2.exe`: it never calls OpenProcess / NtOpenProcess / DuplicateHandle (denylisted, and absent above) or the Process APIs that open other processes (GetProcessesByName, GetProcessById, Handle, MainModule, Modules).

## Native code in the exe (Microsoft .NET runtime and WPF)

In a self-contained single-file exe, the host *is* the .NET runtime (statically linked), so its imports are the runtime's. Microsoft's native libraries import some functions that are on Watchtower's denylist for their own process (pausing the app's own threads for garbage collection, loading their own DLLs). They are listed with the reason; an import that is not explained fails the audit.

| Native code | Imports | Denylisted imports, and why the runtime has them |
|---|---|---|
| `Watchtower.exe (runtime host)` | 447 | `DuplicateHandle`: copies handles of the app's own threads and events; `GetProcAddress`: finds functions in the DLLs it loaded; `GetThreadContext`: the garbage collector and debugger support pause and inspect the app's own threads; `LoadLibraryA`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryExA`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryExW`: the runtime and WPF load their own components and Windows DLLs; `QueueUserAPC`: wakes the app's own threads (Thread.Interrupt, async I/O); `SetThreadContext`: the garbage collector and debugger support pause and inspect the app's own threads; `SuspendThread`: the garbage collector and debugger support pause and inspect the app's own threads |
| `D3DCompiler_47_cor3.dll` | 131 | `DeviceIoControl`: Direct3D shader compiler; never loaded, since Watchtower renders on the CPU (software rendering); `GetProcAddress`: finds functions in the DLLs it loaded; `LoadLibraryExW`: the runtime and WPF load their own components and Windows DLLs |
| `PresentationNative_cor3.dll` | 95 | `GetProcAddress`: finds functions in the DLLs it loaded; `LoadLibraryExW`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryW`: the runtime and WPF load their own components and Windows DLLs; `NtQuerySystemInformation`: reads system information such as processor count (no process memory) |
| `vcruntime140_cor3.dll` | 47 | `GetProcAddress`: finds functions in the DLLs it loaded; `LoadLibraryExW`: the runtime and WPF load their own components and Windows DLLs |
| `wpfgfx_cor3.dll` | 227 | `GetProcAddress`: finds functions in the DLLs it loaded; `GetWindowDC`: WPF draws the app's own windows; `LoadLibraryA`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryExA`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryExW`: the runtime and WPF load their own components and Windows DLLs; `LoadLibraryW`: the runtime and WPF load their own components and Windows DLLs; `NtQuerySystemInformation`: reads system information such as processor count (no process memory); `PostMessageW`: WPF posts messages between the app's own threads and windows |

- PASS: Every denylisted import in Microsoft's native code is explained
- PASS: WPF's pen/touch component (PenImc_cor3.dll, the only runtime part that can set a window hook) is not shipped; stylus support is switched off

## Dependencies outside the exe (clean Windows 11)

- Runtime: self-contained (.NET and WPF are inside the exe)
- DLLs the native code loads: `ADVAPI32.dll` (Windows), `api-ms-win-core-winrt-l1-1-0.dll` (Windows API set), `api-ms-win-crt-convert-l1-1-0.dll` (Windows API set), `api-ms-win-crt-environment-l1-1-0.dll` (Windows API set), `api-ms-win-crt-filesystem-l1-1-0.dll` (Windows API set), `api-ms-win-crt-heap-l1-1-0.dll` (Windows API set), `api-ms-win-crt-locale-l1-1-0.dll` (Windows API set), `api-ms-win-crt-math-l1-1-0.dll` (Windows API set), `api-ms-win-crt-runtime-l1-1-0.dll` (Windows API set), `api-ms-win-crt-stdio-l1-1-0.dll` (Windows API set), `api-ms-win-crt-string-l1-1-0.dll` (Windows API set), `api-ms-win-crt-time-l1-1-0.dll` (Windows API set), `api-ms-win-crt-utility-l1-1-0.dll` (Windows API set), `D3DCompiler_47_cor3.dll` (inside the exe), `GDI32.dll` (Windows), `KERNEL32.dll` (Windows), `ntdll.dll` (Windows), `ole32.dll` (Windows), `OLEAUT32.dll` (Windows), `RPCRT4.dll` (Windows), `SHELL32.dll` (Windows), `USER32.dll` (Windows), `VERSION.dll` (Windows), `WindowsCodecs.dll` (Windows), `WINMM.dll` (Windows)
- PASS: The .NET runtime and WPF are inside the exe; no .NET install is needed
- PASS: Every DLL the native code loads is part of Windows or inside the exe (no Visual C++ redistributable)

## Result: PASS
