using System.Diagnostics;

namespace AiRamGuard.Core;

/// <summary>A program that isn't an AI app, with every process it runs.</summary>
/// <param name="Bytes">What closing it gives back, RAM and pagefile: its private memory, so pages its processes share don't count several times.</param>
public sealed record ProgramUsage(string Name, string ExecutablePath, int Processes, long Bytes);

/// <summary>What the rest of the memory goes to. Only to look at: the guard never trims or closes any of it.</summary>
public static class Others
{
    /// <summary>Below this, closing it isn't worth mentioning.</summary>
    const long Min = 200L << 20;
    const string WebView = "msedgewebview2.exe";

    public static IReadOnlyList<ProgramUsage> Top(Report r, int count) =>
        Top(r, count, Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.ProcessId, p => NameOf(p.ExecutablePath));

    /// <param name="nameOf">Programs are grouped by the name they give themselves: "Riot Client.exe" and "RiotClientServices.exe" are both "Riot Client".</param>
    internal static IReadOnlyList<ProgramUsage> Top(Report r, int count, string windowsDir, int self, Func<ProcessInfo, string> nameOf)
    {
        var ai = r.Agents.SelectMany(a => a.Processes).Concat(r.Orphans).Select(p => p.Pid).ToHashSet();
        var byPid = r.Snapshot.Processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        // Windows' own parts can't be closed. Neither can a process that hides its path from us: antivirus, anti-cheat, services.
        bool Yours(ProcessInfo p) => p.ExecutablePath.Length > 0 && p.Pid != self && !ai.Contains(p.Pid)
            && !p.ExecutablePath.StartsWith(windowsDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        var list = new List<(ProcessInfo P, ProcessInfo Owner)>();
        foreach (var p in r.Snapshot.Processes.Where(Yours))
        {
            // WebView2 is a part of the program that shows it: "Microsoft Edge WebView2" is nothing you can close.
            var owner = IsWebView(p) ? Analyzer.Ancestors(p, byPid).FirstOrDefault(a => !IsWebView(a)) : p;
            if (owner is not null && Yours(owner)) list.Add((p, owner));
        }
        return list.GroupBy(x => nameOf(x.Owner), StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramUsage(g.Key, g.MaxBy(x => Held(x.P)).Owner.ExecutablePath, g.Count(), g.Sum(x => Held(x.P))))
            .Where(u => u.Bytes >= Min)
            .OrderByDescending(u => u.Bytes).Take(count).ToList();
    }

    static bool IsWebView(ProcessInfo p) => string.Equals(p.Name, WebView, StringComparison.OrdinalIgnoreCase);
    static long Held(ProcessInfo p) => p.PrivateBytes > 0 ? p.PrivateBytes : p.WorkingSetBytes;

    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The description in the program's file ("Google Chrome"), as in Task Manager. The file name when it has none.</summary>
    static string NameOf(string path)
    {
        lock (Names)
        {
            if (Names.TryGetValue(path, out var known)) return known;
            string? name = null;
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return Names[path] = AgentProfile.StripExe(string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name);
        }
    }
}
