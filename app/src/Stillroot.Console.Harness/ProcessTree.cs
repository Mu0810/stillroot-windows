using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Stillroot.Console.Harness;

/// <summary>Process list with parent ids (Toolhelp32), to find a tree and prove it is gone.</summary>
internal static class ProcessTree
{
    internal readonly record struct Entry(int Pid, int ParentPid, string Name);

    public static List<Entry> Snapshot()
    {
        var list = new List<Entry>();
        using SafeFileHandle snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap.IsInvalid) throw new Win32Exception();
        var e = new PROCESSENTRY32W { dwSize = Marshal.SizeOf<PROCESSENTRY32W>() };
        if (!Process32FirstW(snap, ref e)) return list;
        do list.Add(new Entry(e.th32ProcessID, e.th32ParentProcessID, e.szExeFile));
        while (Process32NextW(snap, ref e));
        return list;
    }

    public static List<Entry> ChildrenOf(int pid) => Snapshot().Where(p => p.ParentPid == pid).ToList();

    public static List<Entry> Descendants(int rootPid, List<Entry> all)
    {
        var result = new List<Entry>();
        var seen = new HashSet<int> { rootPid };
        var frontier = new Queue<int>();
        frontier.Enqueue(rootPid);
        while (frontier.Count > 0)
        {
            int parent = frontier.Dequeue();
            foreach (Entry child in all.Where(p => p.ParentPid == parent && seen.Add(p.Pid)))
            {
                result.Add(child);
                frontier.Enqueue(child.Pid);
            }
        }
        return result;
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public int dwSize;
        public int cntUsage;
        public int th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public int th32ModuleID;
        public int cntThreads;
        public int th32ParentProcessID;
        public int pcPriClassBase;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(SafeFileHandle hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(SafeFileHandle hSnapshot, ref PROCESSENTRY32W lppe);
}
