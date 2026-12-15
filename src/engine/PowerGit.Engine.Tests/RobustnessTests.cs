using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace PowerGit.Engine.Tests;

/// <summary>
///  v0.24.0, owner: "Try to add robustness to the engines". What the engine
///  answers when its input or its own files are broken, and what survives an
///  engine stopped mid-write.
/// </summary>
public sealed class RobustnessTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public RobustnessTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private sealed record Answer(string Error);

    [Fact]
    public async Task A_body_that_is_not_json_is_a_400_with_the_engine_error_shape()
    {
        HttpClient client = _factory.CreateAuthedClient();
        HttpResponseMessage response = await client.PostAsync("/repos/open", new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Answer? error = await response.Content.ReadFromJsonAsync<Answer>();
        Assert.Contains("not valid JSON", error!.Error);
        Assert.DoesNotContain("   at ", error.Error);
    }

    [Fact]
    public async Task A_damaged_review_file_is_named_not_a_500()
    {
        using TempRepo repo = new();
        HttpClient client = _factory.CreateAuthedClient();
        RepoInfo info = (await (await client.PostAsJsonAsync("/repos/open", new OpenRepoRequest(repo.Dir))).Content.ReadFromJsonAsync<RepoInfo>())!;
        string id = new('a', 40);
        string dir = Path.Combine(repo.Dir, ".powergit", "agent-reviews");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".json"), "{\"version\":2,\"id\":\"" + id + "\",\"files\":[");

        HttpResponseMessage response = await client.GetAsync($"/repos/{info.Id}/agent-reviews/{id}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Answer? error = await response.Content.ReadFromJsonAsync<Answer>();
        Assert.Contains("is damaged", error!.Error);
        Assert.True(File.Exists(Path.Combine(dir, id + ".json")), "the damaged file is left as it is");
        // The list still answers, without it.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/repos/{info.Id}/agent-reviews")).StatusCode);
    }

    [Fact]
    public void An_unexpected_exception_is_a_500_with_a_one_line_message()
    {
        (int status, string message) = EngineErrors.Describe(new NullReferenceException("boom"));
        Assert.Equal(500, status);
        Assert.Equal("engine error (NullReferenceException): boom", message);
        Assert.Equal(404, EngineErrors.Describe(new KeyNotFoundException("gone")).Status);
    }

    [Fact]
    public void An_atomic_write_keeps_the_previous_file_as_a_backup()
    {
        string dir = Directory.CreateTempSubdirectory("powergit-safefile-").FullName;
        try
        {
            string path = Path.Combine(dir, "state.json");
            SafeFile.WriteAtomic(path, "[1]");
            SafeFile.WriteAtomic(path, "[2]");
            Assert.Equal("[2]", File.ReadAllText(path));
            Assert.Equal("[1]", File.ReadAllText(path + ".bak"));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp-*"));

            // An engine stopped mid-write left a half file: the backup is read.
            File.WriteAllText(path, "[");
            Assert.Equal("[1]", SafeFile.ReadWithBackup(path, t => t.EndsWith(']')));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Two_hosts_on_one_repository_share_the_review_write_gate()
    {
        using TempRepo repo = new();
        GitHost a = new(); a.Open(repo.Dir);
        GitHost b = new(); b.Open(repo.Dir);
        AgentReviewDto created = a.CreateAgentReview(new("notify", "Gate", "why", "codex", "feature", null, null, false, [new("f.txt", "M", "diff --git a/f.txt b/f.txt\n+b\n")]));
        // Both hosts write the same session concurrently; every write lands.
        Parallel.For(0, 20, i => (i % 2 == 0 ? a : b).CommentAgentReviewAsReviewer(created.Id, "codex-review", "f.txt", "+1", "note " + i));
        AgentReviewDto after = a.GetAgentReview(created.Id)!;
        Assert.Equal(20, after.Comments!.Count(c => c.Body.StartsWith("note ")));
    }
}
