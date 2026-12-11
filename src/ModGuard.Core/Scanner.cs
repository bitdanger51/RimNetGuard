using System.Text;
using System.IO.Compression;
using System.IO;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace ModGuard;

public sealed class Finding
{
    public string Rule { get; set; }    // network, process, url, workshop, memload, dyncode, com, wmi, powershell, inject, persistence, script, native, obfuscation, gamecopy, unparsable
    public string Detail { get; set; }
}

public sealed class FileScan
{
    public string Sha { get; set; }
    public string Kind { get; set; }     // managed, reference, native, mixed, unparsable
    public string AssemblyName { get; set; }
    public bool KnownLibrary { get; set; }
    public List<Finding> Findings { get; set; } = new();
}

public static class Scanner
{
    public const int MaxFileSize = 256 << 20;
    // Reported, but do not by themselves make a mod "would be disabled".
    public static readonly HashSet<string> InfoRules = new() { "libcopy", "harmony", "dyncode-info", "url-info", "text-info", "blob-info", "git-info", "loader-info", "calli-info", "inactive-info" };
    static readonly HashSet<string> NetTypes = new(StringComparer.Ordinal)
    {
        "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.FtpWebRequest", "System.Net.WebClient", "System.Net.HttpListener",
        "System.Net.Dns", "System.Net.ServicePointManager", "System.Net.WebProxy", "UnityEngine.WWW", "UnityEngine.WWWForm",
    };
    public const int RulesVersion = 7; // bump whenever rules change: cached results are keyed by version
    static readonly Dictionary<ushort, OperandType> Ops = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<OpCode>().ToDictionary(o => (ushort)o.Value, o => o.OperandType);

    static readonly HashSet<string> ObfuscatorMarkers = new(StringComparer.Ordinal)
    {
        "ConfusedByAttribute", "DotfuscatorAttribute", "PoweredByAttribute", "ObfuscatedByGoliath", "YanoAttribute",
        "BabelObfuscatorAttribute", "BabelAttribute", "NETGuard", "ObfuscatedByAgileDotNetAttribute", "SecureTeam.Attributes.ObfuscatedByCliSecureAttribute",
        "ZYXDNGuarder", "DotNetPatcherObfuscatorAttribute", "CryptoObfuscator.ProtectedWithCryptoObfuscatorAttribute", "Xenocode.Client.Attributes.AssemblyAttributes.ProcessedByXenocode",
        "EMyPID_8234_", "__", "SuppressIldasmAttribute",
    };
    static readonly string[] NetDlls = { "winhttp", "wininet", "urlmon", "ws2_32", "dnsapi", "iphlpapi", "mswsock" };
    static readonly HashSet<string> InjectApis = new(StringComparer.OrdinalIgnoreCase)
    {
        "OpenProcess", "WriteProcessMemory", "ReadProcessMemory", "VirtualAllocEx", "CreateRemoteThread", "CreateRemoteThreadEx", "QueueUserAPC",
        "NtCreateThreadEx", "SetWindowsHookEx", "SetWindowsHookExA", "SetWindowsHookExW", "SendInput", "keybd_event", "mouse_event",
        "CreateProcess", "CreateProcessA", "CreateProcessW", "WinExec", "ShellExecute", "ShellExecuteA", "ShellExecuteW", "ShellExecuteEx", "ShellExecuteExW",
        "URLDownloadToFile", "URLDownloadToFileA", "URLDownloadToFileW",
    };
    static readonly HashSet<string> SystemDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "kernel32", "user32", "gdi32", "advapi32", "ntdll", "ole32", "oleaut32", "shell32", "shlwapi", "comdlg32", "msvcrt", "ucrtbase", "dwmapi",
        "uxtheme", "winmm", "version", "psapi", "dbghelp", "setupapi", "imm32", "bcrypt", "crypt32", "libc", "__internal", "steam_api64", "steam_api",
        // Linux and macOS system libraries (code paths for other platforms)
        "libc.so", "libdl", "libdl.so", "libpthread", "libm", "libsystem", "libsystem.b", "libsystem_kernel", "libobjc",
    };
    static readonly Regex ScriptRx = new(@"(?i)\b(powershell(\.exe)?|pwsh|iex|invoke-expression|invoke-restmethod|invoke-webrequest|downloadstring|downloadfile|-encodedcommand|-enc\s|frombase64string|wscript|cscript|mshta|certutil|bitsadmin|rundll32|regsvr32|cmd(\.exe)?\s*/c|schtasks|wmic)\b");
    static readonly Regex ComRx = new(@"(?i)\b(Schedule\.Service|Shell\.Application|ShellWindows|WScript\.Shell|Win32_Process|MSXML2\.XMLHTTP|WinHttp\.WinHttpRequest|ADODB\.Stream)\b");
    static readonly Regex PersistRx = new(@"(?i)(CurrentVersion\\Run(Once)?\b|\\Start Menu\\Programs\\Startup|Software\\Classes\\(CLSID|ms-settings|exefile|\.)|Image File Execution Options)");
    static readonly Regex SysDirRx = new(@"(?i)(\\windows\\(system32|syswow64)\b|%(windir|systemroot)%|\bsystem32\\)");
    static readonly Regex Base64Rx = new(@"[A-Za-z0-9+/\r\n]{256,}={0,2}");
    static readonly Regex ExeUrlRx = new(@"(?i)\bhttps?://\S+\.(exe|dll|scr|bat|cmd|ps1|vbs|js|hta|msi)\b");

    public static FileScan Scan(byte[] data, string sha, ISet<string> gameAssemblyNames)
    {
        var r = new FileScan { Sha = sha };
        void Add(string rule, string detail) { if (!r.Findings.Any(f => f.Rule == rule && f.Detail == detail)) r.Findings.Add(new Finding { Rule = rule, Detail = detail }); }
        // calli is how C# function pointers run (fast, harmless); it is only dangerous with pointers into native code.
        bool calli = false, nativePtr = false;
        Action<string, string> callAdd = (rule, detail) => { if (rule == "#ptr") nativePtr = true; else Add(rule, detail); };
        try
        {
            if (FindProgram(data, 0x80, stub: false) is { } hidden) Add("payload", hidden);
            using var pe = new PEReader(ImmutableArray.Create(data));
            if (!pe.HasMetadata) { r.Kind = "native"; Add("native", "自带原生程序文件"); return r; }
            var cor = pe.PEHeaders.CorHeader;
            var md = pe.GetMetadataReader();
            if ((cor.Flags & CorFlags.ILOnly) == 0) { r.Kind = "mixed"; Add("native", "混合模式程序集（含原生代码）"); }
            else r.Kind = "managed";
            if (!md.IsAssembly) { Add("unparsable", "不是程序集的模块"); return r; }
            string self = md.GetString(md.GetAssemblyDefinition().Name);
            r.AssemblyName = self;
            foreach (var h in md.GetAssemblyDefinition().GetCustomAttributes())
                if (AttrType(md, h) == "System.Runtime.CompilerServices.ReferenceAssemblyAttribute") { r.Kind = "reference"; return r; }
            r.KnownLibrary = self == "0Harmony";

            // obfuscation markers: custom attribute types and type names
            int names = 0, weird = 0;
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                var tn = md.GetString(td.Name);
                if (ObfuscatorMarkers.Contains(tn) && tn != "__") Add("obfuscation", "混淆器标记类型 " + tn);
                names++; if (Weird(tn)) weird++;
                foreach (var mh in td.GetMethods()) { names++; if (Weird(md.GetString(md.GetMethodDefinition(mh).Name))) weird++; }
            }
            foreach (var ch in md.CustomAttributes)
            {
                var t = AttrType(md, ch); if (t == null) continue;
                var shortName = t.Substring(t.LastIndexOf('.') + 1);
                if (ObfuscatorMarkers.Contains(t) || ObfuscatorMarkers.Contains(shortName)) Add("obfuscation", "混淆器标记 " + shortName);
            }
            if (names > 50 && weird * 100 / names >= 30) Add("obfuscation", $"大量乱码名字（{weird}/{names}）");

            // type references by namespace
            foreach (var trh in md.TypeReferences)
            {
                var tr = md.GetTypeReference(trh);
                var ns = md.GetString(tr.Namespace); var name = md.GetString(tr.Name);
                if (NetTypes.Contains(ns + "." + name) || ns.StartsWith("System.Net.Http", StringComparison.Ordinal) || ns.StartsWith("System.Net.Sockets", StringComparison.Ordinal)
                    || ns.StartsWith("System.Net.WebSockets", StringComparison.Ordinal) || ns.StartsWith("System.Net.Mail", StringComparison.Ordinal) || ns == "System.Net.NetworkInformation"
                    || (ns == "UnityEngine.Networking" && (name.StartsWith("UnityWebRequest", StringComparison.Ordinal) || name.EndsWith("Handler", StringComparison.Ordinal) || name.StartsWith("Upload") || name.StartsWith("Download"))))
                    Add("network", ns + "." + name);
                else if (ns.StartsWith("System.Management.Automation", StringComparison.Ordinal)) Add("powershell", ns + "." + name);
                else if (ns.StartsWith("System.Management", StringComparison.Ordinal)) Add("wmi", ns + "." + name);
                else if (ns.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)) Add("dyncode", "运行时编译 " + ns + "." + name);
                else if (ns == "System.Runtime.Loader" && name == "AssemblyLoadContext") Add("loader-info", "AssemblyLoadContext（加载程序文件）");
                else if (ns == "System.Reflection.Emit" && name is "DynamicMethod" or "AssemblyBuilder" or "TypeBuilder") Add("dyncode-info", "运行时生成代码 " + name);
                else if (ns == "System.Runtime.InteropServices" && name == "NativeLibrary") { Add("loader-info", "NativeLibrary（加载原生库）"); nativePtr = true; }
            }
            foreach (var arh in md.AssemblyReferences)
            {
                var an = md.GetString(md.GetAssemblyReference(arh).Name);
                if (an == "System.Management.Automation") Add("powershell", "引用 PowerShell 引擎");
                if (an.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)) Add("dyncode", "引用编译器 " + an);
            }

            // P/Invoke
            foreach (var mh in md.MethodDefinitions)
            {
                var def = md.GetMethodDefinition(mh);
                var imp = def.GetImport();
                if (imp.Module.IsNil) continue;
                var dll = Path.GetFileNameWithoutExtension(md.GetString(md.GetModuleReference(imp.Module).Name)).ToLowerInvariant();
                var fn = imp.Name.IsNil ? md.GetString(def.Name) : md.GetString(imp.Name);
                if (NetDlls.Contains(dll)) Add("network", $"{dll}!{fn}");
                else if (InjectApis.Contains(fn)) Add(fn.StartsWith("URLDownload") ? "network" : fn.Contains("Execute") || fn.StartsWith("CreateProcess") || fn == "WinExec" ? "process" : fn == "CoCreateInstance" ? "com" : "inject", $"{dll}!{fn}");
                else if (fn is "VirtualProtect" or "VirtualAlloc") Add("dyncode", $"{dll}!{fn}");
                else if (fn.StartsWith("LoadLibrary", StringComparison.Ordinal) || fn.StartsWith("SetDllDirectory", StringComparison.Ordinal) || fn == "AddDllDirectory")
                    Add("loader-info", $"{dll}!{fn}");
                else if (fn == "GetProcAddress") nativePtr = true;
                else if (!SystemDlls.Contains(dll) && !dll.StartsWith("api-ms-", StringComparison.Ordinal)) Add("native", "调用自带原生库 " + dll);
            }

            // IL: calls and calli
            foreach (var mh in md.MethodDefinitions)
            {
                var def = md.GetMethodDefinition(mh);
                if (def.RelativeVirtualAddress == 0) continue;
                BlobReader il;
                try { il = pe.GetMethodBody(def.RelativeVirtualAddress).GetILReader(); }
                catch { Add("unparsable", "方法体无法解析"); continue; }
                string prevStr = null;
                int? prevInt = null, prevInt2 = null;
                while (il.RemainingBytes > 0)
                {
                    string curStr = null;
                    ushort op = il.ReadByte();
                    if (op == 0xFE) { if (il.RemainingBytes == 0) break; op = (ushort)(0xFE00 | il.ReadByte()); }
                    int? curInt = op >= 0x16 && op <= 0x1E ? op - 0x16 : null;
                    if (!Ops.TryGetValue(op, out var ot)) { Add("unparsable", "无效指令"); break; }
                    if (op == 0x29) calli = true;
                    switch (ot)
                    {
                        case OperandType.InlineNone: break;
                        case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineVar: il.ReadByte(); break;
                        case OperandType.ShortInlineI: var i8 = il.ReadSByte(); if (op == 0x1F) curInt = i8; break;
                        case OperandType.InlineI: var i32 = il.ReadInt32(); if (op == 0x20) curInt = i32; break;
                        case OperandType.InlineVar: il.ReadInt16(); break;
                        case OperandType.InlineI8: case OperandType.InlineR: il.ReadInt64(); break;
                        case OperandType.InlineSwitch: int k = il.ReadInt32(); il.Offset += 4 * k; break;
                        case OperandType.InlineString:
                            curStr = md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF));
                            break;
                        case OperandType.InlineMethod:
                            int tok = il.ReadInt32();
                            CheckCall(md, tok, callAdd, prevStr, prevInt, prevInt2);
                            break;
                        default: il.ReadInt32(); break;
                    }
                    prevStr = curStr;
                    prevInt2 = prevInt; prevInt = curInt;
                }
            }

            // user strings
            var us = new System.Text.StringBuilder();
            var ush = MetadataTokens.UserStringHandle(1);
            while (!ush.IsNil)
            {
                var s = md.GetUserString(ush);
                CheckString(s, Add);
                ush = md.GetNextHandle(ush);
            }

            if (cor.ResourcesDirectory.Size > 0 && pe.PEHeaders.TryGetDirectoryOffset(cor.ResourcesDirectory, out int resStart))
                foreach (var rh in md.ManifestResources)
                {
                    var mr = md.GetManifestResource(rh);
                    if (!mr.Implementation.IsNil) continue;
                    long off = resStart + mr.Offset;
                    if (off + 4 > data.Length) continue;
                    int len = BitConverter.ToInt32(data, (int)off);
                    if (len <= 0 || off + 4 + len > data.Length) continue;
                    CheckBlob(data.AsSpan((int)off + 4, len).ToArray(), Add, "嵌入资源 " + md.GetString(mr.Name) + "：");
                }
        }
        catch (Exception e)
        {
            r.Kind = "unparsable";
            Add("unparsable", "无法解析：" + e.GetType().Name);
        }
        if (calli)
            r.Findings.Add(nativePtr || r.Findings.Any(f => f.Rule is "native" or "dyncode")
                ? new Finding { Rule = "dyncode", Detail = "calli（通过原生函数指针调用）" }
                : new Finding { Rule = "calli-info", Detail = "calli（C# 函数指针，常用来提速）" });
        bool net = r.Findings.Any(f => f.Rule == "network"), load = r.Findings.Any(f => f.Rule == "memload");
        if ((net || load) && r.Findings.Any(f => f.Rule == "dyncode-info"))
            r.Findings.Add(new Finding { Rule = "dyncode", Detail = net ? "既能联网又能运行时生成代码" : "既能从内存加载程序又能运行时生成代码" });
        return r;
    }

    public static void CheckString(string s, Action<string, string> add, bool loose = false)
    {
        if (s.Length < 3) return;
        var m = ScriptRx.Match(s); if (m.Success) add("script", "字符串含 " + m.Value);
        m = ComRx.Match(s); if (m.Success) add("com", "字符串含 " + m.Value);
        m = PersistRx.Match(s); if (m.Success) add("persistence", "字符串含 " + m.Value);
        m = ExeUrlRx.Match(s); if (m.Success) add("network", "下载程序的链接 " + m.Value);
        m = SysDirRx.Match(s); if (m.Success) add("sysdir", "字符串含 " + m.Value);
        if (s.Length >= 256)
            foreach (Match b in Base64Rx.Matches(s))
            {
                var buf = new byte[b.Length * 3 / 4 + 3];
                if (Convert.TryFromBase64String(b.Value, buf, out int n)) CheckBlob(buf[..n], add, "base64 文本：", loose);
            }
    }

    static readonly byte[] DosStub = Encoding.ASCII.GetBytes("This program cannot be run in DOS mode");

    // A Windows program inside other data, also when every byte was XORed with one key.
    public static string FindProgram(ReadOnlySpan<byte> d, int from, bool stub = true)
    {
        for (int j = Math.Max(from, 0); j + 64 <= d.Length; j++)
        {
            int x = d[j] ^ d[j + 1];
            if (x == ('M' ^ 'Z'))
            {
                byte k = (byte)(d[j] ^ 'M');
                if ((d[j + 1] ^ k) == 'Z')
                {
                    long lf = (uint)(d[j + 0x3C] ^ k) | (long)(uint)(d[j + 0x3D] ^ k) << 8 |
                        (long)(uint)(d[j + 0x3E] ^ k) << 16 | (long)(uint)(d[j + 0x3F] ^ k) << 24;
                    if (lf >= 0x40 && lf < 0x1000 && j + lf + 4 <= d.Length && (d[j + (int)lf] ^ k) == 'P' && (d[j + (int)lf + 1] ^ k) == 'E'
                        && (d[j + (int)lf + 2] ^ k) == 0 && (d[j + (int)lf + 3] ^ k) == 0)
                        return k == 0 ? "藏着一个程序文件" : "藏着一个加密过的程序文件";
                }
            }
            if (stub && x == (DosStub[0] ^ DosStub[1]))
            {
                byte k = (byte)(d[j] ^ DosStub[0]);
                int i = 1; while (i < DosStub.Length && (d[j + i] ^ k) == DosStub[i]) i++;
                if (i == DosStub.Length) return k == 0 ? "藏着一个程序文件" : "藏着一个加密过的程序文件";
            }
        }
        return null;
    }

    public static void CheckBlob(byte[] b, Action<string, string> add, string where, bool loose = false)
    {
        if (FindProgram(b, 0) is { } p) { add("payload", where + p); return; }
        if (Inflate(b) is { } z && FindProgram(z, 0) is { } q) { add("payload", where + "压缩过的数据里" + q); return; }
        if (b.Length >= 16 << 10 && !KnownFormat(b) && !Compressed(b) && Entropy(b) >= 7.5) add(loose ? "blob-info" : "blob", where + $"一大段看不出格式的数据（{b.Length / 1024} KB）");
    }

    // gzip, zlib (git objects) and zstd streams: high entropy by nature; gzip/zlib are still unpacked above to look for a program
    static bool Compressed(byte[] b) =>
        b[0] == 0x1F && b[1] == 0x8B || b[0] == 0x78 && (b[0] << 8 | b[1]) % 31 == 0 || b[0] == 0x28 && b[1] == 0xB5 && b[2] == 0x2F && b[3] == 0xFD;

    public static byte[] Inflate(byte[] b)
    {
        if (b.Length < 16) return null;
        try
        {
            var ms = new MemoryStream(b);
            Stream s = b[0] == 0x1F && b[1] == 0x8B ? new GZipStream(ms, CompressionMode.Decompress)
                : b[0] == 0x78 ? new ZLibStream(ms, CompressionMode.Decompress) : new DeflateStream(ms, CompressionMode.Decompress);
            using (s)
            {
                var buf = new byte[1 << 16]; int n = 0, r;
                while (n < buf.Length && (r = s.Read(buf, n, buf.Length - n)) > 0) n += r;
                return n >= 64 ? buf[..n] : null;
            }
        }
        catch { return null; }
    }

    static double Entropy(byte[] b)
    {
        var c = new int[256]; foreach (var x in b) c[x]++;
        double e = 0; foreach (var n in c) if (n > 0) { double q = (double)n / b.Length; e -= q * Math.Log2(q); }
        return e;
    }

    static readonly byte[][] Magics =
    {
        new byte[] { 0x89, 0x50, 0x4E, 0x47 }, new byte[] { 0xFF, 0xD8, 0xFF }, "GIF8"u8.ToArray(), "BM"u8.ToArray(), "DDS "u8.ToArray(), "OggS"u8.ToArray(),
        "RIFF"u8.ToArray(), "ID3"u8.ToArray(), "fLaC"u8.ToArray(), "UnityFS"u8.ToArray(), "UnityWeb"u8.ToArray(), "UnityRaw"u8.ToArray(),
        new byte[] { 0x50, 0x4B, 0x03, 0x04 }, new byte[] { 0x37, 0x7A, 0xBC, 0xAF }, "Rar!"u8.ToArray(), "8BPS"u8.ToArray(), new byte[] { 0, 1, 0, 0 },
        "OTTO"u8.ToArray(), "wOFF"u8.ToArray(), "wOF2"u8.ToArray(), "Microsoft C/C++"u8.ToArray(), new byte[] { 0xCE, 0xCA, 0xEF, 0xBE }, new byte[] { 0xFF, 0xFB },
        new byte[] { 0xFF, 0xF3 }, new byte[] { 0xAB, 0x4B, 0x54, 0x58 }, "BSJB"u8.ToArray(), "%PDF"u8.ToArray(), "PDN3"u8.ToArray(), "mdipack"u8.ToArray(), "CSFCHUNK"u8.ToArray(), new byte[] { 0x1A, 0x45, 0xDF, 0xA3 },
    };
    public static bool KnownFormat(ReadOnlySpan<byte> head)
    {
        foreach (var m in Magics) if (head.StartsWith(m)) return true;
        return head.Length > 8 && head[4..8].SequenceEqual("ftyp"u8);
    }

    static readonly Regex PlainUrl = new(@"^https?://[^\s""'<>|^`]+$", RegexOptions.IgnoreCase);

    // literal: the string pushed by the instruction right before the call, if it was an ldstr
    static void CheckCall(MetadataReader md, int tok, Action<string, string> add, string literal, int? i1, int? i2)
    {
        var (type, name) = MethodName(md, tok);
        if (type == null) return;
        switch (type)
        {
            case "System.Diagnostics.Process" when name == "Start":
            case "System.Diagnostics.ProcessStartInfo" when name == ".ctor":
                add("process", type + "." + name); break;
            case "UnityEngine.Application" when name == "OpenURL":
                if (literal != null && PlainUrl.IsMatch(literal) && !ExeUrlRx.IsMatch(literal)) add("url-info", "打开网页 " + literal);
                else add("url", "Application.OpenURL（参数不是写死的网址）");
                break;
            case "Steamworks.SteamFriends" when name.StartsWith("ActivateGameOverlayToWeb", StringComparison.Ordinal):
                add("url", "SteamFriends." + name); break;
            case "Steamworks.SteamUGC" when name.StartsWith("SetItem", StringComparison.Ordinal) || name is "SubmitItemUpdate" or "CreateItem" or "StartItemUpdate" or "DeleteItem" or "SubscribeItem" or "UnsubscribeItem" or "SetUserItemVote":
                add("workshop", "SteamUGC." + name); break;
            case "System.Reflection.Assembly" when name == "LoadFrom":
                add("loader-info", "Assembly.LoadFrom"); break;
            case "System.Runtime.Loader.AssemblyLoadContext" when name == "LoadFromStream":
                add("memload", "AssemblyLoadContext.LoadFromStream"); break;
            case "System.Runtime.InteropServices.Marshal" when name == "ReadIntPtr":
            case "System.Runtime.InteropServices.NativeLibrary" when name is "GetExport" or "TryGetExport":
                add("#ptr", name); break;
            case "System.Reflection.Assembly" when name is "LoadFile" or "UnsafeLoadFrom":
                add("memload", "Assembly." + name); break;
            case "System.Reflection.Assembly" when name == "Load" && FirstParamIsByteArray(md, tok):
                add("memload", "Assembly.Load(byte[])"); break;
            case "System.Runtime.InteropServices.Marshal" when name is "GetDelegateForFunctionPointer" or "GetFunctionPointerForDelegate":
                add("dyncode", "Marshal." + name); break;
            case "System.Type" when name.StartsWith("GetTypeFromProgID", StringComparison.Ordinal) || name.StartsWith("GetTypeFromCLSID", StringComparison.Ordinal):
                add("com", "Type." + name); break;
            case "Microsoft.Win32.RegistryKey" when name is "SetValue" or "CreateSubKey":
            case "Microsoft.Win32.Registry" when name == "SetValue":
                add("persistence", "写注册表 " + name); break;
            case "System.Environment" when name == "GetFolderPath":
                // SpecialFolder: Startup 7, CommonStartup 24, Windows 36, System 37, SystemX86 41 (i2 covers the overload with an option)
                foreach (var v in new[] { i1, i2 })
                    if (v is 7 or 24) add("persistence", "取开机启动文件夹的位置");
                    else if (v is 36 or 37 or 41) add("sysdir", "取 Windows 系统文件夹的位置");
                break;
        }
    }

    static (string type, string name) MethodName(MetadataReader md, int tok)
    {
        var h = MetadataTokens.EntityHandle(tok);
        switch (h.Kind)
        {
            case HandleKind.MemberReference:
                var r = md.GetMemberReference((MemberReferenceHandle)h);
                return (TypeName(md, r.Parent), md.GetString(r.Name));
            case HandleKind.MethodSpecification:
                return MethodName(md, MetadataTokens.GetToken(md.GetMethodSpecification((MethodSpecificationHandle)h).Method));
            case HandleKind.MethodDefinition:
                var d = md.GetMethodDefinition((MethodDefinitionHandle)h);
                return (TypeName(md, d.GetDeclaringType()), md.GetString(d.Name));
        }
        return (null, null);
    }

    static string TypeName(MetadataReader md, EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeReference:
                var tr = md.GetTypeReference((TypeReferenceHandle)h);
                if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return TypeName(md, (TypeReferenceHandle)tr.ResolutionScope) + "+" + md.GetString(tr.Name);
                var ns = md.GetString(tr.Namespace);
                return ns.Length > 0 ? ns + "." + md.GetString(tr.Name) : md.GetString(tr.Name);
            case HandleKind.TypeDefinition:
                var td = md.GetTypeDefinition((TypeDefinitionHandle)h);
                var ns2 = md.GetString(td.Namespace);
                return ns2.Length > 0 ? ns2 + "." + md.GetString(td.Name) : md.GetString(td.Name);
            case HandleKind.TypeSpecification:
                var b = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
                if (b.ReadByte() == 0x15) { b.ReadByte(); return TypeName(md, b.ReadTypeHandle()); }
                return null;
        }
        return null;
    }

    static string AttrType(MetadataReader md, CustomAttributeHandle h)
    {
        var ca = md.GetCustomAttribute(h);
        return ca.Constructor.Kind switch
        {
            HandleKind.MemberReference => TypeName(md, md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent),
            HandleKind.MethodDefinition => TypeName(md, md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor).GetDeclaringType()),
            _ => null,
        };
    }

    static bool FirstParamIsByteArray(MetadataReader md, int tok)
    {
        var h = MetadataTokens.EntityHandle(tok);
        if (h.Kind != HandleKind.MemberReference) return false;
        var b = md.GetBlobReader(md.GetMemberReference((MemberReferenceHandle)h).Signature);
        var hdr = b.ReadSignatureHeader();
        if (hdr.IsGeneric) b.ReadCompressedInteger();
        if (b.ReadCompressedInteger() < 1) return false;
        byte rt = b.ReadByte();
        if (rt is 0x12 or 0x11) b.ReadTypeHandle();
        return b.ReadByte() == 0x1D && b.ReadByte() == 0x05;
    }

    // Names a C# compiler would never emit: control/format/private-use/invisible characters.
    static bool Weird(string n)
    {
        if (n.Length == 0) return true;
        foreach (var c in n)
        {
            var cat = char.GetUnicodeCategory(c);
            if (cat is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.SpaceSeparator
                or System.Globalization.UnicodeCategory.OtherNotAssigned or System.Globalization.UnicodeCategory.Surrogate) return true;
        }
        return false;
    }
}
