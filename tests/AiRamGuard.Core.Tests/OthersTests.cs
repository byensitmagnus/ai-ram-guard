using AiRamGuard.Core;
using Xunit;

public class OthersTests
{
    const long MB = 1 << 20;
    static readonly DateTime T0 = new(2026, 12, 23, 20, 0, 0);

    static ProcessInfo P(int pid, int parent, string path, long privateMB) =>
        new(pid, parent, Path.GetFileName(path), "", 900 * MB, T0, path, PrivateBytes: privateMB * MB);

    static IReadOnlyList<ProgramUsage> Top(ProcessInfo[] ps, int count = 5) =>
        Others.Top(Analyzer.Analyze(new Snapshot(ps, 16_000 * MB, 2_000 * MB), ProfileSet.Load()), count, @"C:\Windows", 99,
            p => p.Name.StartsWith("Riot") ? "Riot Client" : Path.GetFileNameWithoutExtension(p.Name));

    [Fact]
    public void The_largest_programs_come_first_grouped_by_name_without_AI_apps_Windows_or_the_guard_itself()
    {
        var top = Top([
            P(1, 0, @"C:\Riot\Riot Client.exe", 700), P(2, 1, @"C:\Riot\RiotClientServices.exe", 300),
            P(3, 0, @"C:\Chrome\chrome.exe", 2000), P(4, 3, @"C:\Chrome\chrome.exe", 600),
            P(5, 0, @"C:\Claude\claude.exe", 5000), P(6, 5, @"C:\node\node.exe", 400), // Claude's own server
            P(7, 0, @"C:\Windows\explorer.exe", 900), P(8, 0, "", 900), // no path: protected
            P(9, 0, @"C:\Small\small.exe", 50), P(99, 0, @"C:\Guard\AiRamGuard.exe", 500)]);
        Assert.Equal([("chrome", 2, 2600 * MB), ("Riot Client", 2, 1000 * MB)], top.Select(u => (u.Name, u.Processes, u.Bytes)));
        Assert.Equal(@"C:\Riot\Riot Client.exe", top[1].ExecutablePath); // its icon: the largest process
    }

    [Fact]
    public void A_webview_counts_as_the_program_that_shows_it()
    {
        const string web = @"C:\Edge\msedgewebview2.exe";
        var top = Top([
            P(1, 0, @"C:\Teams\teams.exe", 100), P(2, 1, web, 200), P(3, 2, web, 200),
            P(4, 0, @"C:\Windows\SystemApps\SearchHost.exe", 100), P(5, 4, web, 700)]); // part of Windows
        Assert.Equal([("teams", 3, 500 * MB)], top.Select(u => (u.Name, u.Processes, u.Bytes)));
    }

    [Fact]
    public void Only_as_many_as_asked_for() =>
        Assert.Equal(5, Top(Enumerable.Range(1, 8).Select(i => P(i, 0, $@"C:\a{i}\a{i}.exe", 300)).ToArray()).Count);
}
