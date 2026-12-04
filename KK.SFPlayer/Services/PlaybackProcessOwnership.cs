using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KK.SFPlayer.Services
{
    internal static class PlaybackProcessOwnership
    {
        public static bool Contains(int processId, int browserProcessId)
        {
            if (processId == browserProcessId)
            {
                return true;
            }

            using var snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot.IsInvalid)
            {
                return false;
            }

            var parents = new Dictionary<uint, uint>();
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    parents[entry.ProcessId] = entry.ParentProcessId;
                }
                while (Process32Next(snapshot, ref entry));
            }

            var visited = new HashSet<uint>();
            var current = (uint)processId;
            while (visited.Add(current) && parents.TryGetValue(current, out current))
            {
                if (current == browserProcessId)
                {
                    return true;
                }
            }

            return false;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeap;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string FileName;
        }
    }
}
