namespace PowerGit.Engine;

// v0.23.0: guided code walkthroughs (docs/design/walkthroughs.md). An agent
// explains how existing code works as a story of steps, each lighting real
// lines read from git at one pinned commit. A walkthrough is an agent review
// of kind "walkthrough": round 1 carries it, the inbox, the board channel,
// close and the owner's questions are the review's.

/// <summary>An arrow of the recap diagram: this step is a call from one actor to another.</summary>
public sealed record WalkthroughEdgeDto(string? From, string? To, string? Label);

/// <summary>A numbered note on one line of a code step.</summary>
public sealed record WalkthroughCalloutDto(int Line, string? Body);

/// <summary>One response of an example call (a tab in the reader).</summary>
public sealed record WalkthroughResponseDto(string? Label, string? Body);

/// <summary>
///  An example call or a run's output, as the agent reports it. PowerGit
///  cannot check it, so the reader always labels it as reported by the agent
///  (Source: the command it came from, free text), never as read from git.
/// </summary>
public sealed record WalkthroughCallDto(string? Request, IReadOnlyList<WalkthroughResponseDto>? Responses, string? Source, string? Lang);

/// <summary>
///  v0.23.1: an image step's picture, as the agent sends it: exactly one of
///  File (a repository file at the pinned commit), Path (an absolute path on
///  this machine, e.g. a screenshot the agent took) or Data (base64, or a
///  data: URI). PNG, JPEG, GIF, WebP or SVG, at most 5 MB.
/// </summary>
public sealed record WalkthroughImageRequest(string? File, string? Path, string? Data, string? Alt, string? Caption);

/// <summary>v0.23.1: a stored picture: Asset is its content-addressed file name under .powergit/agent-reviews/assets.</summary>
public sealed record WalkthroughImageDto(string Asset, string Type, string Alt, string? Caption, string? File, long Bytes);

/// <summary>
///  v0.23.1: an HTML step's page. Height is its height in the notebook, in px.
///  v0.25.0: the page may run scripts (a canvas, an animation, a chart): the
///  engine serves it from its own route in a sandbox with an opaque origin and
///  no network. File (a repository file at the pinned commit) or Path (a file
///  on this machine) may replace Html when the agent sends it; Html is always
///  what is stored. Key is added on read: the page route's capability.
/// </summary>
public sealed record WalkthroughHtmlDto(string? Html, int? Height, string? Caption, string? File = null, string? Path = null, string? Key = null);

/// <summary>
///  v0.25.0, owner 2026-12-17: "for walkthrough we should also support normal
///  diff views on the right side." A diff step asks for one file's diff between
///  two commits (default: the pinned commit against its first parent); PowerGit
///  runs git diff itself, so the agent cannot invent a change.
/// </summary>
public sealed record WalkthroughDiffRequest(string? File, string? From, string? To, int? Context);

/// <summary>v0.25.0: a stored diff: what git printed, between two full shas (From null: To is a root commit), kept so it survives a rebase.</summary>
public sealed record WalkthroughDiffDto(string File, string? From, string To, string Text, int Added, int Removed);

/// <summary>A step as the agent sends it. Lines is [start, end], 1-based and inclusive.</summary>
public sealed record WalkthroughStepRequest(
    string? Title, string? Body, string? Kind, string? Actor, WalkthroughEdgeDto? Edge,
    string? File, int[]? Lines, int[][]? Focus, string? Anchor,
    IReadOnlyList<WalkthroughCalloutDto>? Callouts, WalkthroughCallDto? Call,
    WalkthroughImageRequest? Image = null, WalkthroughHtmlDto? Html = null, WalkthroughDiffRequest? Diff = null);

/// <summary>
///  A stored step. Id is stable (s1, s2 …, never reused); display numbers are
///  positions. Blob and FocusText are what PowerGit read at the pinned commit:
///  the lit lines survive the commit being rebased away. Drift and HeadLines
///  are computed on each read (unchanged, moved, changed), never stored.
/// </summary>
public sealed record WalkthroughStepDto(
    string Id, string Title, string Body, string Kind, string? Actor, WalkthroughEdgeDto? Edge,
    string? File, int[]? Lines, int[][]? Focus, string? Anchor,
    IReadOnlyList<WalkthroughCalloutDto>? Callouts, WalkthroughCallDto? Call,
    string? Blob = null, string? FocusText = null, string? AddedFor = null,
    string? Drift = null, int[]? HeadLines = null,
    WalkthroughImageDto? Image = null, WalkthroughHtmlDto? Html = null, WalkthroughDiffDto? Diff = null);

/// <summary>
///  The walkthrough of a session's round 1. At is the full commit sha the code
///  is read at. Done: the agent says it has written every step. Position: the
///  step the owner last read. AtGone (on read): the commit no longer resolves.
/// </summary>
public sealed record WalkthroughDto(
    string At, string? Question, string Answer, IReadOnlyList<string>? Actors,
    IReadOnlyList<WalkthroughStepDto> Steps, bool Done, int NextStep,
    string? Position = null, bool AtGone = false);

public sealed record WalkthroughRequest(
    string? Title, string? Question, string? Answer, string? Agent, string? At,
    IReadOnlyList<string>? Actors, IReadOnlyList<WalkthroughStepRequest>? Steps, string? Board = null, bool? Done = null);

public sealed record WalkthroughAddRequest(string? After, IReadOnlyList<WalkthroughStepRequest>? Steps, string? ReplyTo, bool? Done);

public sealed record WalkthroughUpdateRequest(WalkthroughStepRequest? Step);

public sealed record WalkthroughQuestionRequest(string? Step, string? Body);

public sealed record WalkthroughAnswerRequest(string? Body, string? Author);

public sealed record WalkthroughPositionRequest(string? Step);

/// <summary>A file's text at the pinned commit: whole, or a window from line Start when it is large.</summary>
public sealed record WalkthroughFileDto(string Path, int Start, string Text, int Total, bool Truncated);

public sealed record WalkthroughFilesDto(string At, IReadOnlyList<WalkthroughFileDto> Files);
