using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerGit.Engine;

/// <summary>
///  v0.25.0, owner 2026-12-17: "Any sort of HTML canvas would be good too." An
///  HTML step's page may now run scripts (a canvas, an animation, a chart).
///  The app's own CSP would block an inline script in a srcdoc frame, so the
///  engine serves the page itself, from
///  <c>/repos/{repo}/walkthroughs/{sid}/pages/{step}?key=…&amp;mode=…</c>,
///  under a CSP that sandboxes it (an opaque origin: it cannot read the app,
///  the engine or its cookies) and allows no network at all. A frame cannot
///  send the engine token, and must never see it (its script could read its
///  own URL), so the route takes a key instead: an HMAC of the session, the
///  step and the page under the engine token. It opens that one page and
///  nothing else, and changes when the page does.
/// </summary>
public static partial class WalkthroughPages
{
    /// <summary>What the page may do: run its own inline code, draw, and nothing that leaves the frame.</summary>
    public const string Csp =
        "default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval'; style-src 'unsafe-inline'; " +
        "img-src data: blob:; font-src data:; media-src data: blob:; worker-src blob:; " +
        "form-action 'none'; base-uri 'none'; sandbox allow-scripts";

    [GeneratedRegex(@"^/repos/[^/]+/walkthroughs/[^/]+/pages/s[0-9]+$")]
    private static partial Regex PagePath();

    /// <summary>The page route checks its own key; the token gate lets it through.</summary>
    public static bool IsPagePath(string? path) => path is not null && PagePath().IsMatch(path);

    public static string Key(string token, string sid, string step, string html)
    {
        byte[] page = SHA256.HashData(Encoding.UTF8.GetBytes(html));
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"walkthrough-page\n{sid}\n{step}\n{Convert.ToHexStringLower(page)}"));
        return Convert.ToHexStringLower(mac)[..32];
    }

    public static bool Matches(string token, string sid, string step, string html, string? key) =>
        key is { Length: 32 } && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Key(token, sid, step, html)), Encoding.ASCII.GetBytes(key));

    /// <summary>The session as the reader gets it: every HTML step carries its page key.</summary>
    public static AgentReviewDto WithKeys(AgentReviewDto session, string token)
    {
        if (GitHost.WalkthroughOf(session) is not { } walk || !walk.Steps.Any(s => s.Html?.Html is not null)) return session;
        List<WalkthroughStepDto> steps = [.. walk.Steps.Select(s => s.Html?.Html is { } html
            ? s with { Html = s.Html with { Key = Key(token, session.Id, s.Id, html) } }
            : s)];
        AgentReviewRoundDto last = session.Rounds![^1];
        return session with { Rounds = [.. session.Rounds.Take(session.Rounds.Count - 1), last with { Walkthrough = walk with { Steps = steps } }] };
    }

    /// <summary>
    ///  The document the frame shows: the agent's page with the app's text
    ///  colour and font and the theme's colour scheme, so a page without its own
    ///  background reads in dark mode too. Mirrors mediaModel.ts htmlDocument.
    /// </summary>
    public static string Document(string html, string mode)
    {
        string scheme = mode == "dark" ? "dark" : "light";
        string ink = scheme == "dark" ? "#e6e8eb" : "#1d2125";
        return string.Concat(
            "<!doctype html>",
            "<html><head><meta charset=\"utf-8\">",
            $"<meta http-equiv=\"Content-Security-Policy\" content=\"{Csp.Replace("; sandbox allow-scripts", "")}\">",
            $"<meta name=\"color-scheme\" content=\"{scheme}\">",
            $"<style>:root{{color-scheme:{scheme}}}html,body{{margin:0;background:transparent}}body{{padding:12px 14px;color:{ink};font:14px/1.5 system-ui,\"Segoe UI\",Ubuntu,sans-serif}}table{{border-collapse:collapse}}td,th{{border:1px solid rgba(127,127,127,.35);padding:4px 8px;text-align:left}}img,svg,canvas{{max-width:100%}}</style>",
            "</head><body>",
            html,
            "</body></html>");
    }
}
