using System.Text.Json;

namespace PowerGit.Engine;

/// <summary>
///  The per-user "recent repositories" list (v0.13.21 owner report: the
///  shipped app listed development fixture repositories).
///  <para>
///  The store is one file per user, shared by every engine process on the
///  machine: the packaged app's sidecar, <c>npm run engine</c>, and the
///  engines the e2e suites drive — whose disposable fixture repositories
///  used to fill all twenty slots. Two guards: entries whose root no longer
///  exists are dropped on every read (fixtures are deleted after each
///  spec), and <c>POWERGIT_DATA_DIR</c> moves the whole store, which the
///  dev script and the harnesses set so they never touch the user's list.
///  </para>
/// </summary>
public static class RecentsStore
{
    /// <summary>Overrides the data directory (dev script, harnesses, tests).</summary>
    public const string DataDirEnvVar = "POWERGIT_DATA_DIR";

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DataDir
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable(DataDirEnvVar);
            string dir = string.IsNullOrWhiteSpace(overridden)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerGit")
                : overridden;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string FilePath => Path.Combine(DataDir, "recents.json");

    public static IReadOnlyList<RecentInfo> List()
    {
        lock (Gate)
        {
            return Prune(ReadUnlocked());
        }
    }

    public static void Remember(RepoInfo repo)
    {
        lock (Gate)
        {
            List<RecentInfo> existing = Prune(ReadUnlocked());
            bool pinned = existing.FirstOrDefault(r => string.Equals(r.Root, repo.Root, StringComparison.OrdinalIgnoreCase))?.Pinned ?? false;
            List<RecentInfo> list = [.. existing.Where(r => !string.Equals(r.Root, repo.Root, StringComparison.OrdinalIgnoreCase))];
            list.Insert(0, new RecentInfo(repo.Name, repo.Root, repo.Branch, repo.Id, DateTimeOffset.UtcNow, pinned));
            if (list.Count > 20)
            {
                list.RemoveRange(20, list.Count - 20);
            }

            Save(list);
        }
    }

    public static bool SetPinned(string root, bool pinned)
    {
        lock (Gate)
        {
            List<RecentInfo> list = Prune(ReadUnlocked());
            int index = list.FindIndex(r => string.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return false;
            }

            list[index] = list[index] with { Pinned = pinned };
            Save(list);
            return true;
        }
    }

    /// <summary>Removes one entry for good (the cross on a Recents card, v0.14.2).</summary>
    public static void Forget(string root)
    {
        lock (Gate)
        {
            List<RecentInfo> list = [.. Prune(ReadUnlocked()).Where(r => !string.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase))];
            Save(list);
        }
    }

    /// <summary>Drops entries whose root directory is gone (deleted fixtures, unplugged drives).</summary>
    private static List<RecentInfo> Prune(List<RecentInfo> list)
    {
        return [.. list.Where(r => !string.IsNullOrEmpty(r.Root) && Directory.Exists(r.Root))];
    }

    private static List<RecentInfo> ReadUnlocked()
    {
        // v0.24.0: a damaged recents.json falls back to the copy kept by the
        // last good write instead of coming back empty.
        List<RecentInfo>? parsed = null;
        SafeFile.ReadWithBackup(FilePath, text =>
        {
            try { parsed = JsonSerializer.Deserialize<List<RecentInfo>>(text, Json); return parsed is not null; }
            catch (JsonException) { return false; }
        });
        return parsed ?? [];
    }

    /// <summary>The recents are a convenience: a write that fails is logged, never the caller's failure.</summary>
    private static void Save(List<RecentInfo> list)
    {
        try { SafeFile.WriteAtomic(FilePath, JsonSerializer.Serialize(list, Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[engine] could not save the recent repositories: {ex.Message}");
        }
    }
}

public sealed record RecentInfo(
    string Name,
    string Root,
    string Branch,
    string Id,
    DateTimeOffset? LastOpened = null,
    bool Pinned = false);
