using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PowerGit.Engine.Mcp;
using Xunit;

namespace PowerGit.Engine.Tests;

public sealed class McpHostTests
{
    [Fact]
    public void Endpoint_override_is_the_full_endpoint()
    {
        string? previous = Environment.GetEnvironmentVariable(McpEndpoint.EnvironmentVariable);
        try
        {
            string expected = OperatingSystem.IsWindows() ? @"\\.\pipe\PowerGit.mcp.test.override" : Path.Combine(Path.GetTempPath(), "powergit-override.sock");
            Environment.SetEnvironmentVariable(McpEndpoint.EnvironmentVariable, expected);
            Assert.Equal(expected, McpEndpoint.Resolve());
        }
        finally { Environment.SetEnvironmentVariable(McpEndpoint.EnvironmentVariable, previous); }
    }

    [Fact]
    public async Task Initialize_and_tools_list_name_the_protocol_and_five_tools()
    {
        await using Harness h = await Harness.Start();
        await using Client c = await h.Connect();
        JsonElement init = await c.Call("initialize", new { protocolVersion = "wat" });
        Assert.Equal("2025-06-18", init.GetProperty("protocolVersion").GetString());
        Assert.Equal("powergit", init.GetProperty("serverInfo").GetProperty("name").GetString());
        JsonElement tools = await c.Call("tools/list", new { });
        Assert.Equal(McpTools.Names.Order(), tools.GetProperty("tools").EnumerateArray().Select(x => x.GetProperty("name").GetString()).Order());
        // Owner: "agents should be encouraged to structure their text, maybe with markdown format. Now it's just a blob of text."
        JsonElement open = tools.GetProperty("tools").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "agent_review_open");
        JsonElement revise = tools.GetProperty("tools").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "agent_review_revise");
        Assert.Contains("why: Markdown", open.GetProperty("description").GetString());
        Assert.Contains("note and each reply body: Markdown", revise.GetProperty("description").GetString());
        Assert.Contains("Markdown", open.GetProperty("inputSchema").GetProperty("properties").GetProperty("why").GetProperty("description").GetString());
        Assert.Contains("Markdown", revise.GetProperty("inputSchema").GetProperty("properties").GetProperty("note").GetProperty("description").GetString());
    }

    [Fact]
    public async Task A_walkthrough_opens_answers_and_refuses_bad_steps_over_mcp()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        h.Repo.Write("pay.ts", "export function pay(id) {\n  return charge(id)\n}\n");
        h.Repo.StageAndCommit("pay");
        JsonElement opened = await c.Tool("walkthrough_open", new
        {
            repo_path = h.Repo.Dir, title = "How paying works", answer = "pay charges once.", agent = "claude",
            steps = new object[]
            {
                new { title = "pay charges", body = "See [[s2]].", file = "pay.ts", lines = new[] { 1, 3 }, focus = new[] { new[] { 2, 2 } }, callouts = new[] { new { line = 2, body = "The one call." } } },
                new { title = "One call", body = "On the wire.", kind = "call", call = new { request = "POST /pay", responses = new[] { new { label = "200", body = "{}" } }, source = "npm test" } },
            },
        });
        string id = opened.GetProperty("walkthrough_id").GetString()!;
        Assert.Equal(["s1", "s2"], opened.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Equal("unchanged", opened.GetProperty("steps")[0].GetProperty("drift").GetString());

        h.Host.AskWalkthrough(id, new("s1", "Why here?"));
        JsonElement waited = await c.Tool("walkthrough_wait", new { repo_path = h.Repo.Dir, walkthrough_id = id, timeout_ms = 1000 });
        Assert.False(waited.GetProperty("timed_out").GetBoolean());
        JsonElement question = waited.GetProperty("questions")[0];
        Assert.True(question.GetProperty("open").GetBoolean());
        JsonElement answered = await c.Tool("walkthrough_answer", new { repo_path = h.Repo.Dir, walkthrough_id = id, question = question.GetProperty("id").GetString(), body = "Because." });
        Assert.False(answered.GetProperty("questions")[0].GetProperty("open").GetBoolean());

        JsonElement bad = await c.Call("tools/call", new { name = "walkthrough_add_steps", arguments = new { repo_path = h.Repo.Dir, walkthrough_id = id, steps = new[] { new { title = "x", body = "y", file = "pay.ts", lines = new[] { 2, 9 } } } } });
        Assert.True(bad.GetProperty("isError").GetBoolean());
        Assert.Contains("step s3: pay.ts has 3 lines", bad.GetProperty("content")[0].GetProperty("text").GetString());

        JsonElement closed = await c.Tool("walkthrough_close", new { repo_path = h.Repo.Dir, walkthrough_id = id });
        Assert.NotEqual(JsonValueKind.Null, closed.GetProperty("closed_at").ValueKind);
    }

    [Fact]
    public async Task Open_list_and_get_return_a_clean_persisted_session()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        JsonElement opened = await c.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", files = new[] { new { path = "f.txt", status = "M", patch = "@@ -1 +1,2 @@\n a\n+b\n" } } });
        string id = opened.GetProperty("review_id").GetString()!;
        Assert.True(File.Exists(Path.Combine(h.Repo.Dir, GitHost.AgentReviewsDirectory, id + ".json")));
        Assert.Equal("", h.Repo.Output("status", "--porcelain"));
        JsonElement listed = await c.Tool("agent_review_list", new { repo_path = h.Repo.Dir });
        Assert.Single(listed.GetProperty("sessions").EnumerateArray());
        Assert.Equal("pending", (await c.Tool("agent_review_get", new { repo_path = h.Repo.Dir, review_id = id })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Wait_times_out_pending_and_wakes_with_comments_and_markdown()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        JsonElement opened = await c.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", files = new[] { new { path = "f.txt", patch = "@@ -1 +1,2 @@\n a\n+b\n" } } });
        string id = opened.GetProperty("review_id").GetString()!;
        JsonElement timed = await c.Tool("agent_review_wait", new { repo_path = h.Repo.Dir, review_id = id, timeout_ms = 1000 });
        Assert.True(timed.GetProperty("timed_out").GetBoolean()); Assert.Equal("pending", timed.GetProperty("status").GetString());
        Task<JsonElement> waiting = c.Tool("agent_review_wait", new { repo_path = h.Repo.Dir, review_id = id, timeout_ms = 10000 });
        GitHost host = h.Host;
        host.WriteReview(id, "{\"reviewed\":1,\"changed\":1,\"files\":{\"f.txt\":{\"lines\":{},\"comments\":[{\"line\":\"+2\",\"text\":\"needs a guard\"}]}}}");
        host.ResolveAgentReview(id, new("request_changes", "fix", null));
        JsonElement result = await waiting.WaitAsync(TimeSpan.FromSeconds(15));
        // v0.21.1: "request changes" sends round 1 back; the review stays open, the agent's turn.
        Assert.Equal("pending", result.GetProperty("status").GetString());
        Assert.Equal("agent", result.GetProperty("turn").GetString());
        Assert.Equal("needs a guard", result.GetProperty("comments")[0].GetProperty("body").GetString());
        Assert.Contains("f.txt", result.GetProperty("export_markdown").GetString());
        Assert.Contains("needs a guard", result.GetProperty("export_markdown").GetString());
    }

    [Fact]
    public async Task Revise_opens_round_two_with_replies_and_wait_returns_verdicts()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        JsonElement opened = await c.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", agent = "auth-fix", files = new[] { new { path = "f.txt", patch = "@@ -1 +1,2 @@\n a\n+b\n" } } });
        string id = opened.GetProperty("review_id").GetString()!;
        Assert.Equal((1, "user"), (opened.GetProperty("round").GetInt32(), opened.GetProperty("turn").GetString()));
        Assert.Equal("h1", opened.GetProperty("changes")[0].GetProperty("id").GetString());
        h.Host.WriteReview(id, "{\"files\":{\"f.txt\":{\"lines\":{\"+2\":\"rejected\"},\"comments\":[{\"line\":\"+2\",\"text\":\"not b\"}]}}}");
        Task<JsonElement> waiting = c.Tool("agent_review_wait", new { repo_path = h.Repo.Dir, review_id = id, timeout_ms = 10000 });
        h.Host.SendAgentReviewRound(id, "one thing");
        JsonElement back = await waiting.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("reject", back.GetProperty("changes")[0].GetProperty("verdict").GetString());
        Assert.Equal("one thing", back.GetProperty("note").GetString());
        JsonElement two = await c.Tool("agent_review_revise", new { repo_path = h.Repo.Dir, review_id = id, note = "now c", replies = new[] { new { comment = "c1", body = "done" } }, files = new[] { new { path = "f.txt", patch = "@@ -1 +1,2 @@\n a\n+c\n" } } });
        Assert.Equal((2, "user"), (two.GetProperty("round").GetInt32(), two.GetProperty("turn").GetString()));
        Assert.Equal("revised", two.GetProperty("changes")[0].GetProperty("origin").GetString());
        Assert.Equal("done", two.GetProperty("comments")[0].GetProperty("replies")[0].GetProperty("body").GetString());
        JsonElement first = await c.Tool("agent_review_get", new { repo_path = h.Repo.Dir, review_id = id, round = 1 });
        Assert.Equal(1, first.GetProperty("round").GetInt32());
    }

    // v0.21.14: a second agent reviews the round beside the owner.
    [Fact]
    public async Task A_reviewer_reads_the_patches_comments_and_replies()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        JsonElement opened = await c.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", agent = "auth-fix", files = new[] { new { path = "f.txt", patch = "@@ -1 +1,2 @@\n a\n+b\n" } } });
        string id = opened.GetProperty("review_id").GetString()!;
        Assert.Equal(JsonValueKind.Null, opened.GetProperty("files").ValueKind);
        JsonElement read = await c.Tool("agent_review_get", new { repo_path = h.Repo.Dir, review_id = id, patches = true });
        Assert.Contains("+b", read.GetProperty("files")[0].GetProperty("patch").GetString());

        JsonElement said = await c.Tool("agent_review_comment", new { repo_path = h.Repo.Dir, review_id = id, reviewer = "codex-review", file = "f.txt", line = "+2", body = "why b?" });
        Assert.Equal(("c1", "codex-review"), (said.GetProperty("id").GetString(), said.GetProperty("author").GetString()));
        JsonElement replied = await c.Tool("agent_review_comment", new { repo_path = h.Repo.Dir, review_id = id, reviewer = "gemini", reply_to = "c1", body = "agreed" });
        Assert.Equal("gemini", replied.GetProperty("replies")[0].GetProperty("author").GetString());
        JsonElement all = await c.Tool("agent_review_get", new { repo_path = h.Repo.Dir, review_id = id });
        Assert.Equal("codex-review", all.GetProperty("comments")[0].GetProperty("author").GetString());
    }

    // v0.22.0: a branch plan over MCP: previewed, opened, waited on and read back.
    [Fact]
    public async Task A_branch_plan_is_previewed_opened_and_read_back()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        string branch = h.Repo.Output("branch", "--show-current").Trim();
        var steps = new object[]
        {
            new { op = "branch", name = "topic", from = branch },
            new { op = "commit", on = "topic", subject = "topic work", files = new[] { "t.txt" } },
            new { op = "merge", from = "topic", into = branch },
        };
        JsonElement preview = await c.Tool("branch_plan_preview", new { repo_path = h.Repo.Dir, steps });
        Assert.Equal(["ok", "unknown", "ok"], preview.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("result").GetString()));
        Assert.Contains(preview.GetProperty("branches_after").EnumerateArray(), b => b.GetProperty("name").GetString() == "topic");

        JsonElement opened = await c.Tool("branch_plan_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Topic", agent = "planner", steps, explanations = new[] { new { step = 2, body = "one commit" } } });
        string id = opened.GetProperty("plan_id").GetString()!;
        Assert.Equal((1, "user"), (opened.GetProperty("round").GetInt32(), opened.GetProperty("turn").GetString()));
        Assert.Equal(2, opened.GetProperty("comments")[0].GetProperty("step").GetInt32());
        JsonElement timed = await c.Tool("branch_plan_wait", new { repo_path = h.Repo.Dir, plan_id = id, timeout_ms = 1000 });
        Assert.True(timed.GetProperty("timed_out").GetBoolean());
        h.Host.ResolveAgentReview(id, new("approve", null, null));
        JsonElement got = await c.Tool("branch_plan_get", new { repo_path = h.Repo.Dir, plan_id = id });
        Assert.Equal("approved", got.GetProperty("status").GetString());
        Assert.False(got.GetProperty("steps")[0].GetProperty("done").GetBoolean());
        JsonElement pr = await c.Tool("branch_plan_pr", new { repo_path = h.Repo.Dir, plan_id = id, branch = "topic", id = "PR-17", url = "https://bitbucket.example.com/pull-requests/17", state = "open", into = branch });
        JsonElement label = Assert.Single(pr.GetProperty("prs").EnumerateArray());
        Assert.Equal(("topic", "PR-17"), (label.GetProperty("branch").GetString(), label.GetProperty("id").GetString()));
        JsonElement bad = await c.Raw("tools/call", new { name = "branch_plan_open", arguments = new { repo_path = h.Repo.Dir, mode = "wait", title = "Bad", steps = new[] { new { op = "merge", from = "nope", into = branch } } } }, result: true);
        Assert.True(bad.GetProperty("isError").GetBoolean());
        Assert.Contains("step 1 cannot run", bad.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Unknown_method_is_minus_32601_and_second_connection_pings_while_first_waits()
    {
        await using Harness h = await Harness.Start(); await using Client first = await h.Connect(); await using Client second = await h.Connect();
        JsonElement error = await first.Raw("nope", new { }, result: false);
        Assert.Equal(-32601, error.GetProperty("code").GetInt32());
        JsonElement opened = await first.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", files = new[] { new { path = "f.txt", patch = "+b" } } });
        Task<JsonElement> waiting = first.Tool("agent_review_wait", new { repo_path = h.Repo.Dir, review_id = opened.GetProperty("review_id").GetString(), timeout_ms = 10000 });
        await second.Call("ping", new { }).WaitAsync(TimeSpan.FromSeconds(15));
        h.Host.ResolveAgentReview(opened.GetProperty("review_id").GetString()!, new("approve", null, null));
        await waiting.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Stop_expires_pending_wait_sessions_as_host_gone()
    {
        await using Harness h = await Harness.Start(); await using Client c = await h.Connect();
        JsonElement opened = await c.Tool("agent_review_open", new { repo_path = h.Repo.Dir, mode = "wait", title = "Guard", files = new[] { new { path = "f.txt", patch = "+b" } } });
        string id = opened.GetProperty("review_id").GetString()!;
        await h.Stop();
        AgentReviewDto session = h.Host.GetAgentReview(id)!;
        Assert.Equal("expired", session.Status); Assert.Equal("host_gone", session.Reason);
    }

    [Fact]
    public void Review_markdown_orders_marks_and_includes_context()
    {
        AgentReviewDto session = new(1, new string('a', 40), "wait", "Guard", "", null, "main", "a", "b", false, [new("f.txt", "M", null)], "pending", true, "", "", null, null, null);
        string review = "{\"reviewed\":2,\"changed\":3,\"files\":{\"f.txt\":{\"lines\":{\"+2\":\"rejected\"},\"comments\":[{\"line\":\"+2\",\"text\":\"needs a guard\"}]}}}";
        string text = ReviewMarkdown.Render(session, review, new Dictionary<string, string> { ["f.txt"] = "@@ -1 +1,2 @@\n a\n+b\n" });
        Assert.Contains("2 / 3 lines reviewed · 1 rejected · 1 comments", text);
        Assert.Contains("**+2** — rejected and comment", text); Assert.Contains("> needs a guard", text); Assert.Contains("+b", text);
    }

    private sealed class Harness : IAsyncDisposable
    {
        public TempRepo Repo { get; } = new(); public RepoRegistry Registry { get; } = new(); public McpHost Server { get; }
        public GitHost Host => Registry.Get(Registry.Open(Repo.Dir).Id)!;
        private readonly string _endpoint; private bool _stopped;
        private Harness(string endpoint) { _endpoint = endpoint; Server = new(Registry, endpoint, "test"); }
        public static async Task<Harness> Start()
        {
            string endpoint = OperatingSystem.IsWindows() ? $@"\\.\pipe\PowerGit.mcp.test.{Guid.NewGuid():N}" : Path.Combine(Path.GetTempPath(), "powergit-mcp-" + Guid.NewGuid().ToString("N"), "mcp.sock");
            Harness value = new(endpoint); await value.Server.StartAsync(CancellationToken.None); return value;
        }
        public async Task<Client> Connect() => await Client.Connect(_endpoint);
        public async Task Stop() { if (!_stopped) { await Server.StopAsync(CancellationToken.None); _stopped = true; } }
        public async ValueTask DisposeAsync() { await Stop(); Repo.Dispose(); }
    }

    private sealed class Client(Stream stream) : IAsyncDisposable
    {
        private readonly StreamReader _reader = new(stream, Encoding.UTF8, false, 4096, true);
        private readonly StreamWriter _writer = new(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true, NewLine = "\n" };
        private int _id;
        public static async Task<Client> Connect(string endpoint)
        {
            if (OperatingSystem.IsWindows()) { NamedPipeClientStream pipe = new(".", McpEndpoint.PipeName(endpoint), PipeDirection.InOut, PipeOptions.Asynchronous); await pipe.ConnectAsync(2000); return new(pipe); }
            Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint)); return new(new NetworkStream(socket, true));
        }
        public Task<JsonElement> Call(string method, object args) => Raw(method, args, true);
        public async Task<JsonElement> Tool(string name, object args)
        {
            JsonElement result = await Call("tools/call", new { name, arguments = args });
            Assert.False(result.TryGetProperty("isError", out JsonElement failed) && failed.GetBoolean(), result.ToString());
            return result.GetProperty("structuredContent");
        }
        public async Task<JsonElement> Raw(string method, object args, bool result)
        {
            int id = Interlocked.Increment(ref _id);
            await _writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = args }));
            using JsonDocument doc = JsonDocument.Parse((await _reader.ReadLineAsync())!);
            return doc.RootElement.GetProperty(result ? "result" : "error").Clone();
        }
        // A failed assertion leaves a request in flight; disposing the writer
        // then throws "stream in use" and would hide the assertion (CI run
        // 35375085756). The stream goes first, the wrappers follow quietly.
        public ValueTask DisposeAsync()
        {
            try { stream.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            try { _writer.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            try { _reader.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            return ValueTask.CompletedTask;
        }
    }
}
