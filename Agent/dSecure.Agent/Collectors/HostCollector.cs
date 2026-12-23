using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using dSecure.Domain;

namespace dSecure.Agent.Collectors;

/// <summary>One measurement of the machine. Rates (CPU, network, per-process CPU) are computed against the previous call, so the first call only primes.</summary>
public sealed record HostReading(
    double CpuPercent, double? Load1, long MemoryTotal, long MemoryUsed, long SwapTotal, long SwapUsed, long UptimeSeconds,
    double NetRx, double NetTx, int ProcessCount, IReadOnlyList<DiskInfo> Disks, IReadOnlyList<NicInfo> Interfaces, IReadOnlyList<ProcessInfo> TopProcesses);

/// <summary>Collects CPU, memory, disk, network and process data on Windows and Linux without any native dependency beyond the OS itself.</summary>
public sealed class HostCollector(AgentOptions options, ILogger<HostCollector> log)
{
    private const int TopProcessCount = 15;
    private static readonly HashSet<string> IgnoredFileSystems = new(StringComparer.OrdinalIgnoreCase)
        { "tmpfs", "devtmpfs", "overlay", "squashfs", "proc", "sysfs", "cgroup", "cgroup2", "devpts", "ramfs", "iso9660", "autofs", "fuse.lxcfs", "nsfs", "tracefs", "efivarfs" };
    private static readonly string[] IgnoredMountPrefixes = ["/snap", "/var/lib/docker", "/var/lib/kubelet", "/run", "/sys", "/proc", "/dev"];

    private (long Busy, long Total)? _prevCpu;
    private long _prevWinIdle, _prevWinKernel, _prevWinUser;
    private bool _winPrimed;
    private DateTime _prevAt = DateTime.MinValue;
    private readonly Dictionary<string, (long Rx, long Tx, long Err)> _prevNet = [];
    private readonly Dictionary<int, TimeSpan> _prevProc = [];

    public static string HostName(AgentOptions o) => string.IsNullOrWhiteSpace(o.HostName) ? Environment.MachineName : o.HostName.Trim();

    public static string Platform => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "Other";

    public async Task<HostReading> CollectAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var elapsed = _prevAt == DateTime.MinValue ? 0 : (now - _prevAt).TotalSeconds;

        var cpu = ReadCpuPercent();
        var (memTotal, memUsed, swapTotal, swapUsed) = await ReadMemoryAsync(ct);
        var (nics, rx, tx) = ReadNetwork(elapsed);
        var (procCount, top) = ReadProcesses(elapsed);
        var reading = new HostReading(
            cpu, await ReadLoadAsync(ct), memTotal, memUsed, swapTotal, swapUsed, await ReadUptimeAsync(ct), rx, tx, procCount, ReadDisks(), nics, top);
        _prevAt = now;
        return reading;
    }

    // ------------------------------------------------------------------ CPU
    private double ReadCpuPercent()
    {
        if (OperatingSystem.IsWindows()) return ReadWindowsCpu();
        if (!OperatingSystem.IsLinux()) return 0;
        try
        {
            var cur = Parsers.ParseProcStatCpu(File.ReadAllText(Path.Combine(options.ProcPath, "stat")));
            if (cur is null) return 0;
            var prev = _prevCpu;
            _prevCpu = cur;
            if (prev is null) return 0;
            var total = cur.Value.Total - prev.Value.Total;
            return total <= 0 ? 0 : Math.Clamp(100.0 * (cur.Value.Busy - prev.Value.Busy) / total, 0, 100);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug(ex, "Cannot read CPU"); return 0; }
    }

    private double ReadWindowsCpu()
    {
        if (!NativeWindows.GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        var (i, k, u) = (idle.ToLong(), kernel.ToLong(), user.ToLong());
        var primed = _winPrimed;
        var (di, dk, du) = (i - _prevWinIdle, k - _prevWinKernel, u - _prevWinUser);
        (_prevWinIdle, _prevWinKernel, _prevWinUser, _winPrimed) = (i, k, u, true);
        if (!primed) return 0;
        var total = dk + du; // kernel time already includes idle time
        return total <= 0 ? 0 : Math.Clamp(100.0 * (total - di) / total, 0, 100);
    }

    // ------------------------------------------------------------------ memory, load, uptime
    private async Task<(long Total, long Used, long SwapTotal, long SwapUsed)> ReadMemoryAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsLinux()) return Parsers.ParseMeminfo(await File.ReadAllTextAsync(Path.Combine(options.ProcPath, "meminfo"), ct));
            if (OperatingSystem.IsWindows() && NativeWindows.TryMemory(out var m))
            {
                // Swap is not reported on Windows: the API only exposes the commit charge, which is not pagefile usage and would mislead.
                return ((long)m.ullTotalPhys, (long)(m.ullTotalPhys - m.ullAvailPhys), 0, 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug(ex, "Cannot read memory"); }
        return (0, 0, 0, 0);
    }

    private async Task<double?> ReadLoadAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try { return Parsers.ParseLoad1(await File.ReadAllTextAsync(Path.Combine(options.ProcPath, "loadavg"), ct)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<long> ReadUptimeAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
        {
            try { if (Parsers.ParseUptimeSeconds(await File.ReadAllTextAsync(Path.Combine(options.ProcPath, "uptime"), ct)) is { } s) return s; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* fall through */ }
        }
        return Environment.TickCount64 / 1000;
    }

    // ------------------------------------------------------------------ disks
    private static List<DiskInfo> ReadDisks()
    {
        var result = new List<DiskInfo>();
        var seen = new HashSet<(long Total, long Free)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0) continue;
                if (OperatingSystem.IsLinux() && (IgnoredFileSystems.Contains(d.DriveFormat) || IgnoredMountPrefixes.Any(p => d.Name.StartsWith(p, StringComparison.Ordinal)))) continue;
                if (!seen.Add((d.TotalSize, d.TotalFreeSpace))) continue; // bind mounts of the same volume
                result.Add(new DiskInfo(d.Name, d.DriveFormat, d.TotalSize, d.TotalSize - d.AvailableFreeSpace));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a drive that vanished or is not readable */ }
        }
        return result;
    }

    // ------------------------------------------------------------------ network
    private (List<NicInfo> Nics, double Rx, double Tx) ReadNetwork(double elapsed)
    {
        var nics = new List<NicInfo>();
        double totalRx = 0, totalTx = 0;
        var seen = new HashSet<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var s = nic.GetIPv4Statistics();
                var cur = (Rx: s.BytesReceived, Tx: s.BytesSent, Err: s.IncomingPacketsWithErrors + s.OutgoingPacketsWithErrors);
                seen.Add(nic.Id);
                double rx = 0, tx = 0;
                if (_prevNet.TryGetValue(nic.Id, out var prev) && elapsed > 0 && cur.Rx >= prev.Rx && cur.Tx >= prev.Tx)
                {
                    rx = (cur.Rx - prev.Rx) / elapsed;
                    tx = (cur.Tx - prev.Tx) / elapsed;
                }
                _prevNet[nic.Id] = cur;
                totalRx += rx;
                totalTx += tx;
                nics.Add(new NicInfo(nic.Name, rx, tx, cur.Err));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { /* adapter without IPv4 counters */ }
        }
        foreach (var gone in _prevNet.Keys.Where(k => !seen.Contains(k)).ToList()) _prevNet.Remove(gone);
        return (nics, totalRx, totalTx);
    }

    /// <summary>TCP ports listening on a non-loopback address. Null when it cannot be read (or the host is only mounted into a container).</summary>
    public static IReadOnlyList<int>? ListeningPorts(AgentOptions options)
    {
        if (options.ProcPath != "/proc" && options.ProcPath.Length > 0) return null; // inside a container this would list the container's own ports
        try
        {
            return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(e => !System.Net.IPAddress.IsLoopback(e.Address)).Select(e => e.Port).Distinct().Order().Take(500).ToList();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return null;
        }
    }

    public static string? LocalIPv4()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var ip = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            if (ip is not null) return ip.ToString();
        }
        return null;
    }

    // ------------------------------------------------------------------ processes
    private (int Count, List<ProcessInfo> Top) ReadProcesses(double elapsed)
    {
        var rows = new List<ProcessInfo>();
        var alive = new HashSet<int>();
        var processes = Process.GetProcesses();
        foreach (var p in processes)
        {
            try
            {
                alive.Add(p.Id);
                var cpuTime = p.TotalProcessorTime;
                double cpu = 0;
                if (elapsed > 0 && _prevProc.TryGetValue(p.Id, out var prev) && cpuTime >= prev)
                    cpu = (cpuTime - prev).TotalSeconds / elapsed * 100.0; // percent of one core
                _prevProc[p.Id] = cpuTime;
                rows.Add(new ProcessInfo(p.Id, p.ProcessName, cpu, p.WorkingSet64, null));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { /* exited meanwhile, or no access (system processes) */ }
            finally { p.Dispose(); }
        }
        foreach (var gone in _prevProc.Keys.Where(k => !alive.Contains(k)).ToList()) _prevProc.Remove(gone);
        var top = rows.OrderByDescending(r => r.CpuPercent).Take(TopProcessCount)
            .Concat(rows.OrderByDescending(r => r.MemoryBytes).Take(TopProcessCount)).DistinctBy(r => r.Pid).ToList();
        return (processes.Length, top);
    }
}

internal static class NativeWindows
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint Low, High;
        public readonly long ToLong() => ((long)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    internal static bool TryMemory(out MemoryStatusEx m)
    {
        m = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref m);
    }
}
