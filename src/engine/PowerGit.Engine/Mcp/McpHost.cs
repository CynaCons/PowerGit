using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace PowerGit.Engine.Mcp;

public sealed class McpHost(RepoRegistry registry, string endpoint, string engineVersion) : IHostedService, IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Stream, byte> _connections = new();
    private readonly McpTools _tools = new(registry);
    private Task? _acceptLoop;
    private Socket? _socket;
    private NamedPipeServerStream? _firstPipe;
    private bool _hosting;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                _firstPipe = CreatePipe(first: true);
                _acceptLoop = AcceptPipes();
            }
            else
            {
                string directory = Path.GetDirectoryName(endpoint) ?? throw new InvalidOperationException("MCP socket needs a directory");
                Directory.CreateDirectory(directory);
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                if (File.Exists(endpoint)) RemoveStaleSocket(endpoint);
                _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                _socket.Bind(new UnixDomainSocketEndPoint(endpoint));
                _socket.Listen(128);
                File.SetUnixFileMode(endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                _acceptLoop = AcceptSockets();
            }
            _hosting = true;
            Console.Error.WriteLine($"[engine] mcp: hosting on {endpoint}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
        {
            Console.Error.WriteLine($"[engine] mcp: endpoint busy, not hosting ({ex.Message})");
            _firstPipe?.Dispose(); _firstPipe = null; _socket?.Dispose(); _socket = null;
        }
        return Task.CompletedTask;
    }

    private static void RemoveStaleSocket(string path)
    {
        using Socket probe = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            throw new IOException("another engine owns the socket");
        }
        catch (SocketException)
        {
            File.Delete(path);
        }
    }

    // Shutdown runs twice (the host's StopAsync, then the container's
    // DisposeAsync) and must never throw: a test factory's teardown or the
    // sidecar's exit is not the place for a disposed pipe to surface. Every
    // step is guarded on its own, and the stopping token source is never
    // disposed (a straggling read that asks it for a token would throw).
    private bool _stopped;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stopped) return;
        _stopped = true;
        foreach (GitHost host in registry.OpenHosts)
        {
            try { host.ExpireAgentReviews("host_gone"); }
            catch (Exception ex) { Console.Error.WriteLine($"[engine] mcp: could not expire the sessions of {host.Current?.Root}: {ex.Message}"); }
        }
        try { _stopping.Cancel(); } catch (ObjectDisposedException) { }
        try { _firstPipe?.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        try { _socket?.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        foreach (Stream connection in _connections.Keys)
        {
            try { connection.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
        if (_acceptLoop is not null) try { await _acceptLoop.WaitAsync(cancellationToken); } catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
        if (_hosting && !OperatingSystem.IsWindows()) try { File.Delete(endpoint); } catch (IOException) { }
        _hosting = false;
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreatePipe(bool first)
    {
        SecurityIdentifier owner = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("current user has no SID");
        PipeSecurity security = new(); security.SetOwner(owner);
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        PipeOptions options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0);
        return NamedPipeServerStreamAcl.Create(McpEndpoint.PipeName(endpoint), PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    [SupportedOSPlatform("windows")]
    private async Task AcceptPipes()
    {
        NamedPipeServerStream? waiting = _firstPipe;
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                await waiting!.WaitForConnectionAsync(_stopping.Token);
                NamedPipeServerStream connected = waiting;
                waiting = CreatePipe(first: false);
                _firstPipe = waiting;
                _ = Serve(connected);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { waiting?.Dispose(); }
    }

    private async Task AcceptSockets()
    {
        try
        {
            while (!_stopping.IsCancellationRequested) _ = Serve(new NetworkStream(await _socket!.AcceptAsync(_stopping.Token), ownsSocket: true));
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    private async Task Serve(Stream stream)
    {
        _connections.TryAdd(stream, 0);
        using (stream)
        using (StreamReader reader = new(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true))
        using (StreamWriter writer = new(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" })
        using (SemaphoreSlim writeGate = new(1, 1))
        {
            try
            {
                while (!_stopping.IsCancellationRequested && await reader.ReadLineAsync(_stopping.Token) is { } line)
                {
                    _ = HandleLine(line.TrimEnd('\r'), writer, writeGate);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            finally { _connections.TryRemove(stream, out _); }
        }
    }

    private async Task HandleLine(string line, StreamWriter writer, SemaphoreSlim writeGate)
    {
        string? response;
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                object?[] replies = await Task.WhenAll(document.RootElement.EnumerateArray().Select(Dispatch));
                object[] actual = [.. replies.Where(r => r is not null).Cast<object>()];
                response = actual.Length == 0 ? null : JsonSerializer.Serialize(actual, Json);
            }
            else response = JsonSerializer.Serialize(await Dispatch(document.RootElement), Json);
        }
        catch (JsonException) { response = JsonSerializer.Serialize(Error(null, -32700, "parse error"), Json); }
        catch (OperationCanceledException) { return; }
        if (response is null or "null") return;
        try
        {
            await writeGate.WaitAsync(_stopping.Token);
            try { await writer.WriteLineAsync(response.AsMemory(), _stopping.Token); }
            finally { writeGate.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private async Task<object?> Dispatch(JsonElement request)
    {
        JsonElement? id = request.TryGetProperty("id", out JsonElement idElement) ? idElement.Clone() : null;
        string method = request.TryGetProperty("method", out JsonElement methodElement) ? methodElement.GetString() ?? "" : "";
        if (id is null) return null;
        try
        {
            JsonElement parameters = request.TryGetProperty("params", out JsonElement p) ? p : default;
            object result = method switch
            {
                "initialize" => Initialize(parameters),
                "ping" => new { },
                "tools/list" => new { tools = ToolDescriptors() },
                "tools/call" => await ToolCall(parameters),
                "prompts/list" => new { prompts = Array.Empty<object>() },
                "resources/list" => new { resources = Array.Empty<object>() },
                _ => throw new MissingMethodException(method),
            };
            return new { jsonrpc = "2.0", id, result };
        }
        catch (MissingMethodException) { return Error(id, -32601, $"method not found: {method}"); }
        catch (Exception ex) { return Error(id, -32603, ex.Message); }
    }

    private object Initialize(JsonElement parameters)
    {
        string? requested = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("protocolVersion", out JsonElement p) ? p.GetString() : null;
        string protocol = requested is "2024-11-05" or "2025-03-26" or "2025-06-18" ? requested : "2025-06-18";
        return new { protocolVersion = protocol, capabilities = new { tools = new { } }, serverInfo = new { name = "powergit", version = engineVersion } };
    }

    private async Task<object> ToolCall(JsonElement parameters)
    {
        string name = parameters.GetProperty("name").GetString() ?? "";
        JsonElement args = parameters.TryGetProperty("arguments", out JsonElement value) ? value : JsonDocument.Parse("{}").RootElement;
        try
        {
            object payload = name switch
            {
                "agent_review_open" => _tools.Open(args, _stopping.Token),
                "agent_review_wait" => await _tools.Wait(args, _stopping.Token),
                "agent_review_get" => _tools.Get(args, _stopping.Token),
                "agent_review_list" => _tools.List(args),
                "agent_review_cancel" => _tools.Cancel(args, _stopping.Token),
                "agent_review_close" => _tools.Close(args, _stopping.Token),
                "agent_review_revise" => _tools.Revise(args, _stopping.Token),
                "agent_review_comment" => _tools.Comment(args),
                "branch_plan_preview" => _tools.PlanPreview(args),
                "branch_plan_open" => _tools.PlanOpen(args),
                "branch_plan_wait" => await _tools.PlanWait(args, _stopping.Token),
                "branch_plan_get" => _tools.PlanGet(args),
                "branch_plan_revise" => _tools.PlanRevise(args),
                "branch_plan_cancel" => _tools.PlanCancel(args),
                "branch_plan_pr" => _tools.PlanPr(args),
                "walkthrough_open" => _tools.WalkOpen(args),
                "walkthrough_add_steps" => _tools.WalkAdd(args),
                "walkthrough_update_step" => _tools.WalkUpdate(args),
                "walkthrough_remove_step" => _tools.WalkRemove(args),
                "walkthrough_answer" => _tools.WalkAnswer(args),
                "walkthrough_wait" => await _tools.WalkWait(args, _stopping.Token),
                "walkthrough_get" => _tools.WalkGet(args),
                "walkthrough_close" => _tools.WalkClose(args),
                _ => throw new InvalidOperationException($"unknown tool: {name}"),
            };
            string text = JsonSerializer.Serialize(payload, Json);
            return new { content = new[] { new { type = "text", text } }, structuredContent = payload };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new { content = new[] { new { type = "text", text = ex.Message } }, isError = true };
        }
    }

    private static object[] ToolDescriptors() => [
        Tool("agent_review_open", "Open a PowerGit agent review; round 1 is what the owner sees. explanations: justify changes on their lines (see the explanations property). Returns review_id, round, turn and board (the powerchannel channel to read for the owner's messages, or null). why: Markdown, shown to the owner: short paragraphs, `-` lists, `code`, fenced code blocks with a language.", ["repo_path", "mode", "title"], new { repo_path = S(), mode = S(), title = S(), why = new { type = "string", description = "Markdown shown to the owner: short paragraphs, lists and code." }, agent = S(), branch = S(), base_sha = S(), head_sha = S(), worktree = B(), files = new { type = "array", items = new { type = "object" } }, board = S(), explanations = new { type = "array", description = "Your explanations of changes, each on a line of this round's diff: {file, line: \"+12\" or \"-7\", body}. Each opens a conversation under its line that the owner and reviewer agents reply to; body: Markdown.", items = new { type = "object" } } }),
        Tool("agent_review_wait", "Wait until the owner sends the round back or closes the review; never auto-approves. Returns the round's changes with verdicts (accept, reject, mixed, undecided) and the comments.", ["repo_path", "review_id"], new { repo_path = S(), review_id = S(), timeout_ms = I() }),
        Tool("agent_review_get", "Get an agent review: a round (the latest by default) with each change's verdict and line ranges, and every comment with its id, author and replies. patches: true adds each file's patch, for a reviewer.", ["repo_path", "review_id"], new { repo_path = S(), review_id = S(), round = I(), patches = B() }),
        Tool("agent_review_comment", "Review someone else's agent review alongside the owner: comment on a line of the round the owner is reviewing (file, line \"+12\" for a new line or \"-7\" for a removed one), or reply in a comment's conversation (reply_to: \"c3\"). reviewer: your short name. A comment goes to the author with the round when the owner sends it; the owner may dismiss it. body: Markdown.", ["repo_path", "review_id", "reviewer", "body"], new { repo_path = S(), review_id = S(), reviewer = S(), file = S(), line = S(), reply_to = S(), body = new { type = "string", description = "Markdown shown to the owner and the author." } }),
        Tool("agent_review_revise", "Open the next round of a review from the worktree as it is now (or head_sha, or files with patches), with a reply per comment answered: replies = [{comment: \"c1\", body}], and explanations of the new round's changes. note and each reply body: Markdown, shown to the owner: short paragraphs, `-` lists, `code`, fenced code blocks with a language.", ["repo_path", "review_id"], new { repo_path = S(), review_id = S(), note = new { type = "string", description = "Markdown shown to the owner: short paragraphs, lists and code." }, head_sha = S(), replies = new { type = "array", items = new { type = "object" } }, files = new { type = "array", items = new { type = "object" } }, explanations = new { type = "array", description = "Your explanations of changes, each on a line of this round's diff: {file, line: \"+12\" or \"-7\", body}. Each opens a conversation under its line that the owner and reviewer agents reply to; body: Markdown.", items = new { type = "object" } } }),
        Tool("agent_review_list", "List agent reviews for a repository.", ["repo_path"], new { repo_path = S() }),
        Tool("branch_plan_preview", "Check a branch plan without opening it: PowerGit plays the steps on the repository's graph and checks each with git (rebases and cherry-picks replayed commit by commit with merge-tree, merges with merge-tree, declared files for planned ones); nothing moves. Each step: result ok | conflict | risk | unknown | invalid, with why. Steps, in order: {op: \"rebase\", branch, onto} | {op: \"branch\", name, from} | {op: \"commit\", on, subject, files?} | {op: \"merge\", from, into, mode: \"no-ff\" | \"ff\" | \"squash\"} | {op: \"cherry-pick\", commits, onto} | {op: \"pr\", from, into, title?} (a pull request you will open on your host) | {op: \"tag\", name, at} | {op: \"delete\", branch}.", ["repo_path", "steps"], new { repo_path = S(), steps = new { type = "array", items = new { type = "object" } } }),
        Tool("branch_plan_open", "Open a branch plan for the owner: it shows in PowerGit on the graph, step by step, with each step's check. The owner comments on steps and approves or sends it back; you run the steps with git only after approval, and PowerGit ticks each step as the refs move. A step that cannot run refuses the plan. explanations: [{step, body}] justify steps (Markdown). prs: [{branch, id?, title?, url?, state?, into?}] pull requests that already exist, on any host (GitHub, Bitbucket, GitLab ...): id and state are free text, url an http(s) link; they show as labels on their branch. Returns plan_id, round, turn, board.", ["repo_path", "mode", "title", "steps"], new { repo_path = S(), mode = S(), title = S(), why = new { type = "string", description = "Markdown shown to the owner." }, agent = S(), steps = new { type = "array", items = new { type = "object" } }, explanations = new { type = "array", items = new { type = "object" } }, prs = new { type = "array", items = new { type = "object" } }, board = S() }),
        Tool("branch_plan_wait", "Wait until the owner sends the plan back, approves or cancels it; never auto-approves. Returns the steps with their checks and the comments (with step numbers).", ["repo_path", "plan_id"], new { repo_path = S(), plan_id = S(), timeout_ms = I() }),
        Tool("branch_plan_get", "Get a branch plan: its steps with checks and done flags (once approved, as the refs show them run), the refs that moved since it was checked, and the comments.", ["repo_path", "plan_id"], new { repo_path = S(), plan_id = S() }),
        Tool("branch_plan_revise", "Open the plan's next round: new steps (or the same ones checked again), a reply per comment answered, explanations, prs (replaces the list).", ["repo_path", "plan_id"], new { repo_path = S(), plan_id = S(), note = S(), steps = new { type = "array", items = new { type = "object" } }, replies = new { type = "array", items = new { type = "object" } }, explanations = new { type = "array", items = new { type = "object" } }, prs = new { type = "array", items = new { type = "object" } } }),
        Tool("branch_plan_cancel", "Cancel a pending branch plan; on a finished one it closes it, keeping its outcome.", ["repo_path", "plan_id"], new { repo_path = S(), plan_id = S(), reason = S() }),
        Tool("branch_plan_pr", "Add or update a pull request on a pending or approved plan, one per branch, on any host: branch (its source branch), id (free text: \"#42\", \"PR-17\", \"!9\"), title, url (http or https; the owner opens it from the plan), state (free text: open, merged, declined ...), into. Call it after you open a PR for a pr step: the step then counts as run.", ["repo_path", "plan_id", "branch"], new { repo_path = S(), plan_id = S(), branch = S(), id = S(), title = S(), url = S(), state = S(), into = S() }),
        Tool("walkthrough_open", "Show the owner how a feature works: a walkthrough is a story of steps in PowerGit, each lighting real lines of a file read from git at one commit (at_sha, default HEAD), with your explanation beside them. Write it like this: answer the question in one or two sentences first (answer); then follow the code in the order it runs, one idea per step, 6 to 12 steps; cross a boundary (process, network, thread) only with a step that says so; show one example call or test run when behaviour depends on data; end with a recap step: the route, the decisions that carry the flow, where to change what. Ids are s1, s2 ... in the order given; every reference is checked and a bad step refuses the whole call. You may open it with the first steps and add the rest with walkthrough_add_steps (done: false until the last). The owner's questions arrive on the board (cN · step n (sK)): answer with `cN: <answer>` on the board, walkthrough_answer, or new steps (walkthrough_add_steps reply_to). Without a board, poll walkthrough_wait. A step: {title, body, kind?, actor?, edge?, file?, lines?, focus?, anchor?, callouts?, call?}. title states the step's one idea (\"Retries cover gateway errors, never payments\"), not a file name. body: Markdown; link another step with [[s3]]. kind: code (default when file is given) | diff | call | output | note | recap | image | html. code: file (repo-relative), lines [start, end] (1-based, at most 400) that the reader shows, focus [[from, to], ...] the lit lines inside them (default: lines; aim for 3 to 15), anchor: a text found exactly once in the file, callouts [{line, body}] numbered notes on the two or three lines that carry the point. call / output: call {request?, responses?: [{label, body}], source?: the command it came from, lang?}; PowerGit labels it as reported by you. image: a picture, when one says it faster than code (a screenshot of the UI the code draws, a diagram, a chart): image {file (repository path, read at at_sha) | path (absolute path on this machine, e.g. a screenshot you took) | data (base64 or a data: URI), alt (required), caption?}; PNG, JPEG, GIF, WebP or SVG, at most 5 MB. diff: what a commit changed in one file, as a normal diff, when the point is the change rather than the code as it stands: diff {file, from? (a revision; default the first parent of to), to? (default at_sha), context? (lines, default 3)}; PowerGit runs git diff itself, at most 3,000 lines. html: a page you write (a comparison table, an SVG/CSS diagram, a rendered mock, or a live canvas: inline <script> runs, so draw on a <canvas>, animate, plot a chart) shown in a sandbox with no network and no access to PowerGit: html {html | file (repository path at at_sha) | path (absolute path on this machine), height? (px in narrow windows, default 420), caption?}; at most 200,000 characters; inline its scripts, styles and images (data: URIs), nothing loads from the network. actor: where the step runs, one of actors; edge {from, to, label}: the step is a call between actors, drawn as an arrow in the recap diagram.", ["repo_path", "title", "answer", "steps"], new { repo_path = S(), title = S(), question = new { type = "string", description = "The owner's question, in their words." }, answer = new { type = "string", description = "The short answer the steps prove (Markdown)." }, agent = S(), at_sha = S(), actors = new { type = "array", description = "Where the code runs, in order (e.g. Browser, Server, Provider); at most 6.", items = new { type = "string" } }, steps = new { type = "array", items = new { type = "object" } }, done = new { type = "boolean", description = "false while you are still adding steps; default true." }, board = S() }),
        Tool("walkthrough_add_steps", "Add steps to a walkthrough: at the end, or after a step (after: \"s3\"). reply_to: \"c2\" marks them as your answer to the owner's question c2. done: true once every step is written (may be sent alone). Same step shape as walkthrough_open; new ids continue the sequence.", ["repo_path", "walkthrough_id"], new { repo_path = S(), walkthrough_id = S(), after = S(), reply_to = S(), done = B(), steps = new { type = "array", items = new { type = "object" } } }),
        Tool("walkthrough_update_step", "Replace one step in place (patch: the whole step, as in walkthrough_open); it keeps its id and position.", ["repo_path", "walkthrough_id", "step", "patch"], new { repo_path = S(), walkthrough_id = S(), step = S(), patch = new { type = "object" } }),
        Tool("walkthrough_remove_step", "Remove a step. Refused while another step links to it with [[sN]].", ["repo_path", "walkthrough_id", "step"], new { repo_path = S(), walkthrough_id = S(), step = S() }),
        Tool("walkthrough_answer", "Answer the owner's question cN on a walkthrough (question: \"c2\"); it shows under the step it was asked on. body: Markdown.", ["repo_path", "walkthrough_id", "question", "body"], new { repo_path = S(), walkthrough_id = S(), question = S(), body = S(), agent = S() }),
        Tool("walkthrough_wait", "Wait until the owner asks a question on the walkthrough or closes it; timed_out: true means call again. Returns the steps and the questions (open: true needs your answer).", ["repo_path", "walkthrough_id"], new { repo_path = S(), walkthrough_id = S(), timeout_ms = I() }),
        Tool("walkthrough_get", "Get a walkthrough: its steps (with drift against HEAD: unchanged, moved with head_lines, changed), the questions and answers, whether the owner has read it and where they are.", ["repo_path", "walkthrough_id"], new { repo_path = S(), walkthrough_id = S() }),
        Tool("walkthrough_close", "Close a walkthrough once it is no longer useful; it leaves the owner's inbox lists.", ["repo_path", "walkthrough_id"], new { repo_path = S(), walkthrough_id = S(), reason = S() }),
        Tool("agent_review_cancel", "Cancel a pending agent review. On a review that is already approved, cancelled or expired it closes it instead (see agent_review_close).", ["repo_path", "review_id"], new { repo_path = S(), review_id = S(), reason = S() }),
        Tool("agent_review_close", "Close an agent review in any state once you are done with it: a pending one is cancelled, a finished one keeps its outcome (approved stays approved). Closed reviews leave the owner's inbox lists. Also closes branch plans (plan_id as review_id).", ["repo_path", "review_id"], new { repo_path = S(), review_id = S(), reason = S() }),
    ];
    private static object Tool(string name, string description, string[] required, object properties) => new { name, description, inputSchema = new { type = "object", properties, required } };
    private static object S() => new { type = "string" }; private static object B() => new { type = "boolean" }; private static object I() => new { type = "integer" };
    private static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None);
}
