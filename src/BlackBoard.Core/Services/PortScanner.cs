using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class PortScanner
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved = 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public byte[] LocalPort;
        public uint RemoteAddr;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public byte[] RemotePort;
        public int OwningPid;
    }

    public List<PortInfo> GetListeningPorts()
    {
        var results = new List<PortInfo>();
        int bufferSize = 0;

        _ = GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, true, AfInet, TcpTableOwnerPidListener);
        if (bufferSize <= 0)
            return results;

        IntPtr tcpTablePtr = Marshal.AllocHGlobal(bufferSize);
        try
        {
            uint ret = GetExtendedTcpTable(tcpTablePtr, ref bufferSize, true, AfInet, TcpTableOwnerPidListener);
            if (ret != 0)
                return results;

            int rowCount = Marshal.ReadInt32(tcpTablePtr);
            IntPtr rowPtr = IntPtr.Add(tcpTablePtr, sizeof(int));
            int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();

            var processCache = new Dictionary<int, string>();

            for (int i = 0; i < rowCount; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                int port = (row.LocalPort[0] << 8) + row.LocalPort[1];
                string address = new IPAddress(row.LocalAddr).ToString();

                if (!processCache.TryGetValue(row.OwningPid, out var procName))
                {
                    procName = ResolveProcessName(row.OwningPid);
                    processCache[row.OwningPid] = procName;
                }

                results.Add(new PortInfo
                {
                    Port = port,
                    LocalAddress = address,
                    Pid = row.OwningPid,
                    ProcessName = procName,
                    Protocol = "TCP",
                    State = "LISTENING"
                });
            }
        }
        finally
        {
            Marshal.FreeHGlobal(tcpTablePtr);
        }

        return results
            .GroupBy(p => (p.Port, p.Pid))
            .Select(g => g.First())
            .OrderBy(p => p.Port)
            .ToList();
    }

    public bool IsPortInUse(int port) => GetListeningPorts().Any(p => p.Port == port);

    public (bool Success, string Message) KillProcess(int pid)
    {
        if (pid <= 4)
            return (false, "Cannot terminate a protected Windows system process.");

        try
        {
            using var proc = Process.GetProcessById(pid);
            string name = proc.ProcessName;
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit(3000);
            return (true, $"Stopped {name} (PID {pid}).");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to stop PID {pid}: {ex.Message}");
        }
    }

    private static string ResolveProcessName(int pid)
    {
        if (pid == 0) return "System Idle";
        if (pid == 4) return "System";
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }
}
