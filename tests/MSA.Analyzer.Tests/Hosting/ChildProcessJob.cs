using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>
/// BUG-031, BUG-035 (DEV-FIX-027C): ràng buộc vòng đời tiến trình con (và mọi tiến trình cháu tạo sau khi gán) với tiến trình test
/// bằng Job Object của Windows có cờ <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>.
/// <list type="bullet">
/// <item>Handle của job chỉ nằm trong tiến trình test và không kế thừa được. Khi <see cref="Dispose"/> được gọi, hoặc khi tiến trình
/// test chết bất thường (<c>--blame-hang-timeout</c>, Ctrl+C, dừng testhost), hệ điều hành đóng handle và dừng mọi tiến trình trong job:
/// không còn tiến trình ứng dụng mồ côi vẫn LISTEN, không còn nút MSBuild giữ pipe stdout.</item>
/// <item>Tiến trình cháu tạo <b>sau</b> lúc gán tự động vào job (Windows 8 trở lên). Tiến trình cháu tạo trong khoảng rất ngắn giữa lúc
/// khởi động và lúc gán thì không thuộc job; với các lệnh dùng ở đây (<c>dotnet</c> chạy ứng dụng trong cùng tiến trình,
/// <c>dotnet publish</c>, <c>cmd</c> chạy <c>chcp</c> rồi PowerShell rồi <c>dotnet</c>) tiến trình sống lâu luôn được tạo sau lúc gán.</item>
/// </list>
/// Trên hệ điều hành khác Windows lớp này không làm gì (các test chỉ chạy trên Windows; dọn bằng <c>Kill(entireProcessTree)</c> như cũ).
/// </summary>
internal sealed class ChildProcessJob : IDisposable
{
    private readonly JobHandle? handle;

    private ChildProcessJob(JobHandle? handle) => this.handle = handle;

    public static ChildProcessJob Create()
    {
        if (!OperatingSystem.IsWindows()) return new(null);
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject thất bại.");
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE }
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, buffer, (uint)size))
            {
                var error = Marshal.GetLastWin32Error();
                job.Dispose();
                throw new Win32Exception(error, "SetInformationJobObject thất bại.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return new(job);
    }

    /// <summary>Có Job Object thật (Windows) hay không.</summary>
    public bool IsActive => handle is { IsInvalid: false, IsClosed: false };

    /// <summary>Gán tiến trình vừa khởi động vào job. Ném lỗi nếu không gán được, để test không âm thầm chạy thiếu ràng buộc.</summary>
    public void Assign(Process process)
    {
        if (handle is null) return;
        if (!AssignProcessToJobObject(handle, process.Handle))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject thất bại.");
    }

    /// <summary>Tiến trình có thật sự nằm trong job này không (IsProcessInJob). Luôn false trên hệ điều hành khác Windows.</summary>
    public bool Contains(Process process)
    {
        if (handle is null || handle.IsClosed) return false;
        return IsProcessInJob(process.Handle, handle, out var result) && result;
    }

    /// <summary>Đóng handle: hệ điều hành dừng mọi tiến trình còn trong job.</summary>
    public void Dispose() => handle?.Dispose();

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    private const int JobObjectExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private sealed class JobHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern JobHandle CreateJobObjectW(IntPtr securityAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(JobHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(JobHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, JobHandle job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>
/// BUG-035 (DEV-FIX-027C): thư mục tạm của test có đánh dấu chủ sở hữu (PID và thời điểm khởi động của tiến trình test), để lần chạy
/// sau dọn được thư mục sót lại khi tiến trình test chết bất thường mà không đụng thư mục của một tiến trình test khác đang chạy.
/// </summary>
internal static class TestTempDirectories
{
    private const string OwnerFile = "msa-test-owner.txt";
    private static readonly string[] OwnedPrefixes = ["msa-http-", "msa-webroot-", "msa-publish-", "msa-task032-", "msa-task034-", "msa-task039-"];
    /// <summary>Tiền tố của bản cũ (DEV-FIX-027A), không có tệp đánh dấu: chỉ dọn khi đã cũ hơn <see cref="LegacyAge"/>.</summary>
    private static readonly string[] LegacyPrefixes = ["msa-devfix027a-http-", "msa-devfix027a-publish-"];
    private static readonly TimeSpan LegacyAge = TimeSpan.FromHours(24);
    private static int cleaned;

    /// <summary>Tạo thư mục tạm mới <c>%TEMP%\{prefix}{guid}</c> kèm tệp đánh dấu chủ sở hữu là tiến trình hiện tại.</summary>
    public static string Create(string prefix)
    {
        if (!OwnedPrefixes.Contains(prefix)) throw new ArgumentException("Tiền tố không được đăng ký để dọn: " + prefix, nameof(prefix));
        CleanStaleOnce();
        var path = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"))).FullName;
        using var self = Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(path, OwnerFile), $"{Environment.ProcessId} {self.StartTime.ToUniversalTime().Ticks}");
        return path;
    }

    /// <summary>Xóa thư mục, thử lại vài lần (handle tệp của tiến trình con vừa dừng có thể còn được giữ trong giây lát).</summary>
    public static void TryDelete(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    /// <summary>Dọn một lần cho mỗi tiến trình test: thư mục có chủ sở hữu đã chết, và thư mục kiểu cũ đã quá 24 giờ.</summary>
    public static void CleanStaleOnce()
    {
        if (Interlocked.Exchange(ref cleaned, 1) == 1) return;
        CleanStale();
    }

    internal static void CleanStale()
    {
        foreach (var dir in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories("msa-*"))
        {
            try
            {
                if (OwnedPrefixes.Any(p => dir.Name.StartsWith(p, StringComparison.Ordinal)))
                {
                    if (!OwnerAlive(Path.Combine(dir.FullName, OwnerFile), dir)) TryDelete(dir.FullName);
                }
                else if (LegacyPrefixes.Any(p => dir.Name.StartsWith(p, StringComparison.Ordinal)) &&
                         DateTime.UtcNow - dir.LastWriteTimeUtc > LegacyAge)
                    TryDelete(dir.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Chủ sở hữu còn sống: có tiến trình cùng PID và cùng thời điểm khởi động (tránh nhầm khi PID được dùng lại).
    /// Không đọc được tệp đánh dấu hoặc không đọc được thông tin tiến trình thì coi là còn sống (không xóa), trừ khi thư mục
    /// không có tệp đánh dấu và đã quá 24 giờ.
    /// </summary>
    internal static bool OwnerAlive(string ownerFile, DirectoryInfo dir)
    {
        if (!File.Exists(ownerFile)) return DateTime.UtcNow - dir.CreationTimeUtc <= LegacyAge;
        var parts = File.ReadAllText(ownerFile).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var pid) || !long.TryParse(parts[1], out var ticks)) return true;
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks == ticks;
        }
        catch (ArgumentException) { return false; }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { return true; }
    }
}
