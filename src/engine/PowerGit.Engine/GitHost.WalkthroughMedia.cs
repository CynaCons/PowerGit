using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerGit.Engine;

/// <summary>
///  v0.23.1, owner 2026-12-14: "For the walkthrough, can we also enable agents
///  to embed HTML or images in the walkthrough?" An image step shows a picture
///  (a repository file at the pinned commit, a file the agent made on this
///  machine, or base64); an HTML step shows a page the agent wrote, in a
///  sandbox without scripts. Pictures are stored once, by content, under
///  .powergit/agent-reviews/assets, so the session JSON the reader polls stays
///  small and a picture survives the agent's temporary file.
/// </summary>
public sealed partial class GitHost
{
    internal const string WalkthroughAssetsDirectory = AgentReviewsDirectory + "/assets";
    private const int WalkthroughMaxImageBytes = 5 * 1024 * 1024;
    private const int WalkthroughMaxHtmlChars = 200_000;
    private static readonly Regex WalkthroughAssetName = new(@"^[0-9a-f]{20}\.(png|jpg|gif|webp|svg)$", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> WalkthroughImageTypes = new(StringComparer.Ordinal)
    {
        ["png"] = "image/png", ["jpg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp", ["svg"] = "image/svg+xml",
    };

    /// <summary>The picture's format from its first bytes (never from a name), or null.</summary>
    internal static string? SniffImage(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return "gif";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "webp";
        if (b.Contains((byte)0)) return null;
        string head = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 4096)).TrimStart('﻿', ' ', '\t', '\r', '\n');
        bool xml = head.StartsWith("<?xml", StringComparison.Ordinal) || head.StartsWith("<!--", StringComparison.Ordinal) || head.StartsWith("<!DOCTYPE svg", StringComparison.OrdinalIgnoreCase);
        return head.StartsWith("<svg", StringComparison.Ordinal) || (xml && head.Contains("<svg", StringComparison.Ordinal)) ? "svg" : null;
    }

    private static WalkthroughImageDto ResolveWalkImage(WalkthroughImageRequest r, WalkFiles files, string who)
    {
        string alt = Clean(r.Alt) ?? throw Bad(who, "an image needs alt: what it shows, in words");
        if (alt.Length > 300) throw Bad(who, "the image's alt is over 300 characters");
        string? caption = Clean(r.Caption);
        if (caption is { Length: > 2000 }) throw Bad(who, "the image's caption is over 2,000 characters");
        string? file = Clean(r.File)?.Replace('\\', '/').TrimStart('/');
        string? path = Clean(r.Path);
        string? data = Clean(r.Data);
        if ((file is null ? 0 : 1) + (path is null ? 0 : 1) + (data is null ? 0 : 1) != 1)
            throw Bad(who, "an image needs exactly one of file (in the repository), path (on this machine) or data (base64)");
        byte[] bytes;
        if (file is not null) bytes = files.Bytes(file, who);
        else if (path is not null)
        {
            if (!System.IO.Path.IsPathFullyQualified(path)) throw Bad(who, $"image path {path} is not an absolute path");
            FileInfo info = new(path);
            if (!info.Exists) throw Bad(who, $"image path {path} does not exist");
            if (info.Length > WalkthroughMaxImageBytes) throw Bad(who, $"{info.Name} is {info.Length / 1024} KB; images over 5 MB are not shown");
            bytes = File.ReadAllBytes(path);
        }
        else
        {
            string b64 = data!;
            if (b64.StartsWith("data:", StringComparison.Ordinal))
            {
                int comma = b64.IndexOf(',');
                if (comma < 0 || !b64[..comma].EndsWith(";base64", StringComparison.Ordinal)) throw Bad(who, "a data: URI must be base64 (data:image/png;base64,…)");
                b64 = b64[(comma + 1)..];
            }
            if (b64.Length > WalkthroughMaxImageBytes / 3 * 4 + 8) throw Bad(who, "images over 5 MB are not shown");
            try { bytes = Convert.FromBase64String(b64); }
            catch (FormatException) { throw Bad(who, "image data is not base64"); }
        }
        if (bytes.Length > WalkthroughMaxImageBytes) throw Bad(who, "images over 5 MB are not shown");
        string ext = SniffImage(bytes) ?? throw Bad(who, "the image is not a PNG, JPEG, GIF, WebP or SVG");
        string name = $"{Convert.ToHexStringLower(SHA256.HashData(bytes))[..20]}.{ext}";
        files.Assets[name] = bytes;
        return new(name, WalkthroughImageTypes[ext], alt, caption, file, bytes.Length);
    }

    private static WalkthroughHtmlDto ResolveWalkHtml(WalkthroughHtmlDto r, WalkFiles files, string who)
    {
        string? inline = r.Html?.Trim() is { Length: > 0 } h ? h : null;
        string? file = Clean(r.File)?.Replace('\\', '/').TrimStart('/');
        string? path = Clean(r.Path);
        if ((inline is null ? 0 : 1) + (file is null ? 0 : 1) + (path is null ? 0 : 1) != 1)
            throw Bad(who, "an html step needs exactly one of html (the page), file (in the repository) or path (on this machine)");
        string html;
        if (inline is not null) html = inline;
        else if (file is not null) html = string.Join('\n', files.Get(file, who).Lines);
        else
        {
            if (!System.IO.Path.IsPathFullyQualified(path!)) throw Bad(who, $"html path {path} is not an absolute path");
            FileInfo info = new(path!);
            if (!info.Exists) throw Bad(who, $"html path {path} does not exist");
            if (info.Length > WalkthroughMaxHtmlChars * 4L) throw Bad(who, "the html is over 200,000 characters");
            html = File.ReadAllText(path!);
        }
        if (html.Length > WalkthroughMaxHtmlChars) throw Bad(who, "the html is over 200,000 characters");
        int height = r.Height ?? 420;
        if (height is < 80 or > 2000) throw Bad(who, "the html's height must be 80 to 2000 px");
        string? caption = Clean(r.Caption);
        if (caption is { Length: > 2000 }) throw Bad(who, "the html's caption is over 2,000 characters");
        return new(html, height, caption, file);
    }

    private const int WalkthroughMaxDiffLines = 3000;

    /// <summary>
    ///  v0.25.0: one file's diff, run by PowerGit. Without from, the change the
    ///  commit `to` (default: the pinned one) made, against its first parent.
    /// </summary>
    private static WalkthroughDiffDto ResolveWalkDiff(WalkthroughDiffRequest r, WalkFiles files, string who)
    {
        string file = (Clean(r.File) ?? throw Bad(who, "a diff needs file (repository-relative)")).Replace('\\', '/').TrimStart('/');
        int context = r.Context ?? 3;
        if (context is < 0 or > 50) throw Bad(who, "the diff's context must be 0 to 50 lines");
        string to = files.Commit(Clean(r.To), who);
        string? fromAsked = Clean(r.From);
        string? from = fromAsked is not null ? files.Commit(fromAsked, who) : files.FirstParent(to);
        string text = files.Diff(from, to, file, context, who);
        if (string.IsNullOrWhiteSpace(text))
            throw Bad(who, $"{file} did not change between {(from is null ? "nothing" : from[..7])} and {to[..7]}");
        if (text.Contains('\0') || Regex.IsMatch(text, @"^Binary files .* differ$", RegexOptions.Multiline))
            throw Bad(who, $"{file} is a binary file; show it with an image step");
        string[] lines = SplitLines(text);
        if (lines.Length > WalkthroughMaxDiffLines)
            throw Bad(who, $"the diff of {file} is {lines.Length} lines; a step shows at most {WalkthroughMaxDiffLines} (lower context or pick a smaller range)");
        int added = 0, removed = 0;
        bool hunk = false;
        foreach (string l in lines)
        {
            if (l.StartsWith("@@", StringComparison.Ordinal)) { hunk = true; continue; }
            if (!hunk) continue;
            if (l.StartsWith('+')) added++;
            else if (l.StartsWith('-')) removed++;
        }
        return new(file, from, to, string.Join('\n', lines), added, removed);
    }

    /// <summary>A repository file's bytes at a commit (git cat-file without text decoding).</summary>
    internal byte[] ReadBlobBytes(string root, string at, string path, string who)
    {
        string spec = $"{at}:{path}";
        CommandResult type = Run(root, "cat-file", "-t", spec);
        if (type.ExitCode != 0) throw Bad(who, $"{path} does not exist at {at[..7]}");
        if (type.StdOut.Trim() != "blob") throw Bad(who, $"{path} is not a file");
        long size = long.TryParse(Run(root, "cat-file", "-s", spec).StdOut.Trim(), out long n) ? n : 0;
        if (size > WalkthroughMaxImageBytes) throw Bad(who, $"{path} is {size / 1024} KB; images over 5 MB are not shown");
        ProcessStartInfo psi = new() { FileName = _gitPath, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
        foreach ((string key, string value) in GitEnvironment) psi.Environment[key] = value;
        foreach (string arg in new[] { "cat-file", "blob", spec }) psi.ArgumentList.Add(arg);
        using Process p = Process.Start(psi) ?? throw Bad(who, "could not start git");
        using MemoryStream ms = new();
        Task copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
        Task<string> err = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } throw Bad(who, $"reading {path} timed out"); }
        copy.Wait();
        if (p.ExitCode != 0) throw Bad(who, $"could not read {path}: {err.Result.Trim()}");
        byte[] bytes = ms.ToArray();
        if (bytes.StartsWith("version https://git-lfs.github.com/spec/"u8)) throw Bad(who, $"{path} is a Git LFS pointer; its content is not in the repository");
        return bytes;
    }

    private void WriteWalkAssets(string root, WalkFiles files)
    {
        if (files.Assets.Count == 0) return;
        string dir = ResolveInRoot(root, WalkthroughAssetsDirectory);
        Directory.CreateDirectory(dir);
        foreach ((string name, byte[] bytes) in files.Assets)
        {
            string full = Path.Combine(dir, name);
            if (File.Exists(full)) continue;
            string tmp = full + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, full, overwrite: true);
        }
    }

    /// <summary>A picture of one of the walkthrough's steps: its full path and type, or null.</summary>
    public (string Path, string Type)? WalkthroughAsset(string id, string name)
    {
        if (!WalkthroughAssetName.IsMatch(name)) return null;
        AgentReviewDto session = GetAgentReview(id) ?? throw new KeyNotFoundException("agent review session not found");
        WalkthroughImageDto? image = WalkthroughOf(session)?.Steps.Select(s => s.Image).FirstOrDefault(i => i?.Asset == name);
        if (image is null) return null;
        string full = Path.Combine(ResolveInRoot(RequireRoot(), WalkthroughAssetsDirectory), name);
        return File.Exists(full) ? (full, image.Type) : null;
    }
}
