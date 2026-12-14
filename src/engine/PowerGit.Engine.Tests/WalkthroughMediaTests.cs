using Xunit;

namespace PowerGit.Engine.Tests;

/// <summary>
///  v0.23.1, owner: "For the walkthrough, can we also enable agents to embed
///  HTML or images in the walkthrough?" Pictures come from the repository at
///  the pinned commit, a file on this machine, or base64; they are stored once
///  by content and served only for the steps that carry them. HTML is kept as
///  written, for the reader's sandbox.
/// </summary>
public sealed class WalkthroughMediaTests
{
    // A 1×1 transparent PNG.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    private static TempRepo Repo()
    {
        TempRepo repo = new();
        repo.Write("README.md", "# shop\n");
        File.WriteAllBytes(Path.Combine(repo.Dir, "docs-shot.png"), Convert.FromBase64String(Png));
        repo.Write("flow.svg", "<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>\n");
        repo.StageAndCommit("shots");
        return repo;
    }

    private static GitHost Host(TempRepo repo)
    {
        GitHost host = new();
        host.Open(repo.Dir);
        host.BoardPath = Path.Combine(Path.GetTempPath(), $"pg-none-{Guid.NewGuid():N}", "board.db");
        return host;
    }

    private static WalkthroughStepRequest Image(WalkthroughImageRequest image, string title = "The checkout page") =>
        new(title, "What the code draws.", "image", null, null, null, null, null, null, null, null, Image: image);

    private static WalkthroughStepRequest Html(string html, int? height = null) =>
        new("The states side by side", "Compare.", "html", null, null, null, null, null, null, null, null, Html: new(html, height, "Three states"));

    private static WalkthroughRequest Request(params WalkthroughStepRequest[] steps) =>
        new("How checkout looks", null, "Like this.", "claude", null, null, steps);

    [Fact]
    public void Pictures_from_the_repository_a_local_file_and_base64_are_stored_once_and_served_for_their_steps()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        string local = Path.Combine(Path.GetTempPath(), $"pg-shot-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(local, Convert.FromBase64String(Png));
        try
        {
            AgentReviewDto session = host.CreateWalkthrough(Request(
                Image(new("docs-shot.png", null, null, "The page", "At the pinned commit")),
                Image(new(null, local, null, "A screenshot", null)),
                Image(new(null, null, "data:image/png;base64," + Png, "Inline", null)),
                Image(new("flow.svg", null, null, "The flow", null)),
                Html("<table><tr><td>paid</td></tr></table>", 300)));
            WalkthroughDto walk = GitHost.WalkthroughOf(session)!;
            WalkthroughImageDto first = walk.Steps[0].Image!;
            Assert.Equal("image/png", first.Type);
            Assert.Equal("docs-shot.png", first.File);
            Assert.Equal("At the pinned commit", first.Caption);
            // The same bytes are one stored picture.
            Assert.Equal(first.Asset, walk.Steps[1].Image!.Asset);
            Assert.Equal(first.Asset, walk.Steps[2].Image!.Asset);
            Assert.Equal("image/svg+xml", walk.Steps[3].Image!.Type);
            Assert.Equal(new WalkthroughHtmlDto("<table><tr><td>paid</td></tr></table>", 300, "Three states"), walk.Steps[4].Html);

            (string path, string type) = host.WalkthroughAsset(session.Id, first.Asset)!.Value;
            Assert.Equal("image/png", type);
            Assert.Equal(Convert.FromBase64String(Png), File.ReadAllBytes(path));
            // Only a step's own picture is served; nothing else under the repository.
            Assert.Null(host.WalkthroughAsset(session.Id, "0123456789abcdef0123.png"));
            Assert.Null(host.WalkthroughAsset(session.Id, "../../README.md"));
            Assert.Equal("", repo.Output("status", "--porcelain"));
        }
        finally { File.Delete(local); }
    }

    [Theory]
    [InlineData("text", "step s1: the image is not a PNG, JPEG, GIF, WebP or SVG")]
    [InlineData("none", "step s1: an image needs exactly one of file")]
    [InlineData("two", "step s1: an image needs exactly one of file")]
    [InlineData("noalt", "step s1: an image needs alt")]
    [InlineData("missing", "step s1: nope.png does not exist")]
    [InlineData("relative", "step s1: image path shot.png is not an absolute path")]
    [InlineData("b64", "step s1: image data is not base64")]
    public void Bad_pictures_refuse_the_call(string which, string message)
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        WalkthroughImageRequest image = which switch
        {
            "text" => new("README.md", null, null, "x", null),
            "none" => new(null, null, null, "x", null),
            "two" => new("docs-shot.png", null, Png, "x", null),
            "noalt" => new("docs-shot.png", null, null, null, null),
            "missing" => new("nope.png", null, null, "x", null),
            "relative" => new(null, "shot.png", null, "x", null),
            _ => new(null, null, "!!!not base64", "x", null),
        };
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Image(image))));
        Assert.StartsWith(message, ex.Message);
        Assert.Empty(host.ListAgentReviews().Sessions);
    }

    [Fact]
    public void Html_and_images_belong_to_their_own_kinds()
    {
        using TempRepo repo = Repo();
        GitHost host = Host(repo);
        Assert.StartsWith("step s1: an html step needs html",
            Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(new WalkthroughStepRequest("t", "b", "html", null, null, null, null, null, null, null, null)))).Message);
        Assert.StartsWith("step s1: only an image step has image",
            Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(new WalkthroughStepRequest("t", "b", "note", null, null, null, null, null, null, null, null, Image: new("docs-shot.png", null, null, "x", null))))).Message);
        Assert.StartsWith("step s1: the html's height",
            Assert.Throws<InvalidOperationException>(() => host.CreateWalkthrough(Request(Html("<p>x</p>", 5000)))).Message);
    }

    [Fact]
    public void Sniffing_reads_the_bytes_not_the_name()
    {
        Assert.Equal("png", GitHost.SniffImage(Convert.FromBase64String(Png)));
        Assert.Equal("jpg", GitHost.SniffImage([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal("gif", GitHost.SniffImage("GIF89a"u8.ToArray()));
        Assert.Equal("webp", GitHost.SniffImage("RIFF\0\0\0\0WEBPVP8 "u8.ToArray()));
        Assert.Equal("svg", GitHost.SniffImage("  <svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()));
        Assert.Null(GitHost.SniffImage("<html><script>alert(1)</script>"u8.ToArray()));
    }
}
