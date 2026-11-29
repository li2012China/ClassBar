using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;

namespace ClassGuard.Services;

/// <summary>
/// Linux 下的系统探测器：通过 /proc/mounts 与 DriveInfo 双路径识别可移动磁盘，
/// 并用 Process.GetProcesses() 获取进程名（含 QQ/微信等 Linux 客户端的实际进程名）。
/// </summary>
internal sealed class LinuxClassGuardSystemProbe(
    ILogger<LinuxClassGuardSystemProbe> logger) : IClassGuardSystemProbe
{
    public bool HasReadyRemovableDrive()
    {
        if (HasRemovableMount())
        {
            return true;
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Removable && drive.IsReady)
                    {
                        return true;
                    }
                }
                catch (IOException exception)
                {
                    logger.LogDebug(exception, "无法读取可移动磁盘 {DriveName}，已跳过。", drive.Name);
                }
                catch (UnauthorizedAccessException exception)
                {
                    logger.LogDebug(exception, "无权读取可移动磁盘 {DriveName}，已跳过。", drive.Name);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "无法枚举可移动磁盘，本次将跳过 U 盘检查。");
        }

        return false;
    }

    public IReadOnlySet<string> GetRunningProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] processes;

        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "无法枚举正在运行的程序，本次将跳过软件检查。");
            return names;
        }

        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    names.Add(process.ProcessName);
                }
                catch (Exception exception)
                {
                    logger.LogDebug(exception, "无法读取某个程序的名称，已跳过。");
                }
            }
        }

        return names;
    }

    private bool HasRemovableMount()
    {
        const string mountsPath = "/proc/mounts";
        if (!File.Exists(mountsPath))
        {
            return false;
        }

        try
        {
            foreach (var line in File.ReadLines(mountsPath))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2)
                {
                    continue;
                }

                var device = fields[0];
                var mountPoint = fields[1];
                var isRemovableDevice = device.StartsWith("/dev/sd", StringComparison.OrdinalIgnoreCase)
                                        || device.StartsWith("/dev/usb", StringComparison.OrdinalIgnoreCase)
                                        || device.StartsWith("/dev/mmcblk", StringComparison.OrdinalIgnoreCase)
                                        || device.StartsWith("/dev/sr", StringComparison.OrdinalIgnoreCase);
                var isUserMount = mountPoint.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)
                                  || mountPoint.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase)
                                  || mountPoint.StartsWith("/run/media/", StringComparison.OrdinalIgnoreCase);

                if (isRemovableDevice && isUserMount && Directory.Exists(mountPoint))
                {
                    logger.LogDebug("检测到可移动磁盘挂载：{MountPoint} ({Device})", mountPoint, device);
                    return true;
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "无法读取 /proc/mounts，本次按 DriveInfo 结果判断 U 盘。");
        }

        return false;
    }
}
