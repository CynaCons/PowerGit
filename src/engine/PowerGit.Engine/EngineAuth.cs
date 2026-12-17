using System.Security.Cryptography;
using System.Text;

namespace PowerGit.Engine;

/// <summary>
/// Bearer-token gate for every route except <c>GET /health</c> (the Tauri
/// shell's port probe) and CORS preflights. The engine runs git with the
/// user's credentials on 127.0.0.1, which any web page can reach, so a
/// per-launch secret is what keeps a drive-by page from calling /reset.
/// <c>/events</c> is an EventSource and cannot send headers, so it accepts
/// the token as a <c>?token=</c> query parameter instead; so do the
/// streamed downloads (archive, patch), which a browser fetches by
/// navigating (<see cref="AcceptsQueryToken"/>).
/// </summary>
public sealed class EngineAuth(RequestDelegate next, string token)
{
    public const string EnvVar = "POWERGIT_ENGINE_TOKEN";

    private readonly byte[] _token = Encoding.UTF8.GetBytes(token);

    public static string ResolveToken(string? cliToken)
    {
        string? fromEnv = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        if (!string.IsNullOrWhiteSpace(cliToken))
        {
            return cliToken.Trim();
        }

        string generated = RandomNumberGenerator.GetHexString(64, lowercase: true);
        Console.Error.WriteLine($"[engine] {EnvVar} not set; generated token {generated}");
        Console.Error.WriteLine("[engine] clients must send it as 'Authorization: Bearer <token>'");
        return generated;
    }

    public async Task InvokeAsync(HttpContext ctx)
    {
        // v0.25.0: a walkthrough's HTML page is loaded by a sandboxed frame,
        // which cannot send the token; the route checks its own page key.
        if (HttpMethods.IsOptions(ctx.Request.Method) || ctx.Request.Path == "/health"
            || (HttpMethods.IsGet(ctx.Request.Method) && WalkthroughPages.IsPagePath(ctx.Request.Path.Value)))
        {
            await next(ctx);
            return;
        }

        string? presented = null;
        string auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            presented = auth["Bearer ".Length..].Trim();
        }
        else if (AcceptsQueryToken(ctx.Request.Path.Value))
        {
            presented = ctx.Request.Query["token"];
        }

        if (presented is null || !Matches(presented))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new ErrorResponse("missing or invalid engine token"));
            return;
        }

        await next(ctx);
    }

    /// <summary>
    ///  The routes a plain navigation reaches, which cannot carry a header:
    ///  the EventSource (<c>/repos/{id}/events</c>) and the two streamed
    ///  downloads (<c>/commits/{id}/archive</c>, <c>/commits/{id}/patch</c>
    ///  and <c>/worktree/patch</c>, v0.18.6). Everything else is header-only.
    /// </summary>
    internal static bool AcceptsQueryToken(string? path)
        => path is not null
            && (path.EndsWith("/events", StringComparison.Ordinal)
                || path.EndsWith("/archive", StringComparison.Ordinal)
                || path.EndsWith("/patch", StringComparison.Ordinal));

    private bool Matches(string presented)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(presented);
        return bytes.Length == _token.Length && CryptographicOperations.FixedTimeEquals(bytes, _token);
    }
}
