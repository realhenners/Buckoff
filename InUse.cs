using System.IO;
using System.Runtime.InteropServices;

namespace Buckoff;

/// Asks Windows which programs have files open.
public static class InUse
{
    /// Leaves out services, which Buckoff stops itself, and Explorer, which lets go on its own.
    public static List<string> By(IEnumerable<string> paths)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        // shortcut: only looks at the first 2,000 files, raise it if programs in huge folders get missed
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", options) : File.Exists(p) ? [p] : []).Take(2000).ToArray();
        if (files.Length == 0 || RmStartSession(out var session, 0, new char[33]) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, 0, 0, 0) != 0) return [];
            uint count = 0;
            var found = Array.Empty<ProcessInfo>();
            // The list can grow between asking for its length and reading it.
            for (var tries = 0; tries < 5; tries++)
            {
                count = (uint)found.Length;
                var result = RmGetList(session, out var needed, ref count, found, out _);
                if (result == 0) return [.. found.Take((int)count).Where(p => p.Type is not (3 or 4) && p.Service == "" && p.Name != "").Select(p => p.Name).Distinct()];
                if (result != 234 /* ERROR_MORE_DATA */) return [];
                found = new ProcessInfo[needed + 5];
            }
            return [];
        }
        finally { RmEndSession(session); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public int Id;
        public uint StartLow, StartHigh;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type;
        public uint Status, Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, char[] key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, nint appList, uint services, nint serviceList);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[] found, out uint reasons);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
}
