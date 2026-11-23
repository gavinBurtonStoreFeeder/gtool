using System.Runtime.InteropServices;

namespace Gavin.Credentials;

public sealed record Requester(string ProcessName, IReadOnlyList<string> Chain, string WorkingDirectory)
{
    private const int MaxAncestors = 12;

    private static readonly HashSet<string> Intermediaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "gavin.exe", "bash.exe", "sh.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe", "dotnet.exe",
    };

    public static Requester Detect()
    {
        var chain = Ancestors();
        var processName = chain.FirstOrDefault(name => !Intermediaries.Contains(name)) ?? chain.FirstOrDefault() ?? "an unknown program";
        return new Requester(processName, chain, Environment.CurrentDirectory);
    }

    private static List<string> Ancestors()
    {
        var names = new List<string>();

        if (!OperatingSystem.IsWindows())
            return names;

        var processes = Snapshot();
        var seen = new HashSet<uint>();
        var pid = (uint)Environment.ProcessId;

        while (names.Count < MaxAncestors && processes.TryGetValue(pid, out var current) && seen.Add(pid))
        {
            if (!processes.TryGetValue(current.ParentId, out var parent))
                break;

            names.Add(parent.ExeName);
            pid = current.ParentId;
        }

        return names;
    }

    private static Dictionary<uint, (uint ParentId, string ExeName)> Snapshot()
    {
        var processes = new Dictionary<uint, (uint, string)>();
        var handle = CreateToolhelp32Snapshot(SnapshotProcesses, 0);

        if (handle == InvalidHandle)
            return processes;

        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };

            if (!Process32FirstW(handle, ref entry))
                return processes;

            do
                processes[entry.ProcessId] = (entry.ParentProcessId, entry.ExeFile);
            while (Process32NextW(handle, ref entry));
        }
        finally
        {
            CloseHandle(handle);
        }

        return processes;
    }

    private const uint SnapshotProcesses = 0x00000002;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
