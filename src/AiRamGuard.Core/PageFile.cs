using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AiRamGuard.Core;

/// <summary>
/// How large the pagefile may become. Windows' commit limit counts it at today's size, but a system-managed one grows when 90 % is handed out:
/// a warning against today's limit cries wolf on a PC with a small pagefile and a big, empty drive.
/// </summary>
public static class PageFile
{
    static readonly Regex Entry = new(@"^(?<drive>[A-Za-z?]:)\\.*?\.sys(?:\s+(?<min>\d+)\s+(?<max>\d+))?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Microsoft's rule for a system-managed file: three times the RAM or 4 GB, whichever is larger, at most an eighth of the drive, and it must fit
    /// (learn.microsoft.com, "Introduction to the page file"). A file with a fixed size ("C:\pagefile.sys 2048 4096") stops at its own maximum.
    /// </summary>
    /// <param name="settings">The PagingFiles value: "?:\pagefile.sys" lets Windows pick the drive.</param>
    /// <param name="usedDrives">Where the files are now, "C:".</param>
    /// <param name="volume">Size and free bytes of a drive, or null when it can't be read.</param>
    /// <returns>0 when it can't be told.</returns>
    public static long MaxBytes(IReadOnlyList<string> settings, IReadOnlyList<string> usedDrives, long totalRamBytes, long currentBytes, Func<string, (long Size, long Free)?> volume)
    {
        long sum = 0;
        foreach (var setting in settings.Where(s => s.Trim().Length > 0))
        {
            if (Entry.Match(setting.Trim()) is not { Success: true } m) return 0;
            var drive = m.Groups["drive"].Value;
            if (drive == "?:") drive = usedDrives.Count > 0 ? usedDrives[0] : "";
            if (drive.Length == 0 || volume(drive) is not { } v) return 0;
            var own = m.Groups["max"].Success ? long.Parse(m.Groups["max"].Value) << 20 : 0;
            var max = own > 0 ? own : Math.Min(Math.Max(3 * totalRamBytes, 4L << 30), v.Size / 8);
            sum += Math.Min(max, currentBytes + v.Free);
        }
        return sum;
    }

    /// <summary>The most Windows can hand out on this PC, RAM and pagefile, or 0 when it can't be told.</summary>
    public static long MaxCommitBytes(long totalRamBytes, long commitLimitBytes)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            if (k?.GetValue("PagingFiles") is not string[] settings) return 0;
            var used = (k.GetValue("ExistingPageFiles") as string[] ?? []).Select(p => p.Replace(@"\??\", "")).Where(p => p.Length > 2 && p[1] == ':').Select(p => p[..2]).ToList();
            var max = MaxBytes(settings, used, totalRamBytes, Math.Max(0, commitLimitBytes - totalRamBytes), drive =>
            {
                var d = new DriveInfo(drive);
                return d.IsReady ? (d.TotalSize, d.AvailableFreeSpace) : null;
            });
            return max == 0 ? 0 : totalRamBytes + max;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return 0; }
    }
}
