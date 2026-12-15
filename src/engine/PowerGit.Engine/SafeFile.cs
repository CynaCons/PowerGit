namespace PowerGit.Engine;

/// <summary>
///  v0.24.0: the engine's small state files (the recent repositories, the
///  remote tags) were written in place, so an engine stopped mid-write — a
///  crash, a kill by the shell's hang monitor, a power cut — left a half
///  file, and the recents silently came back empty. Writes go to a temporary
///  file that then replaces the old one, which is kept as <c>.bak</c>.
/// </summary>
public static class SafeFile
{
    public static void WriteAtomic(string path, string text)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new(stream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", ignoreMetadataErrors: true);
            else File.Move(temporary, path);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The file's text, or its <c>.bak</c> when <paramref name="valid"/> rejects the file; null when neither reads.</summary>
    public static string? ReadWithBackup(string path, Func<string, bool> valid)
    {
        foreach (string candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                string text = File.ReadAllText(candidate);
                if (valid(text)) return text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }
}
