using System.Text.Json;

namespace PowerGit.Engine;

/// <summary>
///  v0.24.0, owner: "Try to add robustness to the engines". Every failure the
///  engine did not answer itself now reaches the client as the engine's usual
///  <c>{"error": "..."}</c>: a request body that is not JSON was a plain-text
///  stack trace (or an empty 400 in the packaged build), and any unexpected
///  exception — a damaged review file was one — an empty or stack-trace 500
///  the UI could only show as "HTTP 500". The process also logs what used to
///  vanish: an exception on a background thread or an unobserved task.
/// </summary>
public sealed class EngineErrors(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            // The client went away; there is no one to answer.
        }
        catch (Exception ex)
        {
            (int status, string message) = Describe(ex);
            if (status >= 500) Console.Error.WriteLine($"[engine] {ctx.Request.Method} {ctx.Request.Path}: {ex}");
            if (ctx.Response.HasStarted) return;
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = null;
            await ctx.Response.WriteAsJsonAsync(new ErrorResponse(message), ctx.RequestAborted);
        }
    }

    /// <summary>The status and the one-line message a failure is answered with.</summary>
    public static (int Status, string Message) Describe(Exception ex) => ex switch
    {
        BadHttpRequestException { InnerException: JsonException json } => (400, $"the request body is not valid JSON: {json.Message}"),
        BadHttpRequestException bad => (bad.StatusCode, bad.Message),
        JsonException json => (400, $"invalid JSON: {json.Message}"),
        DamagedFileException damaged => (409, damaged.Message),
        KeyNotFoundException notFound => (404, notFound.Message),
        _ => (500, $"engine error ({ex.GetType().Name}): {ex.Message}"),
    };

    /// <summary>Logs exceptions that never reach a request: background threads and unobserved tasks.</summary>
    public static void WatchProcess()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Console.Error.WriteLine($"[engine] unhandled exception{(e.IsTerminating ? " (terminating)" : "")}: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Console.Error.WriteLine($"[engine] unobserved task exception: {e.Exception}");
            e.SetObserved();
        };
    }
}

/// <summary>A file the engine keeps (a review, the recents) could not be read: what it is, and where.</summary>
public sealed class DamagedFileException(string message, Exception? inner = null) : Exception(message, inner);
