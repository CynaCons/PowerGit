using System.Text;
using System.Text.RegularExpressions;

namespace PowerGit.Engine;

/// <summary>
///  v0.23.0: guided code walkthroughs (docs/design/walkthroughs.md, owner
///  2026-12-14: "This is very good. You can build it and release it."). The
///  agent explains how existing code works as a story of steps; each code step
///  lights lines of a file read from git at one pinned commit, so the agent
///  cannot paraphrase or invent code. A walkthrough is an agent review of kind
///  "walkthrough" (always notify): round 1 holds it, and the inbox, the board
///  channel, close and the owner's questions are the review's. Every reference
///  is checked when it arrives and a bad one refuses the whole call.
/// </summary>
public sealed partial class GitHost
{
    public const string WalkthroughKind = "walkthrough";
    private const string WalkthroughPath = "walkthrough";
    private const int WalkthroughMaxSteps = 60;
    private const int WalkthroughMaxStepLines = 400;
    private const long WalkthroughMaxFileBytes = 1_000_000;
    private const int WalkthroughWindowAbove = 3000;
    private const int WalkthroughWindowBytes = 256 * 1024;
    private const int WalkthroughWindowMargin = 200;
    private static readonly Regex WalkthroughStepRef = new(@"\[\[(s[0-9]+)\]\]", RegexOptions.Compiled);
    private static readonly string[] WalkthroughStepKinds = ["code", "call", "output", "note", "recap", "image", "html", "diff"];

    /// <summary>Files read at one commit, once each, for one call.</summary>
    private sealed class WalkFiles(GitHost git, string root, string at)
    {
        private readonly Dictionary<string, (string[] Lines, string Blob)> _cache = new(StringComparer.Ordinal);

        /// <summary>v0.23.1: pictures checked in this call, written once every step passed.</summary>
        public Dictionary<string, byte[]> Assets { get; } = new(StringComparer.Ordinal);

        public byte[] Bytes(string path, string who) => git.ReadBlobBytes(root, at, path, who);

        /// <summary>v0.25.0: a revision as a full commit sha; null or empty is the pinned commit.</summary>
        public string Commit(string? rev, string who)
        {
            if (rev is null) return at;
            if (rev.StartsWith('-')) throw Bad(who, $"{rev} is not a revision");
            CommandResult r = git.Run(root, "rev-parse", "--verify", "--quiet", "--end-of-options", rev + "^{commit}");
            string sha = r.StdOut.Trim();
            return r.ExitCode == 0 && sha.Length >= 40 ? sha : throw Bad(who, $"{rev} is not a commit in this repository");
        }

        /// <summary>v0.25.0: the first parent of a commit, or null for a root commit.</summary>
        public string? FirstParent(string sha)
        {
            CommandResult r = git.Run(root, "rev-parse", "--verify", "--quiet", sha + "^1");
            return r.ExitCode == 0 ? r.StdOut.Trim() : null;
        }

        /// <summary>v0.25.0: git's diff of one file between two commits (from null: everything `to` added).</summary>
        public string Diff(string? from, string to, string path, int context, string who)
        {
            string[] args = from is null
                ? ["-c", "core.quotepath=false", "show", "--format=", "--no-color", "--no-ext-diff", "--no-textconv", $"-U{context}", to, "--", path]
                : ["-c", "core.quotepath=false", "diff", "--no-color", "--no-ext-diff", "--no-textconv", $"-U{context}", from, to, "--", path];
            CommandResult r = git.Run(root, args);
            if (r.ExitCode != 0) throw Bad(who, $"git diff failed: {r.StdErr.Trim()}");
            return r.StdOut;
        }

        public (string[] Lines, string Blob) Get(string path, string who)
        {
            if (_cache.TryGetValue(path, out (string[] Lines, string Blob) hit)) return hit;
            string spec = $"{at}:{path}";
            CommandResult type = git.Run(root, "cat-file", "-t", spec);
            if (type.ExitCode != 0) throw new InvalidOperationException($"{who}: {path} does not exist at {at[..7]}");
            string kind = type.StdOut.Trim();
            if (kind == "commit") throw new InvalidOperationException($"{who}: {path} is a submodule; walk through its own repository");
            if (kind != "blob") throw new InvalidOperationException($"{who}: {path} is a {kind}, not a file");
            long bytes = long.TryParse(git.Run(root, "cat-file", "-s", spec).StdOut.Trim(), out long n) ? n : 0;
            if (bytes > WalkthroughMaxFileBytes) throw new InvalidOperationException($"{who}: {path} is {bytes / 1024} KB; files over 1 MB are not shown");
            CommandResult show = git.Run(root, "-c", "core.quotepath=false", "cat-file", "-p", spec);
            if (show.ExitCode != 0) throw new InvalidOperationException($"{who}: could not read {path}: {show.StdErr.Trim()}");
            string text = show.StdOut;
            if (text.Contains('\0')) throw new InvalidOperationException($"{who}: {path} is a binary file");
            if (text.StartsWith("version https://git-lfs.github.com/spec/", StringComparison.Ordinal))
                throw new InvalidOperationException($"{who}: {path} is a Git LFS pointer; its content is not in the repository");
            string blob = git.Run(root, "rev-parse", spec).StdOut.Trim();
            (string[], string) read = (SplitLines(text), blob);
            _cache[path] = read;
            return read;
        }
    }

    internal static string[] SplitLines(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    private static InvalidOperationException Bad(string who, string message) => new($"{who}: {message}");

    /// <summary>The focus ranges' outer span: the lines drift is judged on.</summary>
    private static (int From, int To) FocusSpan(WalkthroughStepDto s) =>
        s.Focus is { Length: > 0 } f ? (f.Min(r => r[0]), f.Max(r => r[1])) : (s.Lines![0], s.Lines![1]);

    /// <summary>Checks one step against the files at the commit and returns it stored.</summary>
    private static WalkthroughStepDto ResolveWalkStep(WalkthroughStepRequest r, string id, WalkFiles files, IReadOnlyList<string>? actors, string? addedFor)
    {
        string who = $"step {id}";
        string title = Clean(r.Title) ?? throw Bad(who, "needs a title");
        if (title.Length > 200) throw Bad(who, "the title is over 200 characters");
        string body = Clean(r.Body) ?? throw Bad(who, "needs a body (Markdown)");
        if (body.Length > 20_000) throw Bad(who, "the body is over 20,000 characters");
        string kind = Clean(r.Kind)?.ToLowerInvariant() ?? (Clean(r.File) is not null ? "code" : "note");
        if (!WalkthroughStepKinds.Contains(kind)) throw Bad(who, $"kind must be {string.Join(", ", WalkthroughStepKinds)}");
        string? actor = Clean(r.Actor);
        if (actor is not null && actor.Length > 40) throw Bad(who, "the actor is over 40 characters");
        if (actor is not null && actors is { Count: > 0 } && !actors.Contains(actor))
            throw Bad(who, $"actor {actor} is not one of the walkthrough's actors ({string.Join(", ", actors)})");
        WalkthroughEdgeDto? edge = null;
        if (r.Edge is { } e)
        {
            if (actors is not { Count: > 0 }) throw Bad(who, "an edge needs the walkthrough's actors");
            string edgeFrom = Clean(e.From) ?? throw Bad(who, "an edge needs from");
            string edgeTo = Clean(e.To) ?? throw Bad(who, "an edge needs to");
            if (!actors.Contains(edgeFrom) || !actors.Contains(edgeTo)) throw Bad(who, $"edge actors must be among {string.Join(", ", actors)}");
            string? label = Clean(e.Label);
            if (label is { Length: > 80 }) throw Bad(who, "the edge label is over 80 characters");
            edge = new(edgeFrom, edgeTo, label);
        }

        WalkthroughCallDto? call = null;
        if (kind is "call" or "output")
        {
            if (r.Call is not { } c) throw Bad(who, $"a {kind} step needs call: {{request?, responses?, source?}}");
            List<WalkthroughResponseDto> responses = [];
            foreach (WalkthroughResponseDto x in c.Responses ?? [])
            {
                string text = x.Body?.TrimEnd() is { Length: > 0 } t ? t : throw Bad(who, "a response needs a body");
                if (text.Length > 20_000) throw Bad(who, "a response is over 20,000 characters");
                responses.Add(new(Clean(x.Label) ?? $"Response {responses.Count + 1}", text));
            }
            if (responses.Count > 6) throw Bad(who, "at most 6 responses");
            string? request = c.Request?.TrimEnd() is { Length: > 0 } q ? q : null;
            if (request is { Length: > 20_000 }) throw Bad(who, "the request is over 20,000 characters");
            if (request is null && responses.Count == 0) throw Bad(who, "a call needs a request or a response");
            call = new(request, responses, Clean(c.Source), Clean(c.Lang));
        }
        else if (r.Call is not null) throw Bad(who, "only a call or output step has call");

        WalkthroughImageDto? image = null;
        WalkthroughHtmlDto? html = null;
        if (kind == "image") image = ResolveWalkImage(r.Image ?? throw Bad(who, "an image step needs image: {file | path | data, alt, caption?}"), files, who);
        else if (r.Image is not null) throw Bad(who, "only an image step has image");
        if (kind == "html") html = ResolveWalkHtml(r.Html ?? throw Bad(who, "an html step needs html: {html | file | path, height?, caption?}"), files, who);
        else if (r.Html is not null) throw Bad(who, "only an html step has html");
        WalkthroughDiffDto? diff = null;
        if (kind == "diff") diff = ResolveWalkDiff(r.Diff ?? throw Bad(who, "a diff step needs diff: {file, from?, to?, context?}"), files, who);
        else if (r.Diff is not null) throw Bad(who, "only a diff step has diff");

        if (kind != "code")
        {
            if (Clean(r.File) is not null || r.Lines is not null || r.Focus is not null || r.Callouts is not null || r.Anchor is not null)
                throw Bad(who, "only a code step has file, lines, focus, anchor or callouts");
            return new(id, title, body, kind, actor, edge, null, null, null, null, null, call, AddedFor: addedFor, Image: image, Html: html, Diff: diff);
        }

        string path = (Clean(r.File) ?? throw Bad(who, "a code step needs file")).Replace('\\', '/').TrimStart('/');
        if (r.Lines is not [int a, int b]) throw Bad(who, "lines must be [start, end]");
        if (a < 1 || b < a) throw Bad(who, $"lines [{a}, {b}] are not a range");
        if (b - a + 1 > WalkthroughMaxStepLines) throw Bad(who, $"a step shows at most {WalkthroughMaxStepLines} lines; focus on fewer");
        (string[] lines, string blob) = files.Get(path, who);
        if (b > lines.Length) throw Bad(who, $"{path} has {lines.Length} lines; lines [{a}, {b}] are out of range");
        for (int i = a; i <= b; i++)
            if (lines[i - 1].Length > 1000) throw Bad(who, $"{path}:{i} is over 1,000 characters (minified or generated?)");
        int[][] focus = r.Focus is { Length: > 0 } ranges ? ranges : [[a, b]];
        if (focus.Length > 8) throw Bad(who, "at most 8 focus ranges");
        foreach (int[] f in focus)
            if (f is not [int fa, int fb] || fa < a || fb > b || fb < fa) throw Bad(who, $"focus ranges must sit inside lines [{a}, {b}]");
        string? anchor = Clean(r.Anchor);
        if (anchor is not null)
        {
            if (anchor.Length > 200) throw Bad(who, "the anchor is over 200 characters");
            int found = lines.Count(l => l.Contains(anchor, StringComparison.Ordinal));
            if (found != 1) throw Bad(who, found == 0 ? $"anchor {anchor} is not in {path}" : $"anchor {anchor} is in {path} {found} times; it must be unique");
        }
        List<WalkthroughCalloutDto> callouts = [];
        foreach (WalkthroughCalloutDto c in r.Callouts ?? [])
        {
            if (c.Line < a || c.Line > b) throw Bad(who, $"callout line {c.Line} is outside lines [{a}, {b}]");
            string text = Clean(c.Body) ?? throw Bad(who, "a callout needs a body");
            if (text.Length > 2000) throw Bad(who, "a callout is over 2,000 characters");
            callouts.Add(new(c.Line, text));
        }
        if (callouts.Count > 12) throw Bad(who, "at most 12 callouts");
        WalkthroughStepDto step = new(id, title, body, kind, actor, edge, path, [a, b], focus, anchor, callouts, null, blob, null, addedFor);
        (int from, int to) = FocusSpan(step);
        return step with { FocusText = string.Join('\n', lines[(from - 1)..to]) };
    }

    /// <summary>Every [[sN]] in a body or callout names a step that exists.</summary>
    private static void CheckStepRefs(IReadOnlyList<WalkthroughStepDto> steps)
    {
        HashSet<string> ids = [.. steps.Select(s => s.Id)];
        foreach (WalkthroughStepDto s in steps)
        {
            IEnumerable<string> texts = [s.Body, .. (s.Callouts ?? []).Select(c => c.Body ?? "")];
            foreach (string text in texts)
                foreach (Match m in WalkthroughStepRef.Matches(text))
                    if (!ids.Contains(m.Groups[1].Value)) throw new InvalidOperationException($"step {s.Id}: [[{m.Groups[1].Value}]] names no step");
        }
    }

    private static IReadOnlyList<string>? CleanActors(IReadOnlyList<string>? actors)
    {
        if (actors is null) return null;
        List<string> clean = [.. actors.Select(a => Clean(a) ?? throw new InvalidOperationException("an actor needs a name")).Distinct()];
        if (clean.Count > 6) throw new InvalidOperationException("at most 6 actors");
        if (clean.Any(a => a.Length > 40)) throw new InvalidOperationException("an actor name is over 40 characters");
        return clean;
    }

    public static WalkthroughDto? WalkthroughOf(AgentReviewDto session) =>
        session.Kind == WalkthroughKind ? LatestRound(session)?.Walkthrough : null;

    /// <summary>Opens a walkthrough; ids s1, s2 … follow the order of the steps given.</summary>
    public AgentReviewDto CreateWalkthrough(WalkthroughRequest req)
    {
        string title = Clean(req.Title) ?? throw new InvalidOperationException("title is required");
        if (title.Length > 200) throw new InvalidOperationException("title must be 1 to 200 characters");
        string answer = Clean(req.Answer) ?? throw new InvalidOperationException("answer is required: the short answer, in a sentence or two, that the steps prove");
        if (answer.Length > 4000) throw new InvalidOperationException("answer is over 4,000 characters");
        string? question = Clean(req.Question);
        if (question is { Length: > 2000 }) throw new InvalidOperationException("question is over 2,000 characters");
        string root = RequireRoot();
        string at = Clean(req.At) ?? "HEAD";
        CommandResult resolved = Run(root, "rev-parse", "--verify", "--quiet", at + "^{commit}");
        if (resolved.ExitCode != 0) throw new InvalidOperationException($"at_sha {at} is not a commit");
        string sha = resolved.StdOut.Trim();
        IReadOnlyList<string>? actors = CleanActors(req.Actors);
        IReadOnlyList<WalkthroughStepRequest> requested = req.Steps ?? [];
        if (requested.Count > WalkthroughMaxSteps) throw new InvalidOperationException($"at most {WalkthroughMaxSteps} steps");
        WalkFiles files = new(this, root, sha);
        List<WalkthroughStepDto> steps = [.. requested.Select((r, i) => ResolveWalkStep(r, $"s{i + 1}", files, actors, null))];
        CheckStepRefs(steps);
        WriteWalkAssets(root, files);
        WalkthroughDto walk = new(sha, question, answer, actors, steps, req.Done ?? true, steps.Count + 1);
        string id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20));
        string now = Timestamp();
        AgentReviewRoundDto round = new(1, now, null, null, [], [], [], Walkthrough: walk);
        AgentReviewDto session = new(2, id, "notify", title, question ?? "", Clean(req.Agent), Current?.Branch, sha, sha, false,
            [], "pending", true, now, now, null, null, null, Rounds: [round], Comments: [], Kind: WalkthroughKind);
        session = AttachBoard(session, req.Board);
        lock (_agentReviewWriteGate) WriteAgentReview(session);
        AgentReviewRepos.Remember(root);
        AfterRoundOpened(session, round);
        return session;
    }

    private AgentReviewDto RequireWalkthroughOpen(string id)
    {
        AgentReviewDto session = RequireV2Pending(id);
        if (session.Kind != WalkthroughKind) throw new InvalidOperationException("this agent review is not a walkthrough");
        if (session.ClosedAt is not null) throw new AgentReviewStateException("this walkthrough is closed");
        return session;
    }

    private AgentReviewDto SaveWalkthrough(AgentReviewDto session, WalkthroughDto walk, bool unread)
    {
        AgentReviewRoundDto round = LatestRound(session)! with { Walkthrough = walk };
        AgentReviewDto updated = session with
        {
            Rounds = [.. session.Rounds!.Take(session.Rounds!.Count - 1), round],
            UpdatedAt = Timestamp(),
            Unread = session.Unread || unread,
        };
        WriteAgentReview(updated);
        return updated;
    }

    /// <summary>Adds steps at the end or after one; ReplyTo marks them as the answer to a question.</summary>
    public AgentReviewDto AddWalkthroughSteps(string id, WalkthroughAddRequest req)
    {
        lock (_agentReviewWriteGate)
        {
            AgentReviewDto session = RequireWalkthroughOpen(id);
            WalkthroughDto walk = WalkthroughOf(session)!;
            IReadOnlyList<WalkthroughStepRequest> requested = req.Steps ?? [];
            if (requested.Count == 0 && req.Done is null) throw new InvalidOperationException("steps is required");
            if (walk.Steps.Count + requested.Count > WalkthroughMaxSteps) throw new InvalidOperationException($"at most {WalkthroughMaxSteps} steps");
            string? replyTo = Clean(req.ReplyTo);
            if (replyTo is not null && (session.Comments ?? []).All(t => t.Id != replyTo || t.Path != WalkthroughPath))
                throw new InvalidOperationException($"reply_to: no question {replyTo}");
            WalkFiles files = new(this, RequireRoot(), walk.At);
            int next = walk.NextStep;
            List<WalkthroughStepDto> added = [.. requested.Select(r => ResolveWalkStep(r, $"s{next++}", files, walk.Actors, replyTo))];
            List<WalkthroughStepDto> steps = [.. walk.Steps];
            string? after = Clean(req.After);
            int at = after is null ? steps.Count : steps.FindIndex(s => s.Id == after) + 1;
            if (at == 0) throw new InvalidOperationException($"after: no step {after}");
            steps.InsertRange(at, added);
            CheckStepRefs(steps);
            WriteWalkAssets(RequireRoot(), files);
            return SaveWalkthrough(session, walk with { Steps = steps, NextStep = next, Done = req.Done ?? walk.Done }, added.Count > 0);
        }
    }

    /// <summary>Replaces a step in place, keeping its id and where it stands.</summary>
    public AgentReviewDto UpdateWalkthroughStep(string id, string step, WalkthroughUpdateRequest req)
    {
        lock (_agentReviewWriteGate)
        {
            AgentReviewDto session = RequireWalkthroughOpen(id);
            WalkthroughDto walk = WalkthroughOf(session)!;
            int at = walk.Steps.ToList().FindIndex(s => s.Id == step);
            if (at < 0) throw new KeyNotFoundException($"no step {step}");
            WalkthroughStepRequest patch = req.Step ?? throw new InvalidOperationException("step is required");
            WalkFiles files = new(this, RequireRoot(), walk.At);
            WalkthroughStepDto replaced = ResolveWalkStep(patch, step, files, walk.Actors, walk.Steps[at].AddedFor);
            List<WalkthroughStepDto> steps = [.. walk.Steps];
            steps[at] = replaced;
            CheckStepRefs(steps);
            WriteWalkAssets(RequireRoot(), files);
            return SaveWalkthrough(session, walk with { Steps = steps }, false);
        }
    }

    /// <summary>Removes a step; refused while another step links to it.</summary>
    public AgentReviewDto RemoveWalkthroughStep(string id, string step)
    {
        lock (_agentReviewWriteGate)
        {
            AgentReviewDto session = RequireWalkthroughOpen(id);
            WalkthroughDto walk = WalkthroughOf(session)!;
            if (walk.Steps.All(s => s.Id != step)) throw new KeyNotFoundException($"no step {step}");
            List<WalkthroughStepDto> steps = [.. walk.Steps.Where(s => s.Id != step)];
            CheckStepRefs(steps);
            return SaveWalkthrough(session, walk with { Steps = steps }, false);
        }
    }

    /// <summary>The owner's question on a step: a conversation, posted on the board at once.</summary>
    public AgentReviewThreadDto AskWalkthrough(string id, WalkthroughQuestionRequest req)
    {
        string body = Clean(req.Body) ?? throw new InvalidOperationException("body is required");
        lock (_agentReviewWriteGate)
        {
            AgentReviewDto session = RequireWalkthroughOpen(id);
            WalkthroughDto walk = WalkthroughOf(session)!;
            string step = Clean(req.Step) ?? throw new InvalidOperationException("step is required");
            int n = walk.Steps.ToList().FindIndex(s => s.Id == step) + 1;
            if (n == 0) throw new KeyNotFoundException($"no step {step}");
            AgentReviewThreadDto thread = new($"c{NextCommentId(session)}", 1, null, WalkthroughPath, step, body, "ask", Timestamp(), []);
            WriteAgentReview(session with { Comments = [.. session.Comments ?? [], thread], UpdatedAt = Timestamp() });
            PostToBoard(session, BoardHuman, $"{thread.Id} · step {n} ({step}) · {walk.Steps[n - 1].Title}\n{body}");
            return thread;
        }
    }

    /// <summary>The agent's answer to a question, for walkthroughs without a board (with one, `cN: …` on the board lands the same way).</summary>
    public AgentReviewDto AnswerWalkthrough(string id, string comment, string? author, string? body)
    {
        string text = Clean(body) ?? throw new InvalidOperationException("body is required");
        AgentReviewDto session = RequireWalkthroughOpen(id);
        if ((session.Comments ?? []).All(t => t.Id != comment || t.Path != WalkthroughPath)) throw new KeyNotFoundException($"no question {comment}");
        string who = Clean(author) ?? session.Agent ?? "agent";
        // With a board the answer is posted there too, carrying its message id,
        // so reading the board later does not copy it in a second time.
        long? boardId = null;
        if (session.Board is not null)
        {
            try { boardId = Board()?.Post(who.ToLowerInvariant(), session.Board, $"{comment}: {text}").Id; }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
            {
                Console.Error.WriteLine($"[engine] board: could not post on {session.Board}: {ex.Message}");
            }
        }
        return ReplyAgentReview(id, comment, who, text, boardId)!;
    }

    /// <summary>Where the owner is: reaching the last step marks the walkthrough read.</summary>
    public AgentReviewDto SetWalkthroughPosition(string id, string? step)
    {
        lock (_agentReviewWriteGate)
        {
            AgentReviewDto session = GetAgentReview(id) ?? throw new KeyNotFoundException("agent review session not found");
            WalkthroughDto walk = WalkthroughOf(session) ?? throw new InvalidOperationException("this agent review is not a walkthrough");
            string? at = Clean(step);
            if (at is not null && walk.Steps.All(s => s.Id != at)) throw new KeyNotFoundException($"no step {at}");
            bool end = at is not null && walk.Done && walk.Steps[^1].Id == at;
            if (walk.Position == at && !(end && session.Unread)) return session;
            AgentReviewRoundDto round = LatestRound(session)! with { Walkthrough = walk with { Position = at } };
            AgentReviewDto updated = session with
            {
                Rounds = [.. session.Rounds!.Take(session.Rounds!.Count - 1), round],
                Unread = session.Unread && !end,
            };
            // A position is not news for a waiting agent: no wake.
            WriteAgentReview(updated, bump: end);
            return updated;
        }
    }

    /// <summary>Questions whose last word is the owner's.</summary>
    public static IEnumerable<AgentReviewThreadDto> OpenWalkthroughQuestions(AgentReviewDto session) =>
        (session.Comments ?? []).Where(t => t.Path == WalkthroughPath && t.Kind == "ask"
            && (t.Replies.Count == 0 || t.Replies[^1].Author == BoardHuman));

    /// <summary>Returns when the owner asks something, or the walkthrough is closed; timed out otherwise.</summary>
    public async Task<AgentReviewWaitDto> WaitWalkthrough(string id, int timeoutMs, CancellationToken ct)
    {
        timeoutMs = Math.Clamp(timeoutMs, 1_000, 120_000);
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            Task signal;
            lock (AgentReviewsSignalsLock) signal = AgentReviewsSignalUnlocked(RequireRoot()).Task;
            AgentReviewDto session = GetAgentReview(id) ?? throw new KeyNotFoundException("agent review session not found");
            if (session.Kind != WalkthroughKind) throw new InvalidOperationException("this agent review is not a walkthrough");
            if (session.Status != "pending" || session.ClosedAt is not null || OpenWalkthroughQuestions(session).Any()) return new(session, false);
            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) return new(session, true);
            Task delay = Task.Delay(remaining, ct);
            if (await Task.WhenAny(signal, delay) == delay)
            {
                await delay;
                session = GetAgentReview(id) ?? throw new KeyNotFoundException("agent review session not found");
                bool open = session.Status != "pending" || session.ClosedAt is not null || OpenWalkthroughQuestions(session).Any();
                return new(session, !open);
            }
        }
    }

    /// <summary>
    ///  The walkthrough as it reads now: each code step's lit lines compared
    ///  with HEAD (unchanged; moved, found once elsewhere; changed), and whether
    ///  the pinned commit still resolves. Nothing is written.
    /// </summary>
    public AgentReviewDto WithWalkthroughState(AgentReviewDto session)
    {
        if (WalkthroughOf(session) is not { } walk) return session;
        string root = RequireRoot();
        bool gone = Run(root, "cat-file", "-e", walk.At + "^{commit}").ExitCode != 0;
        string head = Run(root, "rev-parse", "--verify", "--quiet", "HEAD").StdOut.Trim();
        Dictionary<string, string[]?> headFiles = new(StringComparer.Ordinal);
        string[]? HeadLines(string path)
        {
            if (headFiles.TryGetValue(path, out string[]? hit)) return hit;
            CommandResult r = Run(root, "-c", "core.quotepath=false", "cat-file", "-p", $"HEAD:{path}");
            string[]? lines = r.ExitCode == 0 && !r.StdOut.Contains('\0') ? SplitLines(r.StdOut) : null;
            headFiles[path] = lines;
            return lines;
        }
        List<WalkthroughStepDto> steps = [];
        foreach (WalkthroughStepDto s in walk.Steps)
        {
            if (s.Kind != "code" || s.FocusText is null || s.File is null) { steps.Add(s); continue; }
            if (head == walk.At) { steps.Add(s with { Drift = "unchanged" }); continue; }
            (int from, _) = FocusSpan(s);
            string[] focus = SplitLines(s.FocusText + "\n");
            string[]? now = HeadLines(s.File);
            if (now is null) { steps.Add(s with { Drift = "changed" }); continue; }
            bool Matches(int start) => start >= 1 && start + focus.Length - 1 <= now.Length
                && focus.Select((l, i) => l == now[start - 1 + i]).All(x => x);
            if (Matches(from)) { steps.Add(s with { Drift = "unchanged" }); continue; }
            List<int> found = [.. Enumerable.Range(1, Math.Max(0, now.Length - focus.Length + 1)).Where(Matches).Take(2)];
            steps.Add(found.Count == 1
                ? s with { Drift = "moved", HeadLines = [found[0], found[0] + focus.Length - 1] }
                : s with { Drift = "changed" });
        }
        AgentReviewRoundDto round = LatestRound(session)! with { Walkthrough = walk with { Steps = steps, AtGone = gone } };
        return session with { Rounds = [.. session.Rounds!.Take(session.Rounds!.Count - 1), round] };
    }

    /// <summary>
    ///  The text of every file a code step shows, at the pinned commit, so the
    ///  reader highlights everything before the first paint. A large file is
    ///  sent as a window around its steps. Empty when the commit is gone: the
    ///  reader then shows each step's stored lines.
    /// </summary>
    public WalkthroughFilesDto WalkthroughFiles(string id)
    {
        AgentReviewDto session = GetAgentReview(id) ?? throw new KeyNotFoundException("agent review session not found");
        WalkthroughDto walk = WalkthroughOf(session) ?? throw new InvalidOperationException("this agent review is not a walkthrough");
        string root = RequireRoot();
        if (Run(root, "cat-file", "-e", walk.At + "^{commit}").ExitCode != 0) return new(walk.At, []);
        WalkFiles files = new(this, root, walk.At);
        List<WalkthroughFileDto> result = [];
        foreach (IGrouping<string, WalkthroughStepDto> group in walk.Steps.Where(s => s.Kind == "code" && s.File is not null).GroupBy(s => s.File!))
        {
            string[] lines;
            try { lines = files.Get(group.Key, group.Key).Lines; }
            catch (InvalidOperationException) { continue; }
            int total = lines.Length;
            bool large = total > WalkthroughWindowAbove || lines.Sum(l => l.Length + 1) > WalkthroughWindowBytes;
            int start = 1, end = total;
            if (large)
            {
                start = Math.Max(1, group.Min(s => s.Lines![0]) - WalkthroughWindowMargin);
                end = Math.Min(total, group.Max(s => s.Lines![1]) + WalkthroughWindowMargin);
            }
            result.Add(new(group.Key, start, string.Join('\n', lines[(start - 1)..end]), total, large));
        }
        return new(walk.At, result);
    }

    /// <summary>The board's post for a new walkthrough.</summary>
    private static string WalkthroughOpenedText(AgentReviewDto session, WalkthroughDto walk)
    {
        StringBuilder text = new($"Walkthrough opened · {Short(session.Id)} · {walk.Steps.Count} step{S(walk.Steps.Count)} at {walk.At[..7]}\n{session.Title}");
        text.Append("\nThe owner's questions arrive here as `cN · step n (sK)`. Answer with `cN: <answer>`, or add steps with walkthrough_add_steps(reply_to=\"cN\").");
        text.Append($"\nwalkthrough_id={session.Id}");
        return text.ToString();
    }
}
