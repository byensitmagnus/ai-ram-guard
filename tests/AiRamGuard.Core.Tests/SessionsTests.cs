using AiRamGuard.Core;
using Xunit;

public class SessionsTests
{
    static readonly DateTime Now = new(2026, 11, 4, 12, 0, 0);
    const string Old = "24e2bb86-a433-45ea-8664-1d3d3a58c451", Fresh = "44fbcd70-61ab-456a-877e-3db80d78e2c2";

    static ProcessInfo Session(int pid, string id, double startedHoursAgo) =>
        new(pid, 1, "claude.exe", $"C:\\Claude\\claude-code\\2.1.309\\claude.exe --output-format stream-json --verbose --input-format stream-json --model=x --resume={id}", 100 << 20, Now.AddHours(-startedHoursAgo));

    static ProcessInfo Child(int pid, int parent, double startedHoursAgo) => new(pid, parent, "node.exe", "node server.js", 50 << 20, Now.AddHours(-startedHoursAgo));

    static IReadOnlyList<IdleSession> Find(IReadOnlyList<ProcessInfo> procs, Dictionary<string, DateTime> writes) =>
        Sessions.FindIdle(new Snapshot(procs, 0, 0), TimeSpan.FromHours(2), id => writes.TryGetValue(id, out var w) ? w : null, Now);

    [Fact]
    public void A_session_nobody_wrote_in_for_hours_is_closed_with_the_servers_it_started_and_nothing_else()
    {
        var procs = new[]
        {
            Session(10, Old, 25), Child(11, 10, 25), Child(12, 11, 25),
            Session(20, Fresh, 25), Child(21, 20, 25),
            Child(30, 1, 25),
            Child(13, 10, 30), // PID 10's old number was reused: started before it, so not its child
        };
        var idle = Assert.Single(Find(procs, new() { [Old] = Now.AddHours(-13), [Fresh] = Now.AddMinutes(-5) }));
        Assert.Equal(Old, idle.Id);
        Assert.Equal([10, 11, 12], idle.Processes.Select(p => p.Pid));
        Assert.Equal(13, Math.Round(idle.Idle.TotalHours));
    }

    [Fact]
    public void A_session_reopened_after_its_last_message_counts_from_its_start()
    {
        Assert.Empty(Find([Session(10, Old, 1)], new() { [Old] = Now.AddHours(-20) }));
    }

    [Fact]
    public void Without_a_transcript_or_outside_the_desktop_app_nothing_is_closed()
    {
        var terminal = new ProcessInfo(40, 1, "claude.exe", $"claude --resume {Old}", 100 << 20, Now.AddHours(-30));
        Assert.Empty(Find([Session(10, Old, 30), terminal], []));
        Assert.Empty(Find([terminal], new() { [Old] = Now.AddHours(-20) }));
    }

    [Fact]
    public void A_background_session_is_closed_with_its_servers_and_its_terminal_host_last()
    {
        const string exe = @"C:\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe";
        ProcessInfo Claude(int pid, int parent, string args, double hoursAgo, long privateMB = 0) =>
            new(pid, parent, "claude.exe", $"{exe} {args}", 10 << 20, Now.AddHours(-hoursAgo), PrivateBytes: privateMB << 20);
        var procs = new[]
        {
            Claude(1, 0, @"daemon run --json-path C:\daemon.json", 9),
            Claude(50, 1, $"--bg-pty-host pipe-24e2bb86 80 24 -- {exe} --resume {Old} --remote-control", 8, 150),
            Claude(51, 50, $"--resume {Old} --remote-control --permission-mode default", 8, 900),
            Child(52, 51, 8),
            Claude(60, 1, $"--bg-pty-host pipe-44fbcd70 200 50 -- {exe} --session-id {Fresh} -n \"x\" \"do --resume {Old} now\"", 8),
            Claude(61, 60, $"--session-id {Fresh} -n \"x\" \"do --resume {Old} now\"", 8), // the id is the flag's, not the one in the prompt
        };
        var idle = Assert.Single(Find(procs, new() { [Old] = Now.AddHours(-3), [Fresh] = Now.AddMinutes(-10) }));
        Assert.Equal(Old, idle.Id);
        Assert.Equal([51, 52, 50], idle.Processes.Select(p => p.Pid));
        Assert.Equal((900L + 50 + 150) << 20, idle.Bytes); // what it holds, not the 10 MB left in RAM after a trim

        // --resume with the transcript's path instead of the id
        var byPath = new[] { procs[0], Claude(70, 1, "--bg-pty-host pipe 80 24 -- x", 8), Claude(71, 70, $@"--resume C:\Users\me\.claude\projects\p\{Old}.jsonl", 8) };
        Assert.Equal(Old, Assert.Single(Find(byPath, new() { [Old] = Now.AddHours(-3) })).Id);
    }

    [Fact]
    public void Claudes_own_record_wins_a_busy_session_stays_and_a_cleared_one_is_judged_by_its_new_transcript()
    {
        var procs = new[] { Session(10, Old, 25), Session(20, Old, 25) };
        var writes = new Dictionary<string, DateTime> { [Old] = Now.AddHours(-13), [Fresh] = Now.AddMinutes(-5) };
        IReadOnlyList<IdleSession> With(Func<ProcessInfo, Sessions.State?> registered) =>
            Sessions.FindIdle(new Snapshot(procs, 0, 0), TimeSpan.FromHours(2), id => writes.TryGetValue(id, out var w) ? w : null, Now, registered);

        Assert.Equal([20], With(p => p.Pid == 10 ? new(Old, Busy: true) : null).Select(s => s.Processes[0].Pid)); // 10 runs a long build
        Assert.Equal([20], With(p => p.Pid == 10 ? new(Fresh, Busy: false) : null).Select(s => s.Processes[0].Pid)); // 10 was /clear-ed: it writes to Fresh now
    }

    [Fact]
    public void A_session_without_an_id_on_its_command_line_is_found_through_Claudes_own_record()
    {
        var p = new ProcessInfo(10, 1, "claude.exe", "claude.exe --output-format stream-json --verbose --input-format stream-json --model=x", 100 << 20, Now.AddHours(-25));
        IReadOnlyList<IdleSession> With(Sessions.State? state, double wroteHoursAgo = 13) =>
            Sessions.FindIdle(new Snapshot([p, Child(11, 10, 25)], 0, 0), TimeSpan.FromHours(2), id => id == Old ? Now.AddHours(-wroteHoursAgo) : null, Now, _ => state);

        var idle = Assert.Single(With(new(Old, Busy: false, "claude-desktop")));
        Assert.Equal(Old, idle.Id);
        Assert.Equal([10, 11], idle.Processes.Select(x => x.Pid));

        Assert.Empty(With(new(Old, Busy: true, "claude-desktop")));
        Assert.Empty(With(new(Old, Busy: false, "claude-desktop"), wroteHoursAgo: 0.5));
        Assert.Empty(With(new(Old, Busy: false))); // nobody says it is the desktop app's
        Assert.Empty(With(null));
    }

    [Fact]
    public void A_session_another_app_runs_is_never_closed()
    {
        var writes = Now.AddHours(-13);
        IReadOnlyList<IdleSession> With(string? entrypoint) =>
            Sessions.FindIdle(new Snapshot([Session(10, Old, 25)], 0, 0), TimeSpan.FromHours(2), _ => writes, Now, _ => new(Old, Busy: false, entrypoint));

        Assert.Empty(With("sdk-ts"));
        Assert.Single(With("claude-desktop"));
        Assert.Single(With(null)); // an older Claude Code doesn't say
    }
}
