using Xunit;

namespace PowerGit.Engine.Tests;

/// <summary>
///  v0.25.0, owner 2026-12-17: "for walkthrough we should also support normal
///  diff views on the right side. Any sort of HTML canvas would be good too."
///  A diff step is git's own diff of one file between two commits; an HTML step
///  may come from a file and runs from the engine's page route behind a key.
/// </summary>
public sealed class WalkthroughDiffTests
{
    private static (TempRepo Repo, GitHost Host) Setup()
    {
        TempRepo repo = new();
        repo.Write("src/pay.ts", "export function pay(n: number) {\n  return charge(n)\n}\n");
        repo.StageAndCommit("pay");
        repo.Write("src/pay.ts", "export function pay(n: number) {\n  if (n <= 0) throw new Error(\"amount\")\n  return charge(n)\n}\n");
        repo.Write("page.html", "<canvas id=\"c\"></canvas><script>c.getContext('2d')</script>\n");
        repo.StageAndCommit("pay: refuse zero");
        GitHost host = new();
        host.Open(repo.Dir);
        host.BoardPath = Path.Combine(Path.GetTempPath(), $"pg-none-{Guid.NewGuid():N}", "board.db");
        return (repo, host);
    }

    private static WalkthroughStepRequest Diff(WalkthroughDiffRequest diff) =>
        new("Zero is refused now", "The guard.", "diff", null, null, null, null, null, null, null, null, Diff: diff);

    private static WalkthroughRequest Request(params WalkthroughStepRequest[] steps) =>
        new("How pay changed", null, "It refuses zero.", "claude", null, null, steps);

    [Fact]
    public void A_diff_step_stores_what_the_pinned_commit_changed_in_its_file()
    {
        (TempRepo repo, GitHost host) = Setup();
        using (repo)
        {
            WalkthroughDto walk = GitHost.WalkthroughOf(host.CreateWalkthrough(Request(Diff(new("src/pay.ts", null, null, null)))))!;
            WalkthroughDiffDto d = walk.Steps[0].Diff!;
            Assert.Equal("diff", walk.Steps[0].Kind);
            Assert.Equal(walk.At, d.To);
            Assert.Equal(host.Run(repo.Dir, "rev-parse", walk.At + "^").StdOut.Trim(), d.From);
            Assert.Contains("+  if (n <= 0) throw new Error(\"amount\")", d.Text);
            Assert.StartsWith("diff --git a/src/pay.ts b/src/pay.ts", d.Text);
            Assert.Equal((1, 0), (d.Added, d.Removed));

            // An explicit range, by any revision name, with no context.
            WalkthroughDto range = GitHost.WalkthroughOf(host.CreateWalkthrough(Request(Diff(new("src/pay.ts", "HEAD~2", "main", 0)))))!;
            WalkthroughDiffDto r = range.Steps[0].Diff!;
            Assert.Equal(walk.At, r.To);
            Assert.Contains("new file mode", r.Text);
        }
    }

    [Fact]
    public void A_root_commit_diffs_against_nothing()
    {
        (TempRepo repo, GitHost host) = Setup();
        using (repo)
        {
            WalkthroughDiffDto d = GitHost.WalkthroughOf(host.CreateWalkthrough(Request(Diff(new("a.txt", null, "HEAD~2", null)))))!.Steps[0].Diff!;
            Assert.Null(d.From);
            Assert.Contains("+a", d.Text);
        }
    }

    [Theory]
    [InlineData("README.md", null, null, "did not change")]
    [InlineData("src/pay.ts", "nope", null, "nope is not a commit")]
    [InlineData("src/pay.ts", "--output=x", null, "is not a revision")]
    [InlineData("src/pay.ts", null, null, "context must be 0 to 50", 99)]
    [InlineData(null, null, null, "a diff needs file")]
    public void Bad_diffs_refuse_the_call(string? file, string? from, string? to, string message, int? context = null)
    {
        (TempRepo repo, GitHost host) = Setup();
        using (repo)
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Diff(new(file, from, to, context)))));
            Assert.Contains(message, ex.Message);
        }
    }

    [Fact]
    public void Only_a_diff_step_has_diff()
    {
        (TempRepo repo, GitHost host) = Setup();
        using (repo)
        {
            WalkthroughStepRequest note = new("A note", "Body.", "note", null, null, null, null, null, null, null, null, Diff: new("src/pay.ts", null, null, null));
            Assert.Contains("only a diff step has diff", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(note))).Message);
            WalkthroughStepRequest bare = new("A diff", "Body.", "diff", null, null, null, null, null, null, null, null);
            Assert.Contains("needs diff", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(bare))).Message);
        }
    }

    [Fact]
    public void An_html_page_can_come_from_a_repository_file_and_opens_only_with_its_key()
    {
        (TempRepo repo, GitHost host) = Setup();
        using (repo)
        {
            WalkthroughStepRequest page = new("The canvas", "Live.", "html", null, null, null, null, null, null, null, null, Html: new(null, null, null, File: "page.html"));
            AgentReviewDto session = host.CreateWalkthrough(Request(page));
            WalkthroughHtmlDto html = GitHost.WalkthroughOf(session)!.Steps[0].Html!;
            Assert.StartsWith("<canvas id=\"c\">", html.Html);
            Assert.Equal("page.html", html.File);
            Assert.Null(html.Key);

            WalkthroughHtmlDto keyed = GitHost.WalkthroughOf(WalkthroughPages.WithKeys(session, "token-a"))!.Steps[0].Html!;
            Assert.Equal(32, keyed.Key!.Length);
            Assert.True(WalkthroughPages.Matches("token-a", session.Id, "s1", html.Html!, keyed.Key));
            Assert.False(WalkthroughPages.Matches("token-b", session.Id, "s1", html.Html!, keyed.Key));
            Assert.False(WalkthroughPages.Matches("token-a", session.Id, "s2", html.Html!, keyed.Key));
            Assert.False(WalkthroughPages.Matches("token-a", session.Id, "s1", html.Html + " ", keyed.Key));
            Assert.False(WalkthroughPages.Matches("token-a", session.Id, "s1", html.Html!, null));

            WalkthroughStepRequest two = new("Two", "x", "html", null, null, null, null, null, null, null, null, Html: new("<p>x</p>", null, null, File: "page.html"));
            Assert.Contains("exactly one of html", Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(two))).Message);
        }
    }

    [Fact]
    public void The_page_runs_scripts_sandboxed_with_no_network()
    {
        Assert.Contains("script-src 'unsafe-inline'", WalkthroughPages.Csp);
        Assert.Contains("default-src 'none'", WalkthroughPages.Csp);
        Assert.EndsWith("sandbox allow-scripts", WalkthroughPages.Csp);
        Assert.DoesNotContain("connect-src", WalkthroughPages.Csp);
        string doc = WalkthroughPages.Document("<canvas></canvas>", "dark");
        Assert.Contains("<meta name=\"color-scheme\" content=\"dark\">", doc);
        Assert.Contains("<body><canvas></canvas></body>", doc);
        Assert.True(WalkthroughPages.IsPagePath("/repos/r1/walkthroughs/abc/pages/s3"));
        Assert.False(WalkthroughPages.IsPagePath("/repos/r1/walkthroughs/abc/files"));
        Assert.False(WalkthroughPages.IsPagePath("/repos/r1/walkthroughs/abc/pages/s3/x"));
        Assert.False(WalkthroughPages.IsPagePath("/repos/r1/agent-reviews/abc"));
    }
}
