import type { AgentReview, AgentReviewThread, Walkthrough, WalkthroughFile, WalkthroughStep } from "../../../engine"

// v0.23.0: guided code walkthroughs (docs/design/walkthroughs.md). The pure
// half of the reader: step numbers and links, which step is being read, the
// route's groups, the lines a step shows, the recap's sequence, the export.

/** A link to a step inside a walkthrough's Markdown. */
export const STEP_HREF = "#walkthrough-"

/** [[s3]] → a Markdown link to step 3 by its current number; an unknown id stays as text. */
export function linkSteps(text: string, steps: WalkthroughStep[]): string {
  return text.replace(/\[\[(s[0-9]+)\]\]/g, (whole, id: string) => {
    const n = steps.findIndex((s) => s.id === id) + 1
    return n > 0 ? `[step ${n}](${STEP_HREF}${id})` : whole
  })
}

/** The step id of a step link, or null. */
export const stepOfHref = (href: string) => (href.startsWith(STEP_HREF) ? href.slice(STEP_HREF.length) : null)

/**
 * The step being read: the last whose top is at or above a line 30% down the
 * story column. `tops` are the steps' offsets inside the scroller, in order.
 */
export function activeIndex(tops: number[], scrollTop: number, height: number): number {
  const line = scrollTop + height * 0.3
  let best = 0
  tops.forEach((top, i) => {
    if (top <= line) best = i
  })
  return best
}

/**
 * v0.23.2, owner: "Right now, scrolling is a bit messy." The step being read,
 * but reluctant to change: with the reading line resting on a boundary, a
 * pixel of scroll either way used to flip the active step (and the stage with
 * it). The step now changes only once the line is `slack` px past the
 * boundary, in either direction.
 */
export function steadyIndex(tops: number[], scrollTop: number, height: number, current: number, slack = 28): number {
  const forward = activeIndex(tops, scrollTop - slack, height)
  if (forward > current) return forward
  const back = activeIndex(tops, scrollTop + slack, height)
  return back < current ? back : current
}

/** What the code stage shows for a step: a file, a call, or the route. Changing it crossfades the stage. */
export const stageKey = (s: WalkthroughStep) =>
  s.kind === "code" && s.file
    ? `file:${s.file}`
    : s.kind === "diff"
      ? `diff:${s.id}`
      : s.kind === "call" || s.kind === "output"
        ? `call:${s.id}`
        : s.kind === "image" || s.kind === "html"
          ? `media:${s.id}`
          : "route"

/** The lit lines of a code step. */
export function litLines(s: WalkthroughStep): Set<number> {
  const lit = new Set<number>()
  const ranges = s.focus && s.focus.length > 0 ? s.focus : s.lines ? [s.lines] : []
  for (const [a, b] of ranges) for (let i = a; i <= b; i++) lit.add(i)
  return lit
}

/** The outer span of the lit lines (what drift is judged on). */
export function focusSpan(s: WalkthroughStep): [number, number] | null {
  const ranges = s.focus && s.focus.length > 0 ? s.focus : s.lines ? [s.lines] : []
  if (ranges.length === 0) return null
  return [Math.min(...ranges.map((r) => r[0])), Math.max(...ranges.map((r) => r[1]))]
}

export type ShownLines = { start: number; lines: string[]; whole: boolean }

/**
 * The lines the stage shows for a code step: the file as read at the commit
 * (whole or the engine's window), or, when the commit is gone, the step's
 * own stored lit lines.
 */
export function shownLines(s: WalkthroughStep, files: Map<string, WalkthroughFile>): ShownLines | null {
  if (s.kind !== "code" || !s.file) return null
  const f = files.get(s.file)
  if (f) return { start: f.start, lines: f.text.split("\n"), whole: !f.truncated }
  const span = focusSpan(s)
  if (s.focusText == null || !span) return null
  return { start: span[0], lines: s.focusText.split("\n"), whole: false }
}

export type RouteGroup = { label: string; steps: { step: WalkthroughStep; n: number }[] }

/** Consecutive steps grouped by where they run (their actor), or by "Recap" / their file's folder without one. */
export function routeGroups(steps: WalkthroughStep[]): RouteGroup[] {
  const groups: RouteGroup[] = []
  steps.forEach((step, i) => {
    const label =
      step.actor ??
      (step.kind === "recap"
        ? "Recap"
        : step.edge
          ? `${step.edge.from} → ${step.edge.to}`
          : (step.file ?? step.diff?.file)
            ? folderOf(step.file ?? step.diff!.file)
            : (groups.at(-1)?.label ?? "Steps"))
    const last = groups.at(-1)
    if (last && last.label === label) last.steps.push({ step, n: i + 1 })
    else groups.push({ label, steps: [{ step, n: i + 1 }] })
  })
  return groups
}

const folderOf = (file: string) => (file.includes("/") ? file.slice(0, file.lastIndexOf("/")) : ".")

/** The short name a step wears on the stage and in the progress line. */
export function shortName(s: WalkthroughStep): string {
  if (s.kind === "code" && s.file) return s.file.slice(s.file.lastIndexOf("/") + 1)
  if (s.kind === "diff" && s.diff) return `${s.diff.file.slice(s.diff.file.lastIndexOf("/") + 1)} · diff`
  if (s.kind === "call") return s.edge?.label ?? "Example call"
  if (s.kind === "output") return "Output"
  if (s.kind === "recap") return "Recap"
  if (s.kind === "image") return "Image"
  if (s.kind === "html") return "View"
  return s.title.length > 24 ? `${s.title.slice(0, 23)}…` : s.title
}

export type SequenceMessage = { id: string; n: number; from: number; to: number; label: string }

/** The recap's sequence diagram: the actors, and one arrow per step with an edge. */
export function sequenceOf(walk: Walkthrough): { actors: string[]; messages: SequenceMessage[] } {
  const actors = walk.actors ?? []
  const messages: SequenceMessage[] = []
  walk.steps.forEach((s, i) => {
    if (!s.edge) return
    const from = actors.indexOf(s.edge.from)
    const to = actors.indexOf(s.edge.to)
    if (from < 0 || to < 0) return
    messages.push({ id: s.id, n: i + 1, from, to, label: s.edge.label ?? s.title })
  })
  return { actors, messages }
}

/** The owner's questions, per step id, in the order asked. */
export function questionsByStep(threads: AgentReviewThread[] | null | undefined): Map<string, AgentReviewThread[]> {
  const map = new Map<string, AgentReviewThread[]>()
  for (const t of threads ?? []) {
    if (t.path !== "walkthrough" || t.kind !== "ask") continue
    map.set(t.line, [...(map.get(t.line) ?? []), t])
  }
  return map
}

/** A question still waiting for the agent: the last word is the owner's. */
export const isOpenQuestion = (t: AgentReviewThread) => t.replies.length === 0 || t.replies.at(-1)!.author === "human"

/** Steps whose lit lines moved or changed since the commit. */
export function driftCounts(steps: WalkthroughStep[]) {
  return {
    moved: steps.filter((s) => s.drift === "moved").length,
    changed: steps.filter((s) => s.drift === "changed").length,
  }
}

/** The step to open at: where the owner stopped, else the first. */
export function startIndex(walk: Walkthrough): number {
  const at = walk.steps.findIndex((s) => s.id === walk.position)
  return at < 0 ? 0 : at
}

// Session ids, idempotency keys and bearer tokens do not belong in an export
// that may be pasted elsewhere: the call steps are the agent's report.
const SECRET =
  /\b(authorization|x-session|x-api-key|api[-_]?key|token|password|secret|cookie|idempotencykey)("?\s*[:=]\s*"?)([^\s",}]+)/gi
// An Authorization header's scheme and credentials both go ("Bearer abc").
const AUTH_HEADER = /\b(authorization\s*:\s*)[^\n"]+/gi
export const redact = (text: string) =>
  text
    .replace(AUTH_HEADER, "$1…")
    .replace(SECRET, (m, key: string, sep: string, value: string) => (value === "…" ? m : `${key}${sep}…`))

const fence = (text: string, lang = "") => {
  const ticks = text.includes("```") ? "````" : "```"
  return `${ticks}${lang}\n${text}\n${ticks}`
}

/** The walkthrough as Markdown, with each step's code inline (copied from the reader). */
export function toMarkdown(session: AgentReview, walk: Walkthrough, files: Map<string, WalkthroughFile>): string {
  const out: string[] = [`# ${session.title}`, ""]
  out.push(
    `${session.agent ?? "agent"} · at ${walk.at.slice(0, 7)}${session.branch ? ` on ${session.branch}` : ""}`,
    "",
  )
  if (walk.question) out.push(`> ${walk.question.replace(/\n/g, "\n> ")}`, "")
  out.push(
    walk.answer.replace(/\[\[(s[0-9]+)\]\]/g, (w, id: string) => numbered(walk, id) ?? w),
    "",
  )
  walk.steps.forEach((s, i) => {
    out.push(`## ${i + 1}. ${s.title}`, "")
    if (s.file && s.lines) out.push(`\`${s.file}\` lines ${s.lines[0]}–${s.lines[1]}`, "")
    out.push(
      s.body.replace(/\[\[(s[0-9]+)\]\]/g, (w, id: string) => numbered(walk, id) ?? w),
      "",
    )
    const shown = shownLines(s, files)
    if (shown && s.lines) {
      const [a, b] = s.lines
      const from = Math.max(a, shown.start)
      const slice = shown.lines.slice(from - shown.start, b - shown.start + 1)
      const lang = s.file?.split(".").pop() ?? ""
      out.push(fence(slice.join("\n"), lang), "")
    }
    for (const [k, c] of (s.callouts ?? []).entries()) out.push(`${k + 1}. Line ${c.line}: ${c.body}`)
    if ((s.callouts ?? []).length > 0) out.push("")
    if (s.diff)
      out.push(
        `\`${s.diff.file}\` ${s.diff.from ? s.diff.from.slice(0, 7) : "(root)"} → ${s.diff.to.slice(0, 7)}`,
        "",
        fence(s.diff.text, "diff"),
        "",
      )
    if (s.image) out.push(`*Image: ${s.image.alt}*${s.image.caption ? ` (${s.image.caption})` : ""}`, "")
    if (s.html) out.push(s.html.caption ? `*${s.html.caption}*` : "*HTML view*", "", fence(s.html.html, "html"), "")
    if (s.call) {
      if (s.call.source)
        out.push(`Reported by ${session.agent ?? "the agent"} from \`${s.call.source}\`, not checked by PowerGit.`, "")
      if (s.call.request) out.push(fence(redact(s.call.request), s.call.lang ?? ""), "")
      for (const r of s.call.responses ?? []) out.push(`${r.label}:`, "", fence(redact(r.body), s.call.lang ?? ""), "")
    }
  })
  return (
    out
      .join("\n")
      .replace(/\n{3,}/g, "\n\n")
      .trimEnd() + "\n"
  )
}

function numbered(walk: Walkthrough, id: string): string | null {
  const n = walk.steps.findIndex((s) => s.id === id) + 1
  return n > 0 ? `step ${n}` : null
}
