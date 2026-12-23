using AiRamGuard.Core;
using Xunit;

public class AdvisorTests
{
    const long MB = 1024 * 1024;
    static readonly AgentProfile Claude = new() { Id = "claude", Name = "Claude", ProcessNames = ["claude"] };
    const string Npx = "node C:\\nodejs\\node_modules\\npm\\bin\\npx-cli.js -y @wonderwhy-er/desktop-commander@latest";
    const string Server = "node D:\\_npx\\node_modules\\@wonderwhy-er\\desktop-commander\\dist\\index.js";

    static ProcessInfo P(int pid, string cmd, long mb = 100) => new(pid, 1, "node.exe", cmd, mb * MB, DateTime.Now);

    static Report Build(IReadOnlyList<ProcessInfo> claudeProcs, IReadOnlyList<ProcessInfo>? orphans = null, long totalMB = 32_000)
    {
        var helpers = Analyzer.GroupHelpers(claudeProcs.Where(p => p.CommandLine.Length > 0));
        return new Report(new Snapshot(claudeProcs, totalMB * MB, 8_000 * MB), [new AgentUsage(Claude, claudeProcs, helpers)], orphans ?? []);
    }

    [Fact]
    public void Duplicates_point_at_the_config_file_that_loads_them_and_count_savings_beyond_one_copy()
    {
        var procs = Enumerable.Range(10, 4).Select(i => P(i, Server, 100)).ToList();
        var configs = new[]
        {
            new ConfigFile("Codex", "C:\\codex.toml", "[mcp_servers.other]\ncommand = \"x\""),
            new ConfigFile("Claude Code", "C:\\.claude.json", "{\"mcpServers\":{\"dc\":{\"args\":[\"@wonderwhy-er/desktop-commander\"]}}}"),
        };
        var dup = Assert.Single(Advisor.Advise(Build(procs), configs), a => a.Kind == AdviceKind.Duplicates);
        Assert.Equal("C:\\.claude.json", dup.ConfigPath);
        Assert.Equal(300 * MB, dup.SavingsBytes);
        Assert.Contains("4×", dup.Title);
    }

    [Fact]
    public void A_server_started_by_a_fixable_launcher_is_part_of_that_fix_not_a_card_of_its_own()
    {
        var launchers = Enumerable.Range(10, 3).Select(i => new ProcessInfo(i, 1, "python.exe", "python C:\\mail\\email-mcp-launch.py", 100 * MB, DateTime.Now)).ToList();
        var servers = launchers.Select(l => new ProcessInfo(l.Pid + 10, l.Pid, "node.exe", "node C:\\n\\node_modules\\@codefuturist\\email-mcp\\dist\\index.js", 200 * MB, DateTime.Now)).ToList();
        var configs = new[] { new ConfigFile("Claude Code", "C:\\.claude.json", "{\"mcpServers\":{\"byens-mail\":{\"command\":\"python\",\"args\":[\"C:\\\\mail\\\\email-mcp-launch.py\"]}}}") };

        var dup = Assert.Single(Advisor.Advise(Build([.. launchers, .. servers]), configs), a => a.Kind == AdviceKind.Duplicates);
        Assert.Contains("email-mcp-launch.py", dup.Title);
        Assert.True(dup.CanFix);
        Assert.Equal(2 * 100 * MB + 2 * 200 * MB, dup.SavingsBytes);
        Assert.Contains("@codefuturist/email-mcp", dup.Detail);
    }

    [Fact]
    public void Npx_wrappers_get_their_own_advice()
    {
        var procs = new[] { P(1, Npx, 90), P(2, Npx, 90), P(3, Server), P(4, Server) };
        var npx = Assert.Single(Advisor.Advise(Build(procs), []), a => a.Kind == AdviceKind.NpxWrapper);
        Assert.Equal(180 * MB, npx.SavingsBytes);
        Assert.Contains("npm i -g @wonderwhy-er/desktop-commander", npx.Detail);
    }

    [Fact]
    public void Orphans_come_first_when_they_save_the_most()
    {
        var advice = Advisor.Advise(Build([P(1, Server, 50)], orphans: [P(9, Server, 900)]), []);
        Assert.Equal(AdviceKind.Orphans, advice[0].Kind);
    }

    [Fact]
    public void A_single_copy_is_not_flagged()
    {
        Assert.Empty(Advisor.Advise(Build([P(1, Server, 50), P(2, Server, 50)]), []));
    }

    [Fact]
    public void An_app_using_a_big_share_suggests_a_cap()
    {
        var advice = Advisor.Advise(Build([P(1, "", 9_000)], totalMB: 32_000), []);
        Assert.Single(advice, a => a.Kind == AdviceKind.BigApp);
    }

    [Fact]
    public void Many_internet_connections_are_flagged_for_the_app_and_the_pc_naming_the_biggest_holders()
    {
        ProcessInfo C(int pid, string name, int n) => new(pid, 1, name, "", 10 * MB, DateTime.Now, Connections: n);
        var claude = new[] { C(1, "claude.exe", 60), C(2, "claude.exe", 50) };
        var r = Build(claude);
        r = r with { Snapshot = r.Snapshot with { Processes = [.. claude, C(3, "syncthing.exe", 150), C(4, "chrome.exe", 40)] } };

        var advice = Advisor.Advise(r, []).Where(a => a.Kind == AdviceKind.Connections).ToList();
        Assert.Equal(["Claude holds 110 internet connections", "Your PC holds 300 internet connections"], advice.Select(a => a.Title));
        Assert.StartsWith("Most are held by syncthing (150), claude (110), chrome (40).", advice[1].Detail);
        Assert.All(advice, a => Assert.False(a.CanFix));

        Assert.DoesNotContain(Advisor.Advise(Build([C(1, "claude.exe", 99)]), []), a => a.Kind == AdviceKind.Connections);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("212.97.249.208", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("172.20.1.1", false)]
    [InlineData("100.71.210.118", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    public void Only_public_ipv4_peers_count_as_internet(string ip, bool internet) =>
        Assert.Equal(internet, Connections.IsInternet(System.Net.IPAddress.Parse(ip)));

    [Theory]
    [InlineData("@wonderwhy-er/desktop-commander", "desktop-commander")]
    [InlineData("rea-agents", "rea-agents")]
    [InlineData("tools/rea.mjs", "rea")]
    public void Config_search_uses_the_package_tail(string key, string inConfig) =>
        Assert.NotNull(Advisor.FindConfig(key, [new ConfigFile("x", "p.json", $"{{\"mcpServers\": {{\"a\": {{\"args\": [\"{inConfig}\"]}}}}}}")]));

    [Fact]
    public void A_generic_helper_name_does_not_match_the_section_name()
    {
        // Codex' own app-tools server runs as "./server.mjs"; "mcp_servers" and "mcpServers" must not count as a match.
        Assert.Null(Advisor.FindConfig("server.mjs", [new ConfigFile("Codex", "C:\\config.toml", "[mcp_servers.node_repl]\ncommand = \"node_repl.exe\"\n")]));
        Assert.Null(Advisor.FindConfig("server.mjs", [new ConfigFile("Claude Code", "C:\\.claude.json", """{ "mcpServers": { "a": { "args": ["x.js"] } } }""")]));
    }

    [Fact]
    public void A_common_name_or_part_of_a_word_never_picks_a_server_to_turn_off()
    {
        // "index.js" is in every locally built server; "rea" is inside "already" and "create".
        var cfg = new ConfigFile("Claude Code", "C:\\.claude.json", """{ "mcpServers": { "a": { "args": ["D:\\x\\dist\\index.js"] }, "b": { "args": ["already-create"] } } }""");
        Assert.Empty(McpServers.Find("index.js", [cfg]));
        Assert.Empty(McpServers.Find("rea.mjs", [cfg]));
        Assert.Single(McpServers.Find("rea.mjs", [cfg with { Content = cfg.Content.Replace("already-create", "tools/rea.mjs") }]));
    }

    [Fact]
    public void Advice_only_points_at_the_apps_own_config()
    {
        var claudeCfg = new ConfigFile("Claude Code", "C:\\.claude.json", """{ "mcpServers": { "s": { "args": ["server.mjs"] } } }""");
        var codexCfg = new ConfigFile("Codex", "C:\\config.toml", "[mcp_servers.app]\nargs = [\"./server.mjs\"]\n");
        Assert.Equal([codexCfg], Advisor.ConfigsFor("codex", [claudeCfg, codexCfg]));
        Assert.Equal(2, Advisor.ConfigsFor("unknown-agent", [claudeCfg, codexCfg]).Count);
    }

    [Fact]
    public void Tiny_duplicates_are_not_worth_a_recommendation()
    {
        var procs = Enumerable.Range(10, 5).Select(i => P(i, Server, 5)).ToList();
        Assert.DoesNotContain(Advisor.Advise(Build(procs), []), a => a.Kind == AdviceKind.Duplicates);
    }

    [Fact]
    public void Names_outside_server_sections_do_not_count()
    {
        // .claude.json keeps plugin usage stats that mention server names; that's not where the server is configured.
        var json = """{ "pluginUsage": { "desktop-commander@inline": { "usageCount": 2238 } }, "mcpServers": { "rea": { "args": ["rea-agents/rea.mjs"] } } }""";
        var cfg = new ConfigFile("Claude Code", "C:\\.claude.json", json);
        Assert.Null(Advisor.FindConfig("@wonderwhy-er/desktop-commander", [cfg]));
        Assert.NotNull(Advisor.FindConfig("rea-agents", [cfg]));
    }

    [Fact]
    public void Toml_only_searches_mcp_server_tables()
    {
        var toml = "[projects.'c:\\rea-agents-notes']\ntrust_level = \"trusted\"\n\n[mcp_servers.rea]\nargs = [\"rea-agents\\\\scripts\\\\rea.mjs\"]\n";
        var cfg = new ConfigFile("Codex", "C:\\config.toml", toml);
        Assert.NotNull(Advisor.FindConfig("rea-agents", [cfg]));
        Assert.Null(Advisor.FindConfig("rea-agents", [cfg with { Content = "[projects.'c:\\rea-agents']\n" }]));
    }

    [Fact]
    public void Savings_count_what_a_trimmed_process_still_holds_in_the_pagefile()
    {
        // The guard trimmed them to 5 MB of RAM each; they still hold 80 MB.
        var procs = Enumerable.Range(10, 4).Select(i => P(i, Server, 5) with { PrivateBytes = 80 * MB }).ToList();
        var dup = Assert.Single(Advisor.Advise(Build(procs), []), a => a.Kind == AdviceKind.Duplicates);
        Assert.Equal(240 * MB, dup.SavingsBytes);
    }

    [Fact]
    public void Near_the_commit_limit_the_warning_comes_first_and_says_what_is_left()
    {
        Report At(long commitMB) => new(new Snapshot([], 32_000 * MB, 15_000 * MB, commitMB * MB, 64_000 * MB), [], [P(9, Server, 900)]);
        var advice = Advisor.Advise(At(57_856), []);
        Assert.Equal(AdviceKind.Commit, advice[0].Kind);
        Assert.Contains("6.0 GB left", advice[0].Title);
        Assert.False(advice[0].CanFix);
        Assert.DoesNotContain(Advisor.Advise(At(40_000), []), a => a.Kind == AdviceKind.Commit);
        Assert.DoesNotContain(Advisor.Advise(Build([]), []), a => a.Kind == AdviceKind.Commit); // limit unknown
    }

    [Fact]
    public void Near_todays_limit_there_is_no_warning_while_the_pagefile_can_grow()
    {
        IReadOnlyList<Advice> At(long commitMB) => Advisor.Advise(new(new Snapshot([], 16_000 * MB, 2_000 * MB, commitMB * MB, 18_000 * MB, 64_000 * MB), [], []), []);
        Assert.DoesNotContain(At(17_500), a => a.Kind == AdviceKind.Commit);
        Assert.Contains("6.0 GB left", Assert.Single(At(57_856), a => a.Kind == AdviceKind.Commit).Title);
    }

    [Fact]
    public void Idle_sessions_are_a_fix_the_app_can_do_and_the_total_never_exceeds_what_AI_apps_hold()
    {
        var procs = Enumerable.Range(10, 4).Select(i => P(i, Server, 100)).ToList();
        var r = Build(procs);
        var advice = Advisor.Advise(r, [], idle: [new IdleSession("24e2bb86-a433-45ea-8664-1d3d3a58c451", procs, TimeSpan.FromHours(3.4))]);
        var idle = Assert.Single(advice, a => a.Kind == AdviceKind.IdleSessions);
        Assert.True(idle.CanFix);
        Assert.Equal("1 Claude session idle for 3+ hours", idle.Title);
        Assert.Equal(400 * MB, idle.SavingsBytes);
        Assert.Equal(700 * MB, advice.Sum(a => a.SavingsBytes));
        Assert.Equal(400 * MB, Advisor.TotalSavings(advice)); // the duplicates are the idle session's own servers: counted once
    }
}

public class HistoryTests
{
    [Fact]
    public void Keeps_only_the_last_24_hours_and_survives_a_round_trip()
    {
        var t = new DateTime(2026, 10, 25, 0, 0, 0);
        var h = new History();
        for (var i = 0; i < 30; i++) h.Add(new Sample(t.AddHours(i), 1000 + i, 500, 32000));
        Assert.True(h.Samples[0].Time >= t.AddHours(29) - History.Window);

        var file = Path.Combine(Path.GetTempPath(), $"airg-history-{Guid.NewGuid():N}.json");
        try
        {
            h.Save(file);
            Assert.Equal(h.Samples.Count, History.Load(file).Samples.Count);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_damaged_file_gives_an_empty_history_instead_of_a_crash()
    {
        var file = Path.Combine(Path.GetTempPath(), $"airg-history-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{ not json");
        try { Assert.Empty(History.Load(file).Samples); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Stats_count_what_the_guard_freed_not_the_system_wide_change()
    {
        // Free RAM fell (another app grew), but the guard itself freed 300 MB.
        var s = new Stats();
        s.Record(new CleanResult(2, 5, 5L << 30, 4L << 30, "x", 300L << 20));
        Assert.Equal(300, s.FreedMB);
        Assert.Equal(2, s.OrphansClosed);
    }
}
