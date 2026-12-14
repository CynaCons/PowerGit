using Microsoft.Data.Sqlite;
using Xunit;

namespace PowerGit.Engine.Tests;

/// <summary>
///  v0.23.0, owner: "I want to understand how a feature works ... the agent can
///  show me code snippets one after the other with a bit of an explanation".
///  A walkthrough is an agent review of kind "walkthrough": steps pinned to a
///  commit, every reference checked when it arrives, questions on steps, and
///  drift against HEAD judged on the lit lines only.
/// </summary>
public sealed class WalkthroughTests
{
    private const string Client = """
        import { SESSION } from "./session"

        const RETRIES = 3

        export async function call(req) {
          const res = await fetch(req.path)
          if (res.status === 503 && req.retry !== false) {
            return call(req)
          }
          return res.json()
        }
        """;

    private static TempRepo Repo()
    {
        TempRepo repo = new();
        repo.Write("web/client.ts", Client + "\n");
        repo.Write("server/pay.ts", "export function pay(id) {\n  return charge(id)\n}\n");
        repo.StageAndCommit("payments");
        return repo;
    }

    private static GitHost Host(TempRepo repo, string? board = null)
    {
        GitHost host = new();
        host.Open(repo.Dir);
        host.BoardPath = board ?? Path.Combine(Path.GetTempPath(), $"pg-none-{Guid.NewGuid():N}", "board.db");
        return host;
    }

    private static WalkthroughStepRequest Code(string title, string file, int a, int b, string body = "Because.", string? anchor = null,
        int[][]? focus = null, WalkthroughCalloutDto[]? callouts = null, string? actor = null, WalkthroughEdgeDto? edge = null) =>
        new(title, body, null, actor, edge, file, [a, b], focus, anchor, callouts, null);

    private static WalkthroughRequest Request(params WalkthroughStepRequest[] steps) =>
        new("How paying works", "How does paying work?", "The client calls pay, which charges once.", "claude", null, ["Browser", "Server"], steps);

    [Fact]
    public void Open_pins_the_commit_reads_the_lines_from_git_and_numbers_the_steps()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        AgentReviewDto session = host.CreateWalkthrough(Request(
            Code("Retries skip payments", "web/client.ts", 5, 11, "Retries are off for [[s2]].", "export async function call", [[7, 9]],
                [new(7, "Only a 503 retries.")], "Browser"),
            Code("The server charges", "server/pay.ts", 1, 3, actor: "Server", edge: new("Browser", "Server", "POST /pay"))));

        Assert.Equal(GitHost.WalkthroughKind, session.Kind);
        Assert.Equal("notify", session.Mode);
        WalkthroughDto walk = GitHost.WalkthroughOf(session)!;
        Assert.Equal(repo.Output("rev-parse", "HEAD").Trim(), walk.At);
        Assert.Equal(["s1", "s2"], walk.Steps.Select(s => s.Id));
        WalkthroughStepDto first = walk.Steps[0];
        Assert.Equal("code", first.Kind);
        Assert.Equal(repo.Output("rev-parse", "HEAD:web/client.ts").Trim(), first.Blob);
        Assert.Equal("  if (res.status === 503 && req.retry !== false) {\n    return call(req)\n  }", first.FocusText);
        Assert.Equal(3, walk.NextStep);
        // The inbox counts steps and shows it unread.
        AgentReviewSummaryDto row = Assert.Single(host.ListAgentReviews().Sessions);
        Assert.Equal(2, row.FileCount);
        Assert.Equal(1, host.ListAgentReviews().Badge);
        Assert.Equal("", repo.Output("status", "--porcelain"));
    }

    [Theory]
    [InlineData("web/nope.ts", 1, 2, null, "does not exist at")]
    [InlineData("web/client.ts", 5, 99, null, "out of range")]
    [InlineData("web/client.ts", 3, 1, null, "not a range")]
    [InlineData("web/client.ts", 1, 3, "call", "it must be unique")]
    [InlineData("web/client.ts", 1, 3, "nowhere", "is not in")]
    public void A_bad_reference_refuses_the_whole_walkthrough(string file, int a, int b, string? anchor, string reason)
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(Code("Fine", "server/pay.ts", 1, 2), Code("Bad", file, a, b, anchor: anchor))));
        Assert.StartsWith("step s2:", ex.Message);
        Assert.Contains(reason, ex.Message);
        Assert.Empty(host.ListAgentReviews().Sessions);
    }

    [Fact]
    public void Binary_lfs_minified_and_unknown_links_are_refused()
    {
        using TempRepo repo = Repo();
        repo.Write("bin.dat", "a\0b\n");
        repo.Write("big.lfs", "version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 12\n");
        repo.Write("min.js", new string('x', 1200) + "\n");
        repo.StageAndCommit("assets");
        GitHost host = Host(repo);
        Assert.Contains("binary", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Code("B", "bin.dat", 1, 1)))).Message);
        Assert.Contains("LFS", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Code("L", "big.lfs", 1, 1)))).Message);
        Assert.Contains("minified", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Code("M", "min.js", 1, 1)))).Message);
        Assert.Contains("[[s9]] names no step", Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(Code("R", "server/pay.ts", 1, 2, "See [[s9]].")))).Message);
        Assert.Contains("not one of the walkthrough's actors", Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(Code("A", "server/pay.ts", 1, 2, actor: "Mars")))).Message);
        Assert.Contains("callout line 9", Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(Code("C", "server/pay.ts", 1, 2, callouts: [new(9, "x")])))).Message);
    }

    [Fact]
    public void Call_steps_need_a_request_or_response_and_code_fields_belong_to_code()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        WalkthroughStepRequest call = new("One call", "On the wire.", "call", null, null, null, null, null, null, null,
            new("POST /pay", [new("200", "{ \"ok\": true }")], "npm test", "http"));
        AgentReviewDto session = host.CreateWalkthrough(Request(call));
        WalkthroughStepDto step = GitHost.WalkthroughOf(session)!.Steps[0];
        Assert.Equal("npm test", step.Call!.Source);
        Assert.Contains("needs call", Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(call with { Call = null }))).Message);
        Assert.Contains("only a code step", Assert.Throws<InvalidOperationException>(() =>
            host.CreateWalkthrough(Request(call with { File = "server/pay.ts" }))).Message);
    }

    [Fact]
    public void Steps_are_added_inserted_updated_and_removed_by_id()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        AgentReviewDto session = host.CreateWalkthrough(Request(Code("One", "server/pay.ts", 1, 3)) with { Done = false });
        host.ResolveAgentReview(session.Id, new("ack", null, null));
        session = host.AddWalkthroughSteps(session.Id, new(null, [Code("Three", "web/client.ts", 1, 1)], null, null));
        Assert.True(session.Unread);
        session = host.AddWalkthroughSteps(session.Id, new("s1", [Code("Two", "web/client.ts", 3, 3, "After [[s1]].")], null, true));
        WalkthroughDto walk = GitHost.WalkthroughOf(session)!;
        Assert.Equal(["s1", "s3", "s2"], walk.Steps.Select(s => s.Id));
        Assert.True(walk.Done);
        Assert.Equal(3, Assert.Single(host.ListAgentReviews().Sessions).FileCount);

        session = host.UpdateWalkthroughStep(session.Id, "s3", new(Code("Two, better", "web/client.ts", 5, 6, "After [[s1]].")));
        Assert.Equal("Two, better", GitHost.WalkthroughOf(session)!.Steps[1].Title);
        // s3 links to s1: removing s1 would orphan the link.
        Assert.Contains("[[s1]] names no step", Assert.Throws<InvalidOperationException>(() => host.RemoveWalkthroughStep(session.Id, "s1")).Message);
        session = host.RemoveWalkthroughStep(session.Id, "s2");
        Assert.Equal(["s1", "s3"], GitHost.WalkthroughOf(session)!.Steps.Select(s => s.Id));
        // Ids are never reused.
        session = host.AddWalkthroughSteps(session.Id, new(null, [Code("Four", "server/pay.ts", 2, 2)], null, null));
        Assert.Equal("s4", GitHost.WalkthroughOf(session)!.Steps[^1].Id);
    }

    [Fact]
    public async Task A_question_wakes_the_waiting_agent_and_the_answer_lands_under_the_step()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        AgentReviewDto session = host.CreateWalkthrough(Request(Code("One", "server/pay.ts", 1, 3)));
        AgentReviewWaitDto idle = await host.WaitWalkthrough(session.Id, 1_000, CancellationToken.None);
        Assert.True(idle.TimedOut);

        Task<AgentReviewWaitDto> waiting = host.WaitWalkthrough(session.Id, 30_000, CancellationToken.None);
        AgentReviewThreadDto q = host.AskWalkthrough(session.Id, new("s1", "Can it charge twice?"));
        AgentReviewWaitDto woke = await waiting;
        Assert.False(woke.TimedOut);
        Assert.Equal([q.Id], GitHost.OpenWalkthroughQuestions(woke.Session).Select(t => t.Id));
        Assert.Equal(("walkthrough", "s1"), (q.Path, q.Line));

        session = host.AnswerWalkthrough(session.Id, q.Id, null, "No: the key is per click.");
        Assert.Empty(GitHost.OpenWalkthroughQuestions(session));
        Assert.Equal("claude", session.Comments![0].Replies[0].Author);
        // An answered question added as steps is marked on them.
        session = host.AddWalkthroughSteps(session.Id, new("s1", [Code("The key", "server/pay.ts", 2, 2)], q.Id, null));
        Assert.Equal(q.Id, GitHost.WalkthroughOf(session)!.Steps[1].AddedFor);
    }

    [Fact]
    public void Drift_is_judged_on_the_lit_lines_moved_or_changed()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        AgentReviewDto session = host.CreateWalkthrough(Request(
            Code("Retry", "web/client.ts", 5, 11, focus: [[7, 9]]),
            Code("Charge", "server/pay.ts", 1, 3),
            Code("Constant", "web/client.ts", 3, 3)));
        Assert.All(GitHost.WalkthroughOf(host.WithWalkthroughState(session))!.Steps, s => Assert.Equal("unchanged", s.Drift));

        // Two lines above the retry: it moved. The constant changed. pay.ts is untouched.
        repo.Write("web/client.ts", "// header\n// more\n" + Client.Replace("RETRIES = 3", "RETRIES = 5") + "\n");
        repo.StageAndCommit("edit client");
        WalkthroughDto walk = GitHost.WalkthroughOf(host.WithWalkthroughState(host.GetAgentReview(session.Id)!))!;
        Assert.Equal(["moved", "unchanged", "changed"], walk.Steps.Select(s => s.Drift));
        Assert.Equal([9, 11], walk.Steps[0].HeadLines!);
        Assert.False(walk.AtGone);
    }

    [Fact]
    public void Files_come_whole_or_as_a_window_and_the_position_marks_it_read()
    {
        using TempRepo repo = Repo();
        repo.Write("long.ts", string.Join('\n', Enumerable.Range(1, 4000).Select(i => $"line {i}")) + "\n");
        repo.StageAndCommit("long");
        GitHost host = Host(repo);
        AgentReviewDto session = host.CreateWalkthrough(Request(Code("Short", "server/pay.ts", 1, 3), Code("Deep", "long.ts", 2000, 2010)));
        WalkthroughFilesDto files = host.WalkthroughFiles(session.Id);
        WalkthroughFileDto pay = files.Files.Single(f => f.Path == "server/pay.ts");
        Assert.Equal((1, 3, false), (pay.Start, pay.Total, pay.Truncated));
        WalkthroughFileDto deep = files.Files.Single(f => f.Path == "long.ts");
        Assert.Equal((1800, 4000, true), (deep.Start, deep.Total, deep.Truncated));
        Assert.StartsWith("line 1800\n", deep.Text);

        session = host.SetWalkthroughPosition(session.Id, "s1");
        Assert.True(session.Unread);
        session = host.SetWalkthroughPosition(session.Id, "s2");
        Assert.False(session.Unread);
        Assert.Equal("s2", GitHost.WalkthroughOf(session)!.Position);
    }

    [Fact]
    public void With_a_board_questions_are_posted_and_the_agents_answer_is_copied_back()
    {
        using TempRepo repo = Repo();
        string board = Path.Combine(Path.GetTempPath(), $"pg-board-{Guid.NewGuid():N}", "board.db");
        Directory.CreateDirectory(Path.GetDirectoryName(board)!);
        try
        {
            using (SqliteConnection db = new($"Data Source={board};Pooling=False"))
            {
                db.Open();
                using SqliteCommand cmd = db.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE messages (id INTEGER PRIMARY KEY AUTOINCREMENT, channel TEXT NOT NULL, author TEXT NOT NULL, text TEXT NOT NULL, created REAL NOT NULL);
                    CREATE TABLE seen (reader TEXT NOT NULL, channel TEXT NOT NULL, last_id INTEGER NOT NULL, updated REAL NOT NULL, PRIMARY KEY (reader, channel));
                    """;
                cmd.ExecuteNonQuery();
            }
            GitHost host = Host(repo, board);
            AgentReviewDto session = host.CreateWalkthrough(Request(Code("One", "server/pay.ts", 1, 3)));
            Assert.NotNull(session.Board);
            AgentReviewThreadDto q = host.AskWalkthrough(session.Id, new("s1", "Why charge here?"));
            List<PowerChannel.Message> posts = PowerChannel.Open(board).Board!.Read(session.Board!, 0);
            Assert.StartsWith("Walkthrough opened", posts[0].Text);
            Assert.Equal($"{q.Id} · step 1 (s1) · One\nWhy charge here?", posts[^1].Text);

            PowerChannel.Open(board).Board!.Post("claude", session.Board!, $"{q.Id}: It is the only place that talks to the provider.");
            host.GetAgentReviewBoard(session.Id, 0);
            host.GetAgentReviewBoard(session.Id, 0);
            AgentReviewThreadDto answered = host.GetAgentReview(session.Id)!.Comments!.Single();
            Assert.Equal("It is the only place that talks to the provider.", Assert.Single(answered.Replies).Body);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Path.GetDirectoryName(board)!, true);
        }
    }
}
