import { describe, expect, it } from "vitest"
import type { AgentReview, AgentReviewThread, Walkthrough, WalkthroughFile, WalkthroughStep } from "../../../engine"
import {
  activeIndex,
  driftCounts,
  focusSpan,
  isOpenQuestion,
  linkSteps,
  litLines,
  questionsByStep,
  redact,
  routeGroups,
  sequenceOf,
  shownLines,
  stageKey,
  steadyIndex,
  startIndex,
  stepOfHref,
  toMarkdown,
} from "./walkthroughModel"

const step = (over: Partial<WalkthroughStep> & { id: string }): WalkthroughStep => ({
  title: over.id,
  body: "",
  kind: "note",
  actor: null,
  edge: null,
  file: null,
  lines: null,
  focus: null,
  anchor: null,
  callouts: null,
  call: null,
  ...over,
})

const code = (id: string, file: string, lines: [number, number], focus?: [number, number][]) =>
  step({ id, kind: "code", file, lines, focus: focus ?? null })

const walk = (steps: WalkthroughStep[], over: Partial<Walkthrough> = {}): Walkthrough => ({
  at: "0123456789abcdef0123456789abcdef01234567",
  question: null,
  answer: "",
  actors: null,
  steps,
  done: true,
  nextStep: steps.length + 1,
  ...over,
})

describe("walkthrough model", () => {
  it("links [[sN]] to the step's current number and leaves unknown ids as text", () => {
    const steps = [step({ id: "s1" }), step({ id: "s4" })]
    expect(linkSteps("see [[s4]] and [[s9]]", steps)).toBe("see [step 2](#walkthrough-s4) and [[s9]]")
    expect(stepOfHref("#walkthrough-s4")).toBe("s4")
    expect(stepOfHref("https://example.com")).toBeNull()
  })

  it("reads the step whose top is above the 30% line", () => {
    expect(activeIndex([0, 400, 900], 0, 1000)).toBe(0)
    expect(activeIndex([0, 400, 900], 150, 1000)).toBe(1)
    expect(activeIndex([0, 400, 900], 700, 1000)).toBe(2)
  })

  it("holds the step being read until the line is clearly past a boundary", () => {
    // Step 2 starts at 400; the reading line (30% of 1000) meets it at scrollTop 100.
    const tops = [0, 400, 900]
    expect(steadyIndex(tops, 110, 1000, 0)).toBe(0)
    expect(steadyIndex(tops, 130, 1000, 0)).toBe(1)
    expect(steadyIndex(tops, 90, 1000, 1)).toBe(1)
    expect(steadyIndex(tops, 70, 1000, 1)).toBe(0)
    // A long scroll still lands on the step under the line.
    expect(steadyIndex(tops, 700, 1000, 0)).toBe(2)
    expect(steadyIndex(tops, 0, 1000, 2)).toBe(0)
  })

  it("keys the stage by file, call or route", () => {
    expect(stageKey(code("s1", "a.ts", [1, 2]))).toBe("file:a.ts")
    expect(stageKey(step({ id: "s2", kind: "call" }))).toBe("call:s2")
    expect(stageKey(step({ id: "s3", kind: "recap" }))).toBe("route")
  })

  it("lights the focus ranges, else the whole lines", () => {
    expect([...litLines(code("s1", "a.ts", [3, 5]))]).toEqual([3, 4, 5])
    const s = code(
      "s1",
      "a.ts",
      [1, 20],
      [
        [4, 5],
        [9, 9],
      ],
    )
    expect([...litLines(s)]).toEqual([4, 5, 9])
    expect(focusSpan(s)).toEqual([4, 9])
  })

  it("shows the file when it was read, else the step's stored lines", () => {
    const s = { ...code("s1", "a.ts", [2, 3]), focusText: "b\nc" }
    const files = new Map<string, WalkthroughFile>([
      ["a.ts", { path: "a.ts", start: 1, text: "a\nb\nc", total: 3, truncated: false }],
    ])
    expect(shownLines(s, files)).toEqual({ start: 1, lines: ["a", "b", "c"], whole: true })
    expect(shownLines(s, new Map())).toEqual({ start: 2, lines: ["b", "c"], whole: false })
  })

  it("groups the route by actor, folder or recap", () => {
    const groups = routeGroups([
      { ...code("s1", "src/api/a.ts", [1, 1]), actor: "api" },
      { ...code("s2", "src/api/b.ts", [1, 1]), actor: "api" },
      code("s3", "src/db/c.ts", [1, 1]),
      step({ id: "s4", kind: "recap" }),
    ])
    expect(groups.map((g) => [g.label, g.steps.map((x) => x.n)])).toEqual([
      ["api", [1, 2]],
      ["src/db", [3]],
      ["Recap", [4]],
    ])
  })

  it("draws one arrow per step with a known edge", () => {
    const w = walk(
      [
        step({ id: "s1", edge: { from: "ui", to: "api", label: "POST" } }),
        step({ id: "s2", edge: { from: "api", to: "nowhere", label: null } }),
      ],
      { actors: ["ui", "api"] },
    )
    expect(sequenceOf(w).messages).toEqual([{ id: "s1", n: 1, from: 0, to: 1, label: "POST" }])
  })

  it("collects questions per step and knows which wait for the agent", () => {
    const q = (id: string, line: string, replies: string[]): AgentReviewThread => ({
      id,
      round: 1,
      change: null,
      path: "walkthrough",
      line,
      body: "why?",
      kind: "ask",
      postedAt: "",
      replies: replies.map((author) => ({ author, body: "", at: "", boardId: null })),
    })
    const map = questionsByStep([q("c1", "s2", []), q("c2", "s2", ["guide"]), { ...q("c3", "s1", []), path: "a.ts" }])
    expect(map.get("s2")!.map((t) => [t.id, isOpenQuestion(t)])).toEqual([
      ["c1", true],
      ["c2", false],
    ])
    expect(map.has("s1")).toBe(false)
  })

  it("counts drift and opens where the owner stopped", () => {
    const steps = [
      { ...code("s1", "a", [1, 1]), drift: "moved" as const },
      { ...code("s2", "a", [1, 1]), drift: "changed" as const },
    ]
    expect(driftCounts(steps)).toEqual({ moved: 1, changed: 1 })
    expect(startIndex(walk(steps, { position: "s2" }))).toBe(1)
    expect(startIndex(walk(steps, { position: "s9" }))).toBe(0)
  })

  it("redacts tokens and session ids from calls", () => {
    expect(redact('Authorization: Bearer abc\nX-Session: 42\n{"token": "xyz", "title": "ok"}')).toBe(
      'Authorization: …\nX-Session: …\n{"token": "…", "title": "ok"}',
    )
  })

  it("exports Markdown with numbered steps and their code", () => {
    const steps = [{ ...code("s1", "a.ts", [2, 2]), title: "Two", body: "Then [[s1]]." }]
    const files = new Map<string, WalkthroughFile>([
      ["a.ts", { path: "a.ts", start: 1, text: "one\ntwo", total: 2, truncated: false }],
    ])
    const md = toMarkdown(
      { title: "Tour", agent: "guide", branch: "main" } as AgentReview,
      walk(steps, { answer: "See [[s1]]." }),
      files,
    )
    expect(md).toContain("# Tour")
    expect(md).toContain("guide · at 0123456 on main")
    expect(md).toContain("See step 1.")
    expect(md).toContain("## 1. Two")
    expect(md).toContain("```ts\ntwo\n```")
  })
})
