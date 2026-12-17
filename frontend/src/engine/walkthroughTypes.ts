// v0.23.0: guided code walkthroughs, mirroring WalkthroughDtos.cs.
/** v0.23.0: guided code walkthroughs (GitHost.Walkthroughs.cs, docs/design/walkthroughs.md). */
export type WalkthroughStepKind = "code" | "diff" | "call" | "output" | "note" | "recap" | "image" | "html"
/** v0.23.1: a picture stored by content; fetch it with walkthroughAsset. */
export type WalkthroughImage = {
  asset: string
  type: string
  alt: string
  caption: string | null
  file: string | null
  bytes: number
}
/**
 * v0.23.1: a page the agent wrote. v0.25.0: it may run scripts (a canvas); the
 * engine serves it sandboxed, with no network, and `key` opens its page route.
 */
export type WalkthroughHtml = {
  html: string
  height: number | null
  caption: string | null
  file?: string | null
  key?: string | null
}
/** v0.25.0: git's diff of one file between two commits (from null: to is a root commit). */
export type WalkthroughDiff = {
  file: string
  from: string | null
  to: string
  text: string
  added: number
  removed: number
}
export type WalkthroughCall = {
  request: string | null
  responses: { label: string; body: string }[] | null
  source: string | null
  lang: string | null
}
export type WalkthroughStep = {
  id: string
  title: string
  body: string
  kind: WalkthroughStepKind
  actor: string | null
  edge: { from: string; to: string; label: string | null } | null
  file: string | null
  lines: [number, number] | null
  focus: [number, number][] | null
  anchor: string | null
  callouts: { line: number; body: string }[] | null
  call: WalkthroughCall | null
  blob?: string | null
  focusText?: string | null
  addedFor?: string | null
  /** On read: the lit lines against HEAD. */
  drift?: "unchanged" | "moved" | "changed" | null
  headLines?: [number, number] | null
  image?: WalkthroughImage | null
  html?: WalkthroughHtml | null
  diff?: WalkthroughDiff | null
}
export type Walkthrough = {
  at: string
  question: string | null
  answer: string
  actors: string[] | null
  steps: WalkthroughStep[]
  done: boolean
  nextStep: number
  position?: string | null
  atGone?: boolean
}
export type WalkthroughFile = { path: string; start: number; text: string; total: number; truncated: boolean }
export type WalkthroughFiles = { at: string; files: WalkthroughFile[] }
