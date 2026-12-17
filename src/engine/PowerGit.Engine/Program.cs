using System.Diagnostics;
using System.Reflection;
using PowerGit.Engine;
using PowerGit.Engine.Mcp;

// Version comes from frontend/package.json via the csproj (v0.13.5); nothing to keep in sync here.
string engineVersion = typeof(Program).Assembly
    .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
    ?? "0.0.0";

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// v0.15.4: quieten the framework. ASP.NET Core's default Information level
// logs three lines per request, the shell forwards every one of them to
// engine.log, and the app polls /gitlog every 2 s — so the file grew past
// 9 000 lines in a session and the diagnostics we actually read (sidecar
// state, watchdog decisions, focus transitions) were buried in it, with a
// flush to disk behind each. Our own lines stay; the framework's chatter
// only appears when something is wrong. POWERGIT_LOG_LEVEL=Information
// restores the full firehose when a request trace is what you need.
string frameworkLevel = Environment.GetEnvironmentVariable("POWERGIT_LOG_LEVEL") ?? "Warning";
if (Enum.TryParse(frameworkLevel, ignoreCase: true, out LogLevel parsedLevel))
{
    // Only the per-request chatter. Microsoft.Hosting.Lifetime keeps its
    // Information level on purpose: "Now listening on: http://..." is the
    // line that proves the engine bound its port, and the shell's log is
    // where we look when it did not.
    builder.Logging.AddFilter("Microsoft.AspNetCore", parsedLevel);
    builder.Logging.AddFilter("System.Net.Http", parsedLevel);
}

string? url = Environment.GetEnvironmentVariable("POWERGIT_ENGINE_URL");
if (!string.IsNullOrWhiteSpace(url))
{
    builder.WebHost.UseUrls(url);
}

// v0.13.6: sessions. One RepoRegistry per process; one GitHost per open
// repository. Routes under /repos/{repo} get their GitHost injected by the
// scoped factory below, which resolves the {id} route value exactly once.
builder.Services.AddSingleton<RepoRegistry>(_ =>
{
    string? git = Environment.GetEnvironmentVariable("GIT_EXECUTABLE");
    RepoRegistry repos = new(string.IsNullOrWhiteSpace(git) ? null : git);
    try
    {
        if (repos.TryDiscover(Directory.GetCurrentDirectory()) is null)
        {
            repos.TryDiscover(AppContext.BaseDirectory);
        }
    }
    catch
    {
        // Discovery is best-effort.
    }

    return repos;
});
builder.Services.AddSingleton(_ => new RepositoryPeek(
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GIT_EXECUTABLE"))
        ? null
        : Environment.GetEnvironmentVariable("GIT_EXECUTABLE")));
builder.Services.AddSingleton(_ => new Workspaces(
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GIT_EXECUTABLE"))
        ? null
        : Environment.GetEnvironmentVariable("GIT_EXECUTABLE")));
if (Environment.GetEnvironmentVariable("POWERGIT_MCP") != "0")
{
    builder.Services.AddHostedService(sp => new McpHost(
        sp.GetRequiredService<RepoRegistry>(), McpEndpoint.Resolve(), engineVersion));
}
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<GitHost>(sp =>
{
    HttpContext ctx = sp.GetRequiredService<IHttpContextAccessor>().HttpContext
        ?? throw new InvalidOperationException("GitHost is only available inside a request");
    string id = ctx.Request.RouteValues["repo"]?.ToString() ?? "";
    return sp.GetRequiredService<RepoRegistry>().Get(id)
        ?? sp.GetRequiredService<RepoRegistry>().Tool; // never used: the group filter answers 404 first
});
// Browser origins allowed to call this engine. The Tauri webview origins
// plus the Vite dev server; POWERGIT_ENGINE_ORIGINS adds more (comma
// separated) for harnesses. Never AllowAnyOrigin: the engine runs git with
// the user's credentials, and any web page can reach 127.0.0.1.
string[] allowedOrigins =
[
    "tauri://localhost",
    "http://tauri.localhost",
    "https://tauri.localhost",
    "http://127.0.0.1:1420",
    "http://localhost:1420",
    .. (Environment.GetEnvironmentVariable("POWERGIT_ENGINE_ORIGINS") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()
        // The refresh echo guard reads the version sampled by this request.
        .WithExposedHeaders("X-PowerGit-Change-Version")));

// v0.24.0: binding failures throw so EngineErrors answers them as JSON.
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
EngineErrors.WatchProcess();

WebApplication app = builder.Build();
app.UseCors();
// After CORS: an error answer keeps the CORS headers the browser needs to read it.
app.UseMiddleware<EngineErrors>();

// Per-launch shared secret. The Tauri shell generates one and hands it to the
// sidecar via POWERGIT_ENGINE_TOKEN (dev scripts use frontend/.engine-token);
// `--token` is the CLI equivalent. Without either, a random one is generated
// and printed so a standalone `dotnet run` is never silently open.
string engineToken = EngineAuth.ResolveToken(builder.Configuration["token"]);
app.UseMiddleware<EngineAuth>(engineToken);

app.MapGet("/health", (RepoRegistry repos) =>
{
    try
    {
        GitVersion version = repos.Tool.Version();
        return Results.Ok(new HealthResponse(engineVersion, "ok", repos.GitPath, version.Raw));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapPost("/repos/open", (OpenRepoRequest body, RepoRegistry repos) =>
{
    if (string.IsNullOrWhiteSpace(body.Path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(repos.Open(body.Path));
    }
    catch (DirectoryNotFoundException ex)
    {
        return Results.NotFound(new ErrorResponse(ex.Message));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ErrorResponse(ex.Message));
    }
});

app.MapGet("/repos/current", (RepoRegistry repos) =>
    repos.Current is null
        ? Results.Json(new ErrorResponse("no repository open"), statusCode: StatusCodes.Status404NotFound)
        : Results.Ok(repos.Current));

app.MapGet("/repos/recents", () => Results.Ok(RecentsStore.List()));

// v0.21.10: every repository's agent reviews in one list, for the review
// panel. Roots are the index of repositories a review was opened in, the
// open sessions and the recents; the route never opens a repository, moves
// /repos/current or writes recents.
app.MapGet("/agent-reviews", (RepoRegistry repos) =>
{
    IEnumerable<string> roots = AgentReviewRepos.List()
        .Concat(repos.List().Select(r => r.Root))
        .Concat(RecentsStore.List().Select(r => r.Root));
    return Results.Ok(GitHost.ListAgentReviewsEverywhere(roots));
});

// v0.22.9: close a review from the cross-repository inbox. The repository
// is one of the inbox's roots; a pending review is cancelled, a finished one
// keeps its outcome. A repository that is not open gets a host of its own for
// the call, so /repos/current and the recents do not move.
app.MapPost("/agent-reviews/{repoId}/{sid}/close", (string repoId, string sid, RepoRegistry repos) =>
    InboxReviewHost(repoId, repos) is { } git
        ? AgentReviewCall(() => git.ResolveAgentReview(sid, new("close", null, "owner")))
        : Results.Json(new ErrorResponse("repository not found"), statusCode: StatusCodes.Status404NotFound));

// v0.22.10, owner: "In the overview of all reviews, there should be an option
// to cancel the review, and the agent should be notified." The review stays
// listed as cancelled; the message goes to the agent on the board and in
// agent_review_wait / get (cancel_message).
app.MapPost("/agent-reviews/{repoId}/{sid}/cancel", (string repoId, string sid, AgentReviewCancelRequest body, RepoRegistry repos) =>
    InboxReviewHost(repoId, repos) is { } git
        ? AgentReviewCall(() => git.ResolveAgentReview(sid, new("cancel", body.Message, "owner")))
        : Results.Json(new ErrorResponse("repository not found"), statusCode: StatusCodes.Status404NotFound));

// The recents as repositories with their worktrees (v0.20.10, the start
// pane's repository cards): one `git worktree list` per repository.
app.MapGet("/repos/workspaces", async (Workspaces workspaces, HttpContext ctx) =>
    Results.Ok(await workspaces.ListAsync(RecentsStore.List(), ctx.RequestAborted)));

app.MapPut("/repos/recents/pin", (PinRecentRequest body) =>
{
    if (string.IsNullOrWhiteSpace(body.Root))
    {
        return Results.Json(new ErrorResponse("root is required"), statusCode: StatusCodes.Status400BadRequest);
    }

    return RecentsStore.SetPinned(body.Root, body.Pinned)
        ? Results.NoContent()
        : Results.NotFound(new ErrorResponse("recent repository not found"));
});

app.MapGet("/repos/peek", async (HttpRequest request, int? history, RepositoryPeek peek, HttpContext ctx) =>
{
    if (!request.Query.ContainsKey("root"))
    {
        return Results.Json(new ErrorResponse("root is required"), statusCode: StatusCodes.Status400BadRequest);
    }

    string[] roots = [.. request.Query["root"].Select(root => root ?? "")];
    int? count = history.HasValue ? Math.Clamp(history.Value, 1, 50) : null;
    return Results.Ok(await peek.ReadAsync(roots, count, ctx.RequestAborted));
});

// The cross on a Recents card (v0.14.2): forget one root. Idempotent.
app.MapDelete("/repos/recents", (string root) =>
{
    if (string.IsNullOrWhiteSpace(root))
    {
        return Results.Json(new ErrorResponse("root is required"), statusCode: StatusCodes.Status400BadRequest);
    }

    RecentsStore.Forget(root);
    return Results.NoContent();
});

app.MapGet("/repos", (RepoRegistry repos) => Results.Ok(repos.List()));

// Lifecycle facts per session (last use, busy, watcher count): what the
// recovery panel and the longevity gate look at.
app.MapGet("/repos/sessions", (RepoRegistry repos) => Results.Ok(repos.Describe()));

app.MapDelete("/repos/{repo}", (string repo, RepoRegistry repos) =>
    repos.Close(repo) ? Results.NoContent() : Results.NotFound(new ErrorResponse($"unknown repository session '{repo}'")));

// Every per-repository route lives here. The filter resolves the session
// once (404 when unknown) and serializes mutations through the session's
// write gate: a colliding mutation answers 409 with what is running instead
// of interleaving git processes. Network ops (/fetch, /pull, /push) are
// jobs that take the gate themselves for their whole lifetime, so the
// filter must not hold it around their POST.
RouteGroupBuilder repo = app.MapGroup("/repos/{repo}");
repo.AddEndpointFilter(async (ctx, next) =>
{
    string id = ctx.HttpContext.Request.RouteValues["repo"]?.ToString() ?? "";
    GitHost? session = ctx.HttpContext.RequestServices.GetRequiredService<RepoRegistry>().Get(id);
    if (session is null)
    {
        return Results.Json(new ErrorResponse($"unknown repository session '{id}'"), statusCode: StatusCodes.Status404NotFound);
    }

    // v0.18.18: capture before the handler (and any mutation) runs. A
    // response therefore says exactly which watcher state its read observed,
    // allowing the client to discard that action's later watcher echo.
    ctx.HttpContext.Response.Headers["X-PowerGit-Change-Version"] = session.ChangeVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
    session.Touch();
    string method = ctx.HttpContext.Request.Method;
    string path = ctx.HttpContext.Request.Path.Value ?? "";
    bool isJob = path.EndsWith("/fetch", StringComparison.Ordinal)
        || path.EndsWith("/pull", StringComparison.Ordinal)
        || path.EndsWith("/push", StringComparison.Ordinal)
        || path.EndsWith("/cancel", StringComparison.Ordinal);
    // v0.18.14: the filtered revision stream travels as a POST because its
    // ref list outgrows a URL, but it is a read like GET /revisions — it must
    // never queue behind a mutation nor answer 409 while a fetch job runs.
    bool isReadPost = HttpMethods.IsPost(method) && path.EndsWith("/revisions", StringComparison.Ordinal);
    // Review and agent-session saves are files beside git and must never 409 while a pull holds the gate.
    bool isReview = path.Contains("/reviews/", StringComparison.Ordinal)
        || path.Contains("/agent-reviews", StringComparison.Ordinal)
        || path.Contains("/branch-plans", StringComparison.Ordinal);
    try
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsOptions(method) || isJob || isReadPost || isReview)
        {
            return await next(ctx);
        }

        // Handlers in this group are synchronous, so waiting here does not
        // block on anything but the git process itself.
        return session.Mutate($"{method} {path}", () => next(ctx).GetAwaiter().GetResult());
    }
    catch (RepoBusyException busy)
    {
        return Results.Json(new BusyResponse(busy.Message, busy.Running), statusCode: StatusCodes.Status409Conflict);
    }
});

// Read routes hand HttpContext.RequestAborted down to the git process:
// when the UI abandons a request (latest selection wins) the git child is
// killed instead of finishing for nobody (v0.13.11).
// v0.16.0: `path=` filters the stream to the commits that touched one path
// (Git Extensions' file history), `follow` (default true) walks renames,
// `exact` restricts that to exact renames and copies, `full` and `simplify`
// are GE's "Show full history" / "Simplify merges". Same DTO, paging and
// refs as the unfiltered stream, plus each row's name for the file.
// v0.18.5: repeated `ref=<full name>` values limit the stream to those refs'
// history plus HEAD (a bare `ref=` is HEAD alone); an unknown name answers
// 400 naming it.
// v0.21.7: `branchFirst=true` lists the checked-out branch's commits since
// its base first, then the rest by date.
repo.MapGet("/revisions", (GitHost git, int? max, int? skip, string? path, bool? follow, bool? exact, bool? full, bool? simplify, bool? branchFirst, HttpContext ctx) =>
{
    try
    {
        bool filtered = ctx.Request.Query.ContainsKey("ref");
        string[] refs = [.. ctx.Request.Query["ref"].Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!)];
        RevisionFilter? filter = string.IsNullOrWhiteSpace(path) && !filtered && branchFirst != true
            ? null
            : new RevisionFilter(path, follow ?? true, exact ?? false, full ?? false, simplify ?? false, filtered ? refs : null, branchFirst ?? false);
        return Results.Ok(git.ListRevisions(max ?? 800, skip ?? 0, ctx.RequestAborted, filter));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/revisions", (RevisionRequest body, GitHost git, HttpContext ctx) =>
{
    try
    {
        RevisionFilter filter = new(body.Path, body.Follow ?? true, body.Exact ?? false, body.Full ?? false, body.Simplify ?? false, body.Refs ?? [], body.BranchFirst ?? false);
        return Results.Ok(git.ListRevisions(body.Max ?? 800, body.Skip ?? 0, ctx.RequestAborted, filter));
    }
    catch (OperationCanceledException) { return Results.StatusCode(499); }
    catch (Exception ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest); }
});

repo.MapGet("/commits/{id}", (string id, GitHost git, HttpContext ctx) =>
{
    try
    {
        return Results.Ok(git.GetCommit(id, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/files", (string id, GitHost git, HttpContext ctx) =>
{
    try
    {
        return Results.Ok(git.ListFiles(id, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/changes", (string id, GitHost git, int? context, bool? ws, bool? full, HttpContext ctx) =>
{
    try
    {
        return Results.Ok(git.GetChanges(id, context ?? 3, ws ?? false, full ?? false, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/tree", (string id, string? path, GitHost git, HttpContext ctx) =>
{
    try
    {
        return Results.Ok(git.ListTree(id, path, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/diff", (string id, string path, GitHost git, int? context, bool? ws, bool? full, HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(git.GetDiff(id, path, context ?? 3, ws ?? false, full ?? false, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/blob", (string id, string path, GitHost git, HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(git.GetBlob(id, path, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/diff/worktree", (string path, bool staged, GitHost git, int? context, bool? ws, bool? full, HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(git.GetWorkTreeDiff(path, staged, context ?? 3, ws ?? false, full ?? false, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// The File Tree's blob for the pending-change rows (v0.16.0): the file on
// disk (Working directory) or in the index (staged=true), like GE's
// FileViewer for its artificial revisions. Same shape as /commits/{id}/blob.
repo.MapGet("/blob/worktree", (string path, bool? staged, GitHost git, HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(git.GetWorkTreeBlob(path, staged ?? false, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/delete", (FilesDeleteRequest body, GitHost git) =>
{
    try
    {
        git.DeleteFiles(body.Paths);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/reset", (FilesResetRequest body, GitHost git) =>
{
    try
    {
        git.ResetFiles(body.Paths, GitHost.ParseResetScope(body.Scope));
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/patch", (ApplyPatchRequest body, GitHost git) =>
{
    try
    {
        git.ApplyPatch(body.Patch, body.Cached, body.Reverse, body.Index, body.ThreeWay);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/difftool/worktree", (WorkTreeDifftoolRequest body, GitHost git) =>
{
    try
    {
        git.OpenWorkTreeDifftool(body.Path, body.Staged);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.16.0: the commit dialog's file menu (Git Extensions FileStatusList).
// Mutations answer with the fresh status like /files/reset and /stage do;
// the launches answer { ok } as soon as the program is started.
repo.MapPost("/files/open", (FilesOpenRequest body, GitHost git) =>
{
    try
    {
        git.OpenFile(body.Path, body.With);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/edit", (FilesOpenRequest body, GitHost git) =>
{
    try
    {
        git.EditFile(body.Path);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/skip-worktree", (FilesFlagRequest body, GitHost git) =>
{
    try
    {
        git.SetSkipWorktree(body.Paths, body.On);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/assume-unchanged", (FilesFlagRequest body, GitHost git) =>
{
    try
    {
        git.SetAssumeUnchanged(body.Paths, body.On);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/exclude", (FilesPathsRequest body, GitHost git) =>
{
    try
    {
        git.ExcludeFiles(body.Paths);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/untrack", (FilesPathsRequest body, GitHost git) =>
{
    try
    {
        git.StopTracking(body.Paths);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/files/move", (FilesMoveRequest body, GitHost git) =>
{
    try
    {
        git.MoveFile(body.Path, body.NewPath);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/files/hidden", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.ListHiddenFiles());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.19.0 review files (docs/design/review-mode.md §2): one JSON document
// per review key under <repo>/.powergit/reviews/, stored as the UI wrote it.
// Outside the mutation gate (see the group filter): a save is a file write
// beside git, and it must not 409 while a pull runs.
repo.MapGet("/reviews/{key}", (string key, GitHost git) =>
{
    try
    {
        // No review yet is the ordinary case for every row the user selects:
        // 204 rather than 404, so the browser console (and the app log that
        // mirrors it) does not record an error per selection.
        string? text = git.ReadReview(key);
        return text is null ? Results.NoContent() : Results.Content(text, "application/json");
    }
    catch (InvalidOperationException ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPut("/reviews/{key}", async (string key, GitHost git, HttpContext ctx) =>
{
    try
    {
        const int maxReviewBytes = 8 * 1024 * 1024;
        if (ctx.Request.ContentLength > maxReviewBytes)
        {
            return Results.Json(new ErrorResponse("review body exceeds 8 MB"), statusCode: StatusCodes.Status400BadRequest);
        }

        using StreamReader reader = new(ctx.Request.Body, System.Text.Encoding.UTF8);
        string body = await reader.ReadToEndAsync(ctx.RequestAborted);
        if (body.Length > maxReviewBytes)
        {
            return Results.Json(new ErrorResponse("review body exceeds 8 MB"), statusCode: StatusCodes.Status400BadRequest);
        }

        git.WriteReview(key, body);
        return Results.NoContent();
    }
    catch (InvalidOperationException ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapDelete("/reviews/{key}", (string key, GitHost git) =>
{
    try
    {
        git.DeleteReview(key);
        return Results.NoContent();
    }
    catch (InvalidOperationException ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.20.0 agent review sessions: the HTTP door used by the inbox. The same
// GitHost methods are used by the private MCP transport in the next milestone.
repo.MapPost("/agent-reviews", (AgentReviewRequest body, GitHost git) =>
{
    try { return Results.Json(git.CreateAgentReview(body), statusCode: StatusCodes.Status201Created); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapGet("/agent-reviews", (GitHost git) => Results.Ok(git.ListAgentReviews()));

repo.MapGet("/agent-reviews/{sid}", (string sid, GitHost git) =>
{
    try
    {
        AgentReviewDto? session = git.GetAgentReview(sid);
        // v0.22.0: a branch plan reads with what moved and what has run.
        // v0.23.0: a walkthrough reads with each step's drift against HEAD.
        return session is null ? Results.Json(new ErrorResponse("agent review session not found"), statusCode: 404) : Results.Ok(WalkthroughPages.WithKeys(git.WithWalkthroughState(git.WithBranchPlanState(session)), engineToken));
    }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapPut("/agent-reviews/{sid}", (string sid, AgentReviewRequest body, GitHost git) =>
{
    try { return Results.Ok(git.UpdateAgentReview(sid, body)); }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
    catch (AgentReviewStateException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 409); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapPost("/agent-reviews/{sid}/resolve", (string sid, AgentReviewResolveRequest body, GitHost git) =>
{
    try { return Results.Ok(git.ResolveAgentReview(sid, body)); }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
    catch (AgentReviewStateException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 409); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapGet("/agent-reviews/{sid}/wait", async (string sid, int? timeoutMs, GitHost git, HttpContext ctx) =>
{
    try { return Results.Ok(await git.WaitAgentReview(sid, timeoutMs ?? 120_000, ctx.RequestAborted)); }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
    catch (OperationCanceledException) { return Results.StatusCode(499); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapGet("/agent-reviews/{sid}/diff", (string sid, string? path, int? round, GitHost git, HttpContext ctx) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("path is required");
        return Results.Ok(git.GetAgentReviewDiff(sid, path, ctx.RequestAborted, round));
    }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

// v0.21.1 rounds (docs/design/agent-review-rounds.md §6): the owner sends a
// round back or asks at once; the agent revises (MCP, or here for tests).
// The host for a review of the cross-repository inbox: the open session for
// that repository, or one of its own for the call when it is not open, so
// /repos/current and the recents do not move. Null when the id is none of the
// inbox's repositories.
static GitHost? InboxReviewHost(string repoId, RepoRegistry repos)
{
    string? root = AgentReviewRepos.List()
        .Concat(repos.List().Select(r => r.Root))
        .Concat(RecentsStore.List().Select(r => r.Root))
        .FirstOrDefault(r =>
        {
            try { return GitHost.IdFor(Path.GetFullPath(r)) == repoId; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        });
    if (root is null) return null;
    GitHost git = repos.Get(repoId) ?? new GitHost();
    if (git.Current is null) git.Open(root);
    return git;
}

static IResult AgentReviewCall(Func<object> call)
{
    try { return Results.Ok(call()); }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
    catch (AgentReviewStateException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 409); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
}

repo.MapPost("/agent-reviews/{sid}/send", (string sid, AgentReviewSendRequest body, GitHost git) =>
    AgentReviewCall(() => git.SendAgentReviewRound(sid, body.Note)));

repo.MapPost("/agent-reviews/{sid}/revise", (string sid, AgentReviewReviseRequest body, GitHost git, HttpContext ctx) =>
    AgentReviewCall(() => git.ReviseAgentReview(sid, body, ctx.RequestAborted)));

repo.MapPost("/agent-reviews/{sid}/ask", (string sid, AgentReviewAskRequest body, GitHost git) =>
    AgentReviewCall(() => git.AskAgentReview(sid, body)));

repo.MapDelete("/agent-reviews/{sid}/comments/{cid}", (string sid, string cid, GitHost git) =>
    AgentReviewCall(() => git.WithdrawAgentReviewComment(sid, cid)));

repo.MapPost("/agent-reviews/{sid}/comments/{cid}/replies", (string sid, string cid, AgentReviewOwnerReplyRequest body, GitHost git) =>
    AgentReviewCall(() => git.ReplyAgentReviewAsOwner(sid, cid, body.Body)));

// v0.21.14: a reviewer agent's comment on the open round, or its reply on comment replyTo.
repo.MapPost("/agent-reviews/{sid}/reviewer-comments", (string sid, AgentReviewReviewerRequest body, GitHost git) =>
    AgentReviewCall(() => body.ReplyTo is { Length: > 0 } replyTo
        ? git.ReplyAgentReviewAsReviewer(sid, body.Reviewer, replyTo, body.Body)
        : git.CommentAgentReviewAsReviewer(sid, body.Reviewer, body.Path, body.Line, body.Body)));

// v0.21.2: the review's PowerChannel channel (design §4).
repo.MapGet("/agent-reviews/{sid}/board", (string sid, long? after, GitHost git) =>
    AgentReviewCall(() => git.GetAgentReviewBoard(sid, after ?? 0)));

repo.MapPost("/agent-reviews/{sid}/board", (string sid, BoardPostRequest body, GitHost git) =>
    AgentReviewCall(() => git.PostAgentReviewBoard(sid, body.Text ?? "")));

// v0.22.0: branch plans (GitHost.BranchPlans.cs). A plan is an agent review
// of kind "plan": send, resolve, board and wait are the review's routes.
repo.MapPost("/branch-plans/preview", (BranchPlanPreviewRequest body, GitHost git) =>
    AgentReviewCall(() => git.PreviewBranchPlan(body.Steps)));

repo.MapPost("/branch-plans", (BranchPlanRequest body, GitHost git) =>
{
    try { return Results.Json(git.CreateBranchPlan(body), statusCode: StatusCodes.Status201Created); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapPost("/branch-plans/{sid}/revise", (string sid, BranchPlanReviseRequest body, GitHost git) =>
    AgentReviewCall(() => git.ReviseBranchPlan(sid, body)));

repo.MapPost("/branch-plans/{sid}/comments", (string sid, BranchPlanCommentRequest body, GitHost git) =>
    AgentReviewCall(() => git.CommentBranchPlanStep(sid, body)));

// v0.22.5: the agent adds or updates a pull request on the plan (any host).
repo.MapPost("/branch-plans/{sid}/prs", (string sid, BranchPlanPrDto body, GitHost git) =>
    AgentReviewCall(() => git.SetBranchPlanPr(sid, body)));

repo.MapPost("/branch-plans/{sid}/recheck", (string sid, GitHost git) =>
    AgentReviewCall(() => git.RecheckBranchPlan(sid)));

// v0.23.0: walkthroughs (GitHost.Walkthroughs.cs). A walkthrough is an agent
// review of kind "walkthrough": the review's routes read, close and board it.
repo.MapPost("/walkthroughs", (WalkthroughRequest body, GitHost git) =>
{
    try { return Results.Json(git.CreateWalkthrough(body), statusCode: StatusCodes.Status201Created); }
    catch (InvalidOperationException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 400); }
});

repo.MapPost("/walkthroughs/{sid}/steps", (string sid, WalkthroughAddRequest body, GitHost git) =>
    AgentReviewCall(() => git.AddWalkthroughSteps(sid, body)));

repo.MapPut("/walkthroughs/{sid}/steps/{step}", (string sid, string step, WalkthroughUpdateRequest body, GitHost git) =>
    AgentReviewCall(() => git.UpdateWalkthroughStep(sid, step, body)));

repo.MapDelete("/walkthroughs/{sid}/steps/{step}", (string sid, string step, GitHost git) =>
    AgentReviewCall(() => git.RemoveWalkthroughStep(sid, step)));

repo.MapPost("/walkthroughs/{sid}/questions", (string sid, WalkthroughQuestionRequest body, GitHost git) =>
    AgentReviewCall(() => git.AskWalkthrough(sid, body)));

repo.MapPost("/walkthroughs/{sid}/questions/{cid}/answers", (string sid, string cid, WalkthroughAnswerRequest body, GitHost git) =>
    AgentReviewCall(() => git.AnswerWalkthrough(sid, cid, body.Author, body.Body)));

repo.MapPost("/walkthroughs/{sid}/position", (string sid, WalkthroughPositionRequest body, GitHost git) =>
    AgentReviewCall(() => git.SetWalkthroughPosition(sid, body.Step)));

repo.MapGet("/walkthroughs/{sid}/files", (string sid, GitHost git) =>
    AgentReviewCall(() => git.WalkthroughFiles(sid)));

// v0.23.1: a step's picture. Only names a step of this walkthrough carries are
// served, as the type sniffed when it was stored; an SVG is shown through <img>
// (no scripts), and nosniff keeps a browser from reading it any other way.
repo.MapGet("/walkthroughs/{sid}/assets/{name}", (string sid, string name, GitHost git, HttpContext ctx) =>
{
    try
    {
        if (git.WalkthroughAsset(sid, name) is not { } asset) return Results.Json(new ErrorResponse("no such picture"), statusCode: 404);
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        return Results.File(asset.Path, asset.Type);
    }
    catch (KeyNotFoundException ex) { return Results.Json(new ErrorResponse(ex.Message), statusCode: 404); }
});

// v0.25.0: an HTML step's page, for a sandboxed frame (WalkthroughPages.cs).
// The token gate lets this path through; the key opens this one page only.
repo.MapGet("/walkthroughs/{sid}/pages/{step}", (string sid, string step, string? key, string? mode, GitHost git, HttpContext ctx) =>
{
    try
    {
        string? html = GitHost.WalkthroughOf(git.GetAgentReview(sid) ?? throw new KeyNotFoundException())?.Steps.FirstOrDefault(s => s.Id == step)?.Html?.Html;
        if (html is null || !WalkthroughPages.Matches(engineToken, sid, step, html, key)) return Results.NotFound();
        ctx.Response.Headers["Content-Security-Policy"] = WalkthroughPages.Csp;
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        return Results.Content(WalkthroughPages.Document(html, mode ?? "light"), "text/html; charset=utf-8");
    }
    catch (KeyNotFoundException) { return Results.NotFound(); }
});

repo.MapGet("/board/status", (GitHost git) => Results.Ok(git.BoardStatus()));

repo.MapPost("/ignore", (IgnoreRequest body, GitHost git) =>
{
    try
    {
        git.AddToIgnore(body.Pattern);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/ignore/preview", (IgnoreRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.PreviewIgnore(body.Pattern));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/remotes", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.ListRemotes());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPut("/remotes", (RemoteUpdate body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.SaveRemote(body.Name, body.Url));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// Job routes answer 202 with a session-qualified Location (v0.13.10: the
// old "/jobs/{id}" pointed outside the /repos/{repo} group).
repo.MapPost("/fetch", (FetchRequest body, GitHost git, string repo) =>
{
    if (string.IsNullOrWhiteSpace(body.Remote))
    {
        return Results.BadRequest(new ErrorResponse("remote is required"));
    }

    try
    {
        string id = git.StartJob("fetch", ct => git.FetchRemote(body.Remote, ct), $"git fetch --prune {body.Remote}");
        return Results.Accepted($"/repos/{repo}/jobs/{id}", new JobStartedDto(id, "fetch"));
    }
    catch (RepoBusyException busy)
    {
        return Results.Json(new BusyResponse(busy.Message, busy.Running), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/branches/create", (CreateRefRequest body, GitHost git) =>
{
    try
    {
        git.CreateBranch(body.Name, body.Commit, body.Checkout, body.Orphan);
        return Results.Ok(git.GetRefs());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/tags/create", (CreateRefRequest body, GitHost git) =>
{
    try
    {
        git.CreateTag(body.Name, body.Commit, body.Message);
        return Results.Ok(git.GetRefs());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/branches/delete", (NameRequest body, GitHost git) =>
{
    try
    {
        git.DeleteBranch(body.Name);
        return Results.Ok(git.GetRefs());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.21.16: push one tag. A network job like /push (the path ends in
// "/push", so the filter above lets the job take the gate itself).
repo.MapPost("/tags/push", (PushTagRequest body, GitHost git, string repo) =>
{
    if (string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.Remote))
    {
        return Results.BadRequest(new ErrorResponse("tag name and remote are required"));
    }

    try
    {
        string id = git.StartJob("push", ct => git.PushTag(body.Name, body.Remote, ct), $"git push {body.Remote} refs/tags/{body.Name}");
        return Results.Accepted($"/repos/{repo}/jobs/{id}", new JobStartedDto(id, "push"));
    }
    catch (RepoBusyException busy)
    {
        return Results.Json(new BusyResponse(busy.Message, busy.Running), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/tags/delete", (NameRequest body, GitHost git) =>
{
    try
    {
        git.DeleteTag(body.Name);
        return Results.Ok(git.GetRefs());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/status", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/refs", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.GetRefs());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// `scope` (v0.15.0): "local" or "global" reads what that file sets, so the
// settings dialog can edit one scope; without it the effective value wins.
repo.MapGet("/config", (GitHost git, string? scope) =>
{
    try
    {
        if (scope is not null and not "local" and not "global")
        {
            return Results.Json(new ErrorResponse("scope must be local or global"), statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.Ok(git.GetConfig(scope));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPut("/config", (GitConfigUpdate body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.SetConfig(body));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/tools/vscode", () => Results.Ok(VsCodeLocator.Detect()));

// Every diff/merge tool and editor found on this machine (v0.15.0 settings).
repo.MapGet("/tools", (GitHost git) => Results.Ok(git.ListTools()));

repo.MapPost("/tools/vscode", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.DetectAndMaybeApplyVsCode());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// Opens a file's diff (commit^ vs commit, or commit vs the working tree
// with `local`) in the configured external diff tool (git difftool). The
// engine starts the tool detached and responds as soon as the process is
// launched, not when the tool window closes.
repo.MapPost("/difftool", (DifftoolRequest body, GitHost git) =>
{
    try
    {
        git.OpenDifftool(body.Commit, body.Path, body.Local);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/stage", (StageRequest body, GitHost git) =>
{
    try
    {
        git.Stage(body.Paths, body.Unstage, body.All);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/commit", (CommitRequest body, GitHost git) =>
{
    try
    {
        string id = git.Commit(body.Message, body.Amend);
        return Results.Ok(new { id });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/checkout", (CheckoutRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.Checkout(body));
    }
    catch (DirtyTreeException dirty)
    {
        return Results.Json(new DirtyResponse(dirty.Message, dirty.Files), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.18.11: how two refs diverge, for the Checkout dialog's "Reset local
// branch x to origin/x" note and Delete branch's "merged into" line.
repo.MapGet("/branches/divergence", (string local, string remote, GitHost git) =>
{
    try
    {
        return Results.Ok(git.Divergence(local, remote));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/reset", (ResetRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.ResetTo(body.Commit, body.Mode));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.15.0 sequencer routes. All synchronous, all answering the new
// RepoStatusDto: a stopped merge/rebase/cherry-pick/revert is 200 with
// State + Operation + Conflicts, not the 400-and-auto-abort of v0.4.7.
repo.MapPost("/merge", (MergeRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.Merge(body));
    }
    catch (DirtyTreeException dirty)
    {
        return Results.Json(new DirtyResponse(dirty.Message, dirty.Files), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/merge/continue", (MergeContinueRequest? body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.MergeContinue(body?.Message));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/merge/abort", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.MergeAbort());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/rebase", (RebaseRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.Rebase(body));
    }
    catch (DirtyTreeException dirty)
    {
        return Results.Json(new DirtyResponse(dirty.Message, dirty.Files), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// POST, not GET: capturing git's own todo runs a rebase that immediately
// fails its sequence editor, which touches the git dir, so it must take the
// session's Mutate gate like any other mutation.
repo.MapPost("/rebase/todo", (RebaseTodoRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.CaptureRebaseTodo(body));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/rebase/{action}", (string action, GitHost git) =>
{
    try
    {
        return Results.Ok(git.SequencerAction("rebase", action));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/cherry-pick/{action}", (string action, GitHost git) =>
{
    try
    {
        return Results.Ok(git.SequencerAction("cherry-pick", action));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/revert/{action}", (string action, GitHost git) =>
{
    try
    {
        return Results.Ok(git.SequencerAction("revert", action));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/conflicts", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.ListConflicts());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/conflicts/blob", (string path, int? stage, GitHost git, HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return Results.BadRequest(new ErrorResponse("path is required"));
    }

    try
    {
        return Results.Ok(git.GetConflictBlob(path, stage ?? 2, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/conflicts/resolve", (ConflictResolveRequest body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.ResolveConflicts(body.Paths, body.Take));
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// Detached like /difftool: the tool window can stay open indefinitely.
repo.MapPost("/mergetool", (MergetoolRequest body, GitHost git) =>
{
    try
    {
        git.OpenMergetool(body.Path);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// Compare two revisions, or one against the working tree (no `to`).
// Without `path`: CommitChangesDto (files + first diff); with it: DiffDto.
repo.MapGet("/compare", (string from, string? to, string? path, GitHost git, int? context, bool? ws, bool? full, HttpContext ctx) =>
{
    try
    {
        return Results.Ok(git.Compare(from, to, path, context ?? 3, ws ?? false, full ?? false, ctx.RequestAborted));
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/commits/{id}/archive", (string id, string? format, GitHost git) =>
{
    try
    {
        Stream stream = git.OpenArchive(id, format ?? "zip", out string fileName, out string contentType);
        return Results.File(stream, contentType, fileName);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

// v0.18.6 "Save as patch…": one commit in mailbox format, streamed under
// git's own file name; the pending rows' diff under <repo>-<scope>.patch.
// Downloads cannot set headers, so these two accept ?token= like /events.
repo.MapGet("/commits/{id}/patch", (string id, GitHost git) =>
{
    try
    {
        Stream stream = git.OpenPatch(id, out string fileName, out string contentType);
        return Results.File(stream, contentType, fileName);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/worktree/patch", (string? scope, GitHost git) =>
{
    try
    {
        Stream stream = git.OpenWorktreePatch(scope, out string fileName, out string contentType);
        return Results.File(stream, contentType, fileName);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/commits/{id}/cherry-pick", (string id, CommitOperationRequest? body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.CherryPick(id, body?.Autostash ?? false));
    }
    catch (DirtyTreeException dirty)
    {
        return Results.Json(new DirtyResponse(dirty.Message, dirty.Files), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/commits/{id}/revert", (string id, CommitOperationRequest? body, GitHost git) =>
{
    try
    {
        return Results.Ok(git.Revert(id, body?.Autostash ?? false));
    }
    catch (DirtyTreeException dirty)
    {
        return Results.Json(new DirtyResponse(dirty.Message, dirty.Files), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/stashes", (GitHost git) =>
{
    try
    {
        return Results.Ok(git.ListStashes());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/stash", (StashRequest body, GitHost git) =>
{
    try
    {
        git.StashChanges(body.Message, body.KeepIndex, body.IncludeUntracked);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/stash/apply", (StashApplyRequest body, GitHost git) =>
{
    try
    {
        git.ApplyStash(body.Reference, body.Pop);
        return Results.Ok(git.GetStatus());
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/stash/drop", (NameRequest body, GitHost git) =>
{
    try
    {
        git.DropStash(body.Name);
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/pull", (PullRequest? body, GitHost git, string repo) =>
{
    try
    {
        bool rebase = body?.Rebase ?? false;
        string id = git.StartJob("pull", ct => git.Pull(rebase, ct), rebase ? "git pull --rebase" : "git pull --ff-only");
        return Results.Accepted($"/repos/{repo}/jobs/{id}", new JobStartedDto(id, "pull"));
    }
    catch (RepoBusyException busy)
    {
        return Results.Json(new BusyResponse(busy.Message, busy.Running), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapPost("/push", (PushRequest? body, GitHost git, string repo) =>
{
    try
    {
        bool forceWithLease = body?.ForceWithLease ?? false;
        string id = git.StartJob("push", ct => git.Push(forceWithLease, ct), forceWithLease ? "git push --force-with-lease" : "git push");
        return Results.Accepted($"/repos/{repo}/jobs/{id}", new JobStartedDto(id, "push"));
    }
    catch (RepoBusyException busy)
    {
        return Results.Json(new BusyResponse(busy.Message, busy.Running), statusCode: StatusCodes.Status409Conflict);
    }
    catch (Exception ex)
    {
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }
});

repo.MapGet("/jobs/{id}", (string id, GitHost git) =>
    git.GetJob(id) is { } job ? Results.Ok(job) : Results.Json(new ErrorResponse("no such job"), statusCode: StatusCodes.Status404NotFound));

repo.MapGet("/jobs", (GitHost git) => Results.Ok(git.ListJobs()));

// v0.15.1: the Git console's rolling log — the last 50 git invocations this
// session made, sanitized (GitCommandSanitizer), reads included. `after` is
// the highest id the caller already has, so the console polls for a delta
// instead of re-reading the whole buffer. A GET, so it bypasses the write
// gate and can be read while a fetch holds it.
repo.MapGet("/gitlog", (GitHost git, long? after) => Results.Ok(git.CommandLog(after)));

// Cancels a running job: the git process tree is killed and the job ends
// "failed" with cancelled=true. Listed with the job routes in the group
// filter so it does not queue behind the job's own write gate.
repo.MapPost("/jobs/{id}/cancel", (string id, GitHost git) =>
    git.CancelJob(id)
        ? Results.Ok(new { ok = true })
        : Results.Json(new ErrorResponse("no running job with that id"), statusCode: StatusCodes.Status404NotFound));

// Server-sent events: streams the repo's ChangeVersion whenever git metadata
// (HEAD, refs, packed-refs, index) changes on disk, so the UI live-refreshes
// on external git activity without polling the data endpoints.
repo.MapGet("/events", async (GitHost git, HttpContext ctx) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    try
    {
        long last = git.ChangeVersion;
        await ctx.Response.WriteAsync($"data: {last}\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        while (!ctx.RequestAborted.IsCancellationRequested)
        {
            await Task.Delay(500, ctx.RequestAborted);
            long version = git.ChangeVersion;
            if (version != last)
            {
                last = version;
                await ctx.Response.WriteAsync($"data: {version}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
    }
    catch (OperationCanceledException)
    {
        // Client disconnected; EventSource reconnects on its own.
    }
});

// Parent-death watchdog. If PowerGit's window process goes away without a
// clean shutdown - force-killed from Task Manager, `kill -9`, or a crash -
// Tauri never reaches RunEvent::Exit and so never kills this sidecar. The
// orphan keeps holding the engine port, and the NEXT launch fails with
// "address already in use": exactly the crash the owner reported on the
// v0.11.0 AppImage. Port probing (v0.12.0) recovers from it, but leaving a
// stray engine serving a dead UI is still wrong, so exit with our parent.
// No polling and no PID-reuse window: the handle is opened once, up front.
string? parentPidArg = builder.Configuration["parent-pid"];
if (int.TryParse(parentPidArg, out int parentPid))
{
    IHostApplicationLifetime lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
    _ = Task.Run(async () =>
    {
        try
        {
            using Process parent = Process.GetProcessById(parentPid);
            await parent.WaitForExitAsync();
        }
        catch
        {
            // Already exited, or not observable from here. Either way there
            // is no live parent to serve, so stop rather than linger.
        }

        lifetime.StopApplication();
    });
}

// v0.13.11: idle-session eviction. POWERGIT_SESSION_IDLE_MINUTES (default
// 30, 0 disables) — sessions with a running job and the last opened one are
// never evicted (RepoRegistry.PruneIdle).
int idleMinutes = int.TryParse(Environment.GetEnvironmentVariable("POWERGIT_SESSION_IDLE_MINUTES"), out int parsedIdle) ? parsedIdle : 30;
if (idleMinutes > 0)
{
    RepoRegistry registry = app.Services.GetRequiredService<RepoRegistry>();
    IHostApplicationLifetime pruneLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
    _ = Task.Run(async () =>
    {
        using PeriodicTimer timer = new(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(pruneLifetime.ApplicationStopping))
            {
                foreach (string closed in registry.PruneIdle(TimeSpan.FromMinutes(idleMinutes)))
                {
                    Console.Error.WriteLine($"[engine] evicted idle session {closed}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    });
}

app.Run();

public partial class Program;
