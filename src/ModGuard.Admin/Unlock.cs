using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using ModGuard;

namespace ModGuard.Admin
{
    public sealed class Holder
    {
        public int Pid;
        public string Name;
        public string Path;
        public string CommandLine;
        public bool HasWindow;
    }

    public sealed class SetupException : Exception
    {
        public SetupException(string message, Exception inner) : base(message, inner) { }
    }

    public static class Unlock
    {
        const int ErrorMoreData = 234;
        const int MaxFiles = 1000;

        [StructLayout(LayoutKind.Sequential)]
        struct RmUniqueProcess
        {
            public uint ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint sessionHandle, int sessionFlags, string sessionKey);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint sessionHandle, uint fileCount,
            [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] fileNames,
            uint applicationCount, [In] RmUniqueProcess[] applications,
            uint serviceCount, [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] services);

        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint sessionHandle, out uint processInfoNeeded, ref uint processInfoCount,
            [In, Out] RmProcessInfo[] affectedApps, out uint rebootReasons);

        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint sessionHandle);

        public static List<Holder> Holders(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return new List<Holder>();
                var root = new DirectoryInfo(dir);
                if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return new List<Holder>();
                var files = FilesUnder(root);
                if (files.Count == 0) return new List<Holder>();

                if (RmStartSession(out var session, 0, Guid.NewGuid().ToString("N")) != 0)
                    return new List<Holder>();
                try
                {
                    if (RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, null, 0, null) != 0)
                        return new List<Holder>();

                    uint needed, count = 0, rebootReasons;
                    int result = RmGetList(session, out needed, ref count, null, out rebootReasons);
                    if (result == 0 && needed == 0) return new List<Holder>();
                    while (result == ErrorMoreData)
                    {
                        if (needed == 0) return new List<Holder>();
                        var affected = new RmProcessInfo[needed];
                        count = needed;
                        result = RmGetList(session, out needed, ref count, affected, out rebootReasons);
                        if (result == ErrorMoreData) continue;
                        if (result != 0) return new List<Holder>();
                        var holders = new List<Holder>();
                        var currentPid = Process.GetCurrentProcess().Id;
                        for (uint i = 0; i < count && i < affected.Length; i++)
                        {
                            int pid = unchecked((int)affected[i].Process.ProcessId);
                            if (pid == currentPid) continue;
                            holders.Add(ReadHolder(pid, affected[i].AppName));
                        }
                        return holders;
                    }
                    return new List<Holder>();
                }
                finally { RmEndSession(session); }
            }
            catch { return new List<Holder>(); }
        }

        static List<string> FilesUnder(DirectoryInfo root)
        {
            var files = new List<string>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(root);
            while (pending.Count > 0 && files.Count < MaxFiles)
            {
                foreach (var entry in pending.Pop().EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                        pending.Push((DirectoryInfo)entry);
                    else
                    {
                        files.Add(entry.FullName);
                        if (files.Count >= MaxFiles) break;
                    }
                }
            }
            return files;
        }

        static Holder ReadHolder(int pid, string name)
        {
            string path = null, commandLine = null;
            bool hasWindow = false;
            try { using (var process = Process.GetProcessById(pid)) path = process.MainModule?.FileName; }
            catch { }
            try
            {
                using (var process = Process.GetProcessById(pid)) hasWindow = process.MainWindowHandle != IntPtr.Zero;
            }
            catch { }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                using (var processes = searcher.Get())
                    foreach (ManagementObject process in processes)
                    using (process)
                    {
                        commandLine = process["CommandLine"] as string;
                        break;
                    }
            }
            catch { }
            return new Holder { Pid = pid, Name = name, Path = path, CommandLine = commandLine, HasWindow = hasWindow };
        }

        public static void ReplaceDir(string from, string to, Func<Holder, bool> mayStop)
        {
            Exception last;
            try
            {
                ReplaceOnce(from, to);
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { last = e; }

            foreach (var holder in Holders(to))
            {
                bool stop;
                try { stop = mayStop != null && mayStop(holder); }
                catch { continue; }
                if (!stop) continue;
                try
                {
                    using (var process = Process.GetProcessById(holder.Pid))
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    Program.Log("setup: stopped old guard process " + holder.Name + " pid=" + holder.Pid);
                }
                catch (Exception e)
                {
                    Program.Log("setup: could not stop old guard process " + holder.Name + " pid=" + holder.Pid + ": " + e.Message);
                }
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Thread.Sleep(400);
                try
                {
                    ReplaceOnce(from, to);
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { last = e; }
            }

            throw new SetupException(ReplacementMessage(Holders(to)), last);
        }

        static void ReplaceOnce(string from, string to)
        {
            if (Directory.Exists(to)) Directory.Delete(to, true);
            CopyTree(from, to);
        }

        static string ReplacementMessage(List<Holder> holders)
        {
            if (holders.Any(IsOpenGame))
                return Lang.T("另一个开着的 RimWorld 正在使用守卫的文件。请把其他 RimWorld 都关掉，再点一次“一键安装”。",
                    "Another open copy of RimWorld is using the guard's files. Close all other copies of RimWorld, then click “Install with one click” again.",
                    "Другой запущенный RimWorld использует файлы защитника. Закройте все остальные копии RimWorld и нажмите «Установить одним нажатием» ещё раз.",
                    "別のRimWorldがGuardのファイルを使用しています。他のRimWorldをすべて閉じてから、もう一度「ワンクリックでインストール」を押してください。");

            if (holders.Count == 0)
                return Lang.T("守卫的旧文件被占用，没法替换，可能是杀毒软件正在检查它。请等一分钟再点一次“一键安装”；还不行的话，重启电脑后再点。",
                    "The guard's old files are in use and cannot be replaced. An antivirus program may be checking them. Wait a minute, then click “Install with one click” again; if it still fails, restart your computer and try again.",
                    "Старые файлы защитника заняты, поэтому их не удаётся заменить. Возможно, их проверяет антивирус. Подождите минуту и снова нажмите «Установить одним нажатием». Если это не поможет, перезагрузите компьютер и попробуйте ещё раз.",
                    "Guardの古いファイルが使用中のため置き換えられません。ウイルス対策ソフトが確認中かもしれません。1分待ってから「ワンクリックでインストール」を押してください。それでも失敗する場合は、パソコンを再起動してもう一度お試しください。");

            var names = holders.Select(h => string.IsNullOrWhiteSpace(h.Name) ? System.IO.Path.GetFileName(h.Path) : h.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            if (names.Count == 0) names.Add(Lang.T("不明的程序", "an unknown program", "неизвестная программа", "不明なプログラム"));
            string joined = string.Join("、", names);
            return Lang.T($"守卫的旧文件正被这些程序占用，没法替换：{joined}。请关掉它们后再点一次“一键安装”；不知道怎么关的话，重启电脑后再点。",
                $"These programs are using the guard's old files, so they cannot be replaced: {string.Join(", ", names)}. Close them and click “Install with one click” again. If you don't know how, restart your computer and try again.",
                $"Эти программы используют старые файлы защитника, поэтому их не удаётся заменить: {string.Join(", ", names)}. Закройте их и снова нажмите «Установить одним нажатием». Если не знаете, как это сделать, перезагрузите компьютер и попробуйте ещё раз.",
                $"次のプログラムがGuardの古いファイルを使用しているため、置き換えられません：{string.Join("、", names)}。それらを閉じてから「ワンクリックでインストール」を押してください。閉じ方が分からない場合は、パソコンを再起動してもう一度お試しください。");
        }

        static bool IsOpenGame(Holder holder) =>
            string.Equals(System.IO.Path.GetFileName(holder.Path), Edition.Current.GameExeName, StringComparison.OrdinalIgnoreCase) &&
            !(holder.CommandLine ?? "").Contains(Edition.Current.WatchArg, StringComparison.OrdinalIgnoreCase);

        internal static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var destination = System.IO.Path.Combine(to, entry.Name);
                if ((entry.Attributes & FileAttributes.Directory) != 0) CopyTree(entry.FullName, destination);
                else File.Copy(entry.FullName, destination, true);
            }
        }
    }
}
