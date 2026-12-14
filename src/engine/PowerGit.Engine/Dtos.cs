using System.Text.Json.Serialization;

namespace PowerGit.Engine;

/// <summary>
/// One row of the revision grid. v0.16.0: when the list was filtered by a
/// path (<c>GET /revisions?path=</c>, Git Extensions' FormFileHistory)
/// <paramref name="Path"/> is the name that file had at this commit, following
/// renames; it is omitted from the JSON of an unfiltered list.
/// </summary>
public sealed record RevisionDto(
    string Id,
    string[] Parents,
    string Author,
    string AuthorEmail,
    string Committer,
    string CommitterEmail,
    string Date,
    string Subject,
    string Body,
    string[] Refs,
    bool IsHead,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null);

/// <summary>
/// The filter of a revision list. <paramref name="Path"/> (v0.16.0, GE
/// FormFileHistory) limits it to the commits that touched one path; every
/// flag mirrors a Git Extensions setting: <paramref name="Follow"/> is
/// "Detect and follow renames" (FollowRenamesInFileHistory), <paramref name="ExactRenames"/>
/// its "exact renames and copies only" variant, <paramref name="FullHistory"/>
/// "Show full history" (<c>--full-history</c>) and <paramref name="SimplifyMerges"/>
/// "Simplify merges" (<c>--simplify-merges</c>, only with the former).
/// <paramref name="Refs"/> (v0.18.5, GE FilterInfo "Show filtered branches")
/// limits it to the history of the given full ref names (<c>refs/heads/x</c>,
/// <c>refs/remotes/origin/x</c>, <c>refs/tags/x</c>) plus HEAD — an empty
/// list is HEAD alone; null is every ref. Both filters are optional and may
/// combine. <paramref name="BranchFirst"/> (v0.21.7) lists the checked-out
/// branch's commits since its base first, then the rest by date; ignored
/// with a path filter.
/// </summary>
public sealed record RevisionFilter(
    string? Path = null,
    bool Follow = true,
    bool ExactRenames = false,
    bool FullHistory = false,
    bool SimplifyMerges = false,
    IReadOnlyList<string>? Refs = null,
    bool BranchFirst = false);

/// <summary>POST /revisions avoids request-line limits for a large ref filter.</summary>
public sealed record RevisionRequest(string[]? Refs = null, int? Skip = null, int? Max = null,
    string? Path = null, bool? Follow = null, bool? Exact = null, bool? Full = null, bool? Simplify = null,
    bool? BranchFirst = null);

public sealed record CommitDetailDto(
    string Id,
    string[] Parents,
    string Author,
    string AuthorEmail,
    string Committer,
    string CommitterEmail,
    string AuthorDate,
    string CommitDate,
    string Subject,
    string Body,
    string[] Refs);

public sealed record FileChangeDto(string Path, string Status, bool Binary);

public sealed record TreeEntryDto(string Name, string Type, string Sha);

/// <summary>
/// Text content (a diff or a blob). v0.13.11: <paramref name="SizeBytes"/> is
/// the object's real size, and when the text was cut <paramref name="Truncated"/>
/// says so explicitly with a machine-readable <paramref name="TruncatedReason"/>
/// ("size" past MaxBlobBytes/MaxDiffChars, "lines" past MaxLines) instead of a
/// sentinel string appended to the content.
/// </summary>
public sealed record DiffDto(
    string Path,
    string Text,
    bool Binary,
    long SizeBytes = 0,
    bool Truncated = false,
    string? TruncatedReason = null);

public sealed record AgentReviewFileDto(string Path, string Status, string? Patch);
public sealed record AgentReviewCommentDto(string Path, string Line, string Side, string Body);
public sealed record AgentReviewResolutionDto(string? Summary, IReadOnlyList<AgentReviewCommentDto> Comments);
/// <summary>
///  An agent review session. Version 2 (v0.21.1, docs/design/agent-review-rounds.md
///  §3.1) adds the rounds, the comment threads and the board channel; a
///  version-1 file reads with those null and is served as one round.
///  <see cref="Files"/> is always the latest round's files.
/// </summary>
public sealed record AgentReviewDto(
    int Version, string Id, string Mode, string Title, string Why, string? Agent,
    string? Branch, string? Base, string? Head, bool Worktree,
    IReadOnlyList<AgentReviewFileDto> Files, string Status, bool Unread,
    string CreatedAt, string UpdatedAt, string? ResolvedAt,
    AgentReviewResolutionDto? Resolution, string? Reason,
    string? Board = null, long BoardCursor = 0,
    IReadOnlyList<AgentReviewRoundDto>? Rounds = null,
    IReadOnlyList<AgentReviewThreadDto>? Comments = null,
    string? Kind = null, string? ClosedAt = null);
/// <summary>One change (a diff hunk) of a round. Origin: new / carried / revised;
///  verdict: accept / reject / mixed / undecided, stamped when the round is sent.</summary>
public sealed record AgentReviewChangeDto(
    string Id, string Path, int OldStart, int OldLines, int NewStart, int NewLines,
    string Hash, string Origin, string? From, string Verdict, IReadOnlyList<string>? RejectedLines);
public sealed record AgentReviewRoundDto(
    int N, string OpenedAt, string? SentAt, string? Note,
    IReadOnlyList<AgentReviewFileDto> Files, IReadOnlyList<AgentReviewChangeDto> Changes,
    IReadOnlyList<string> Removed, BranchPlanPreviewDto? Plan = null, WalkthroughDto? Walkthrough = null);
public sealed record AgentReviewReplyDto(string Author, string Body, string At, long? BoardId);
/// <summary>A comment with its id (c1, c2 …), the line key it sits on and the
///  agent's replies. Kind: round (sent with the round) or ask (posted at once);
///  v0.21.17: explain, the author agent's explanation of a change, given with
///  its round. Author (v0.21.14): the reviewer agent that wrote it, or for an
///  explanation the author agent; null for the owner.</summary>
public sealed record AgentReviewThreadDto(
    string Id, int Round, string? Change, string Path, string Line, string Body,
    string Kind, string PostedAt, IReadOnlyList<AgentReviewReplyDto> Replies, string? Author = null);
public sealed record AgentReviewSummaryDto(
    string Id, string Mode, string Title, string? Agent, string? Branch,
    int FileCount, string Status, bool Unread, string CreatedAt, string UpdatedAt,
    int Round = 1, string? Turn = null, string? Board = null, string? LastRead = null, string? Kind = null,
    string? ClosedAt = null, bool Writing = false);
public sealed record AgentReviewRequest(
    string Mode, string Title, string? Why, string? Agent, string? Branch,
    string? Base, string? Head, bool? Worktree, IReadOnlyList<AgentReviewFileDto>? Files,
    string? Board = null, IReadOnlyList<AgentReviewExplainRequest>? Explanations = null);
public sealed record AgentReviewReplyRequest(string Comment, string Body);
public sealed record AgentReviewReviseRequest(
    string? Note, IReadOnlyList<AgentReviewReplyRequest>? Replies, string? Head,
    IReadOnlyList<AgentReviewFileDto>? Files, IReadOnlyList<AgentReviewExplainRequest>? Explanations = null);
/// <summary>v0.21.17: the author agent's explanation of a change, on a line of the round's diff.</summary>
public sealed record AgentReviewExplainRequest(string? Path, string? Line, string? Body);
public sealed record AgentReviewSendRequest(string? Note);
public sealed record AgentReviewAskRequest(int Round, string Path, string Line, string Body);
/// <summary>v0.21.13: the owner's reply in a comment's conversation.</summary>
public sealed record AgentReviewOwnerReplyRequest(string? Body);
/// <summary>v0.21.14: a reviewer agent's comment on a line of the open round, or its reply on comment ReplyTo.</summary>
public sealed record AgentReviewReviewerRequest(string? Reviewer, string? Path, string? Line, string? Body, string? ReplyTo);
public sealed record BoardMessageDto(long Id, string Author, string Text, string At);
/// <summary>v0.21.2: a review's PowerChannel channel. Reading is true while the
///  agent's last read of the channel is under 15 s old.</summary>
public sealed record AgentReviewBoardDto(
    bool Available, string? Channel, string? Reason, IReadOnlyList<BoardMessageDto> Messages,
    string? Agent, string? LastRead, bool Reading);
public sealed record BoardPostRequest(string Text);
public sealed record AgentReviewResolveRequest(string Action, string? Summary, string? Reason);
/// <summary>v0.22.10: the owner cancels a review from the inbox, with an optional message to the agent.</summary>
public sealed record AgentReviewCancelRequest(string? Message);
public sealed record AgentReviewWaitDto(AgentReviewDto Session, bool TimedOut);
public sealed record AgentReviewListDto(IReadOnlyList<AgentReviewSummaryDto> Sessions, int Badge);
/// <summary>v0.21.10: a repository in the cross-repository review panel, named by its folder.</summary>
public sealed record AgentReviewRepoDto(string Id, string Root, string Name);
/// <summary>One session together with the repository it belongs to.</summary>
public sealed record AgentReviewEverywhereItemDto(AgentReviewRepoDto Repo, AgentReviewSummaryDto Session);
/// <summary>Every repository's sessions, newest first, with the summed badge.</summary>
public sealed record AgentReviewEverywhereDto(IReadOnlyList<AgentReviewEverywhereItemDto> Sessions, int Badge);

/// <summary>
/// v0.13.14: the changed files of a commit and the diff of the first one in a
/// single response, so the Diff tab needs one round trip per selection.
/// <paramref name="FirstDiff"/> is null when the commit changed nothing.
/// </summary>
public sealed record CommitChangesDto(IReadOnlyList<FileChangeDto> Files, DiffDto? FirstDiff);

/// <summary>
/// One row of the commit dialog's lists. v0.16.0 adds the two index bits Git
/// Extensions' FileStatusList shows as check marks: <paramref name="SkipWorktree"/>
/// (`git update-index --skip-worktree`) and <paramref name="AssumeUnchanged"/>
/// (`--assume-unchanged`). Git hides such files from `status`, so they reach the
/// UI through <see cref="RepoStatusDto.Hidden"/> (or `GET /files/hidden`) with
/// git's own `ls-files -v` letter as <paramref name="Status"/>: "S" skip-worktree,
/// "h" assume-unchanged, "s" both.
/// </summary>
public sealed record StatusFileDto(string Path, string Status, bool Staged, bool SkipWorktree = false, bool AssumeUnchanged = false);

/// <summary>
/// v0.15.0: one unmerged index entry as `git ls-files -u` reports it. Kind is
/// derived from which stages exist: both-modified (1,2,3), added-by-both (2,3),
/// deleted-by-us (1,3), deleted-by-them (1,2), added-by-us (2), added-by-them
/// (3), both-deleted (1). Stage numbers are git's: 1 base, 2 ours, 3 theirs
/// (during a rebase "ours" is the branch being rebased onto; the UI relabels).
/// </summary>
public sealed record ConflictFileDto(
    string Path,
    bool HasBase,
    bool HasOurs,
    bool HasTheirs,
    string? BaseSha,
    string? OursSha,
    string? TheirsSha,
    string Kind);

/// <summary>
/// v0.15.0: the operation the repository is in the middle of (Kind is merge,
/// rebase, cherry-pick or revert). Step/Total come from rebase-merge/msgnum
/// and end (or rebase-apply/next and last); StoppedSha is the commit the
/// sequencer stopped at; Message is MERGE_MSG / SQUASH_MSG while merging.
/// </summary>
public sealed record RepoOperationDto(
    string Kind,
    string? HeadName = null,
    string? Onto = null,
    string? OntoName = null,
    int? Step = null,
    int? Total = null,
    string? StoppedSha = null,
    bool Interactive = false,
    string? Message = null);

public sealed record RepoStatusDto(
    string Branch,
    int UnstagedCount,
    int StagedCount,
    StatusFileDto[] Unstaged,
    StatusFileDto[] Staged,
    int? Ahead = null,
    int? Behind = null,
    string? Upstream = null,
    // v0.15.0: "none" | "merging" | "rebasing" | "cherry-picking" | "reverting".
    // A stopped operation is a state, not an error (Git Extensions parity).
    string State = "none",
    RepoOperationDto? Operation = null,
    ConflictFileDto[]? Conflicts = null,
    // v0.16.0: tracked files carrying skip-worktree / assume-unchanged that git
    // therefore leaves out of `status`; never counted in UnstagedCount.
    StatusFileDto[]? Hidden = null);

/// <summary>
/// <paramref name="Remotes"/> (v0.21.16, tags only): the remotes known to have
/// the tag with the same object; null on branches.
/// </summary>
public sealed record RefItemDto(string Name, string FullName, string Target, bool Current, string[]? Remotes = null);

public sealed record SubmoduleDto(string Name, string Path, string? Head);

/// <summary>
/// <paramref name="RemoteTagsKnown"/> (v0.21.16): the remotes whose tags were
/// asked (on fetch or tag push); a tag missing from one of them is local.
/// </summary>
public sealed record RefTreeDto(
    RefItemDto[] Branches,
    RefItemDto[] Remotes,
    RefItemDto[] Tags,
    SubmoduleDto[] Submodules,
    string[]? RemoteTagsKnown = null);

/// <summary>POST /tags/push (v0.21.16).</summary>
public sealed record PushTagRequest(string Name, string Remote);

public sealed record GitConfigDto(
    string? UserName,
    string? UserEmail,
    string? AutoCrlf,
    string Scope,
    // v0.15.0 settings: the tools, and where the identity actually comes
    // from ("global", "local", "system" or null when unset), so the dialog
    // can say "inherited from global" instead of pretending it is local.
    string? Editor = null,
    string? DiffTool = null,
    string? MergeTool = null,
    string? UserNameOrigin = null,
    string? UserEmailOrigin = null);

public sealed record GitConfigUpdate(
    string? UserName,
    string? UserEmail,
    string? AutoCrlf,
    bool Global = false,
    string? Editor = null,
    string? DiffTool = null,
    string? MergeTool = null,
    /// <summary>Where the chosen diff/merge tool lives, when git cannot find it itself.</summary>
    string? DiffToolPath = null,
    string? MergeToolPath = null);

/// <summary>A diff/merge tool or editor found on this machine (v0.15.0).</summary>
public sealed record ToolInfoDto(string Name, string Label, string? Path, bool Found, string[] Kinds);

public sealed record VsCodeInfo(bool Found, string? Path, bool Applied);

public sealed record StageRequest(string[] Paths, bool Unstage = false, bool All = false);

public sealed record CommitRequest(string Message, bool Amend = false);

/// <summary>
/// POST /checkout. The pre-v0.18.11 shape is <c>{ref, force}</c>: check the
/// ref out, <c>-f</c> with force. v0.18.11 (Git Extensions FormCheckoutBranch)
/// adds <paramref name="As"/> — "track" creates <paramref name="Name"/> tracking
/// the remote <paramref name="Ref"/> (<c>checkout -b name --track ref</c>),
/// "reset" moves the existing local <paramref name="Name"/> onto it
/// (<c>checkout -B name ref</c>), "detached" checks the commit out
/// (<c>checkout --detach ref</c>) — and <paramref name="LocalChanges"/>: "keep"
/// lets git carry the changes over (and fail if they conflict), "stash" pushes
/// a stash first and pops it after, "discard" is <c>checkout -f</c>. Without
/// <paramref name="LocalChanges"/> the old guard holds: a dirty tree is refused
/// unless <paramref name="Force"/>.
/// </summary>
public sealed record CheckoutRequest(
    string Ref,
    bool Force = false,
    string? As = null,
    string? Name = null,
    string? LocalChanges = null);

/// <summary>GET /branches/divergence?local=&amp;remote=: <c>rev-list --left-right --count local...remote</c>.</summary>
public sealed record DivergenceDto(int Ahead, int Behind);

public sealed record ResetRequest(string Commit, string Mode);

/// <summary>
/// v0.15.0: `git rebase [--autostash] [--rebase-merges] [--autosquash] onto`.
/// With <paramref name="Todo"/> the rebase is interactive and runs the given
/// list (see <see cref="RebaseTodoEntry"/>) instead of git's own.
/// </summary>
public sealed record RebaseRequest(
    string Onto,
    bool Autosquash = false,
    bool RebaseMerges = false,
    bool Autostash = false,
    RebaseTodoEntry[]? Todo = null);

/// <summary>
/// One line the UI sends back for an interactive rebase. Action is
/// pick | reword | edit | squash | fixup | drop with <paramref name="Sha"/>;
/// reword and squash may carry the new <paramref name="Message"/>. Any other
/// action (label, reset, merge, exec, break, …) is written from
/// <paramref name="Raw"/> verbatim.
/// </summary>
public sealed record RebaseTodoEntry(string Action, string? Sha = null, string? Message = null, string? Raw = null);

/// <summary>A todo line as git generated it (POST /rebase/todo). Non-commit lines have no Sha and are read-only.</summary>
public sealed record RebaseTodoLine(string Action, string? Sha, string? Subject, string Raw);

public sealed record RebaseTodoDto(RebaseTodoLine[] Lines, string Onto, string HeadName);

public sealed record RebaseTodoRequest(string Onto, bool Autosquash = false, bool RebaseMerges = false);

/// <summary>
/// v0.15.0: Git Extensions FormMergeBranch. Ff is only | allow | no; Squash
/// excludes no-ff; a dirty tree is accepted only with Autostash.
/// </summary>
public sealed record MergeRequest(
    string Branch,
    string Ff = "allow",
    bool Squash = false,
    string? Message = null,
    bool Autostash = false,
    bool NoCommit = false);

public sealed record MergeContinueRequest(string? Message = null);

/// <summary>Take is ours | theirs | base | mark | delete (GE HandleConflictSelectSide, stage based).</summary>
public sealed record ConflictResolveRequest(string[] Paths, string Take);

public sealed record MergetoolRequest(string Path);

public sealed record PullRequest(bool Rebase = false);

public sealed record PushRequest(bool ForceWithLease = false);

/// <summary>
/// POST /branches/create and /tags/create. v0.18.11: a branch can be checked
/// out as it is created (<c>checkout -b</c>, Git Extensions' "Checkout after
/// create") or started with no history (<c>checkout --orphan</c>, GE's
/// chkCreateOrphan; always checked out); a tag with a <paramref name="Message"/>
/// is annotated (<c>tag -a -m</c>).
/// </summary>
public sealed record CreateRefRequest(
    string Name,
    string? Commit = null,
    bool Checkout = false,
    bool Orphan = false,
    string? Message = null);

public sealed record JobStartedDto(string Id, string Kind);

public sealed record RemoteInfoDto(string Name, string Url);

public sealed record RemoteUpdate(string Name, string Url);

public sealed record FetchRequest(string Remote);

public sealed record FilesDeleteRequest(string[] Paths);

/// <summary>
/// v0.13.14: discard changes of the given paths. v0.15.5 adds <paramref name="Scope"/>,
/// because "reset" means whichever diff the user is looking at:
/// <c>head</c> (the default, Git Extensions "Reset file(s) to HEAD") sends index and
/// working tree back to HEAD; <c>worktree</c> restores the file from the index and
/// leaves staged work alone; <c>index</c> unstages and leaves the file on disk.
/// Untracked paths have nothing to go back to and are deleted under any scope.
/// </summary>
public sealed record FilesResetRequest(string[] Paths, string Scope = "head");

/// <summary>
/// v0.13.14: apply a (partial) unified diff. Cached targets the index (stage / unstage),
/// Reverse undoes it (unstage with Cached, reset selected lines in the working tree
/// without). v0.15.5 adds Index and ThreeWay for undoing a selection taken from a
/// commit: it must land in the working tree AND the index, and must survive context
/// drift since that commit (Git Extensions' `git apply --3way --index`).
/// </summary>
public sealed record ApplyPatchRequest(string Patch, bool Cached = false, bool Reverse = false, bool Index = false, bool ThreeWay = false);

/// <summary>v0.13.14: open the external difftool on a working-tree file (index vs HEAD when <paramref name="Staged"/>).</summary>
public sealed record WorkTreeDifftoolRequest(string Path, bool Staged = false);

public sealed record IgnoreRequest(string Pattern);

/// <summary>v0.16.0, `POST /files/open` and `/files/edit`: a working-tree path, optionally the program to open it with.</summary>
public sealed record FilesOpenRequest(string Path, string? With = null);

/// <summary>v0.16.0, `POST /files/skip-worktree` and `/files/assume-unchanged`: set (<paramref name="On"/>) or clear the index bit on the paths.</summary>
public sealed record FilesFlagRequest(string[] Paths, bool On = true);

/// <summary>v0.16.0, `POST /files/exclude` and `/files/untrack`: repository-relative paths.</summary>
public sealed record FilesPathsRequest(string[] Paths);

/// <summary>v0.16.0, `POST /files/move`: `git mv` one path to a new repository-relative path.</summary>
public sealed record FilesMoveRequest(string Path, string NewPath);

public sealed record IgnorePreviewDto(string Pattern, string[] Files, int Count);

public sealed record NameRequest(string Name);

public sealed record StashDto(string Reference, string Id, string Subject);

public sealed record StashRequest(string? Message, bool KeepIndex = false, bool IncludeUntracked = false);

public sealed record StashApplyRequest(string Reference, bool Pop = false);

/// <summary><c>Local</c> (v0.16.0): the commit's file against the working tree instead of its parent.</summary>
public sealed record DifftoolRequest(string Commit, string Path, bool Local = false);

/// <summary>409 body: a mutation collided with a running operation on the same session (v0.13.6).</summary>
public sealed record BusyResponse(string Error, string Running, string Code = "busy");

/// <summary>409 body when git itself says an operation would overwrite local work.</summary>
public sealed record DirtyResponse(string Error, string[] Files, string Code = "dirty");

public sealed record CommitOperationRequest(bool Autostash = false);

/// <summary>GET /repos entry (v0.13.11): session plus lifecycle facts for diagnostics.</summary>
public sealed record SessionDto(string Id, string Name, string Root, string Branch, string LastUsed, bool Busy, int Watchers);
