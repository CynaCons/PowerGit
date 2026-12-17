import Box from "@mui/material/Box"
import Typography from "@mui/material/Typography"
import { useCallback, useLayoutEffect, useMemo, useRef, type ReactNode } from "react"
import type { Walkthrough, WalkthroughFile } from "../../../engine"
import type { Token } from "../../../highlight"
import { paneSx } from "../../../theme/panels"
import { Chip } from "../reviewChips"
import { CodeLines } from "./CodeLines"
import { DiffChips, DiffStepView } from "./DiffStepView"
import { pageSlot } from "./mediaModel"
import { HtmlView, ImageView } from "./MediaViews"
import { EASE, FADE_MS, glide, reducedMotion } from "./motion"
import { CallView, RouteView } from "./StageViews"
import { focusSpan, shortName, shownLines, stageKey } from "./walkthroughModel"

// v0.23.0: the code stage beside the story. It holds still while a step is
// read and moves only when the next one takes over: within a file the code
// scrolls to the new lit lines; a new file (or a call, or the route) fades in.
// The screen decides when (after scrolling settles); this draws it.
//
// v0.23.2, owner: "maybe better animation for the transitioning between the
// screens." The stage used to drop what it showed and fade the next thing in
// from nothing, which read as a flash. It now crossfades: what was showing
// stays underneath, as a still copy, while the next fades in over it. Within
// a file the code glides to the new lit lines on the story's own easing.

/** Attributes a still copy must not keep: tests and scripts find the live stage by them. */
const LIVE = ["data-testid", "data-line", "data-step", "data-lit", "id"]

/** A still copy of what the stage showed, and a function that gives it the scroll position it had. */
function stillCopy(node: HTMLElement): [HTMLElement, () => void] {
  const code = node.querySelector<HTMLElement>('[data-testid="walkthrough-code"]')
  if (code) return codeCopy(node, code)
  const copy = node.cloneNode(true) as HTMLElement
  const from = [node, ...node.querySelectorAll<HTMLElement>("*")]
  const to = [copy, ...copy.querySelectorAll<HTMLElement>("*")]
  const scrolls: [HTMLElement, number, number][] = []
  from.forEach((el, i) => {
    if (el.scrollTop || el.scrollLeft) scrolls.push([to[i], el.scrollTop, el.scrollLeft])
  })
  for (const el of to) for (const name of LIVE) el.removeAttribute(name)
  copy.style.animation = "none"
  copy.inert = true
  // Scroll offsets are not cloned; they apply once the copy is in the page.
  const settle = () => {
    for (const [el, top, left] of scrolls) {
      el.scrollTop = top
      el.scrollLeft = left
    }
  }
  return [copy, settle]
}

/**
 * v0.24.0: the still copy of a code layer holds only the rows in view. A deep
 * clone of a whole file (thousands of nodes) and the layout its scroll
 * restore forced cost ~300 ms per file change; the copy only has to look the
 * same for the 200 ms of the crossfade.
 */
function codeCopy(node: HTMLElement, code: HTMLElement): [HTMLElement, () => void] {
  const copy = node.cloneNode(false) as HTMLElement
  const box = code.cloneNode(false) as HTMLElement
  const top = code.scrollTop
  const bottom = top + code.clientHeight
  let offset: number | null = null
  for (const row of code.children as HTMLCollectionOf<HTMLElement>) {
    const y = row.offsetTop
    if (y + row.offsetHeight < top) continue
    if (y > bottom) break
    if (offset === null) offset = y - top
    const r = row.cloneNode(true) as HTMLElement
    r.removeAttribute("data-line")
    r.removeAttribute("data-lit")
    r.querySelector("[data-testid]")?.removeAttribute("data-testid")
    box.appendChild(r)
  }
  for (const name of LIVE) box.removeAttribute(name)
  box.style.overflow = "hidden"
  box.style.paddingTop = `${offset ?? 0}px`
  copy.appendChild(box)
  copy.style.animation = "none"
  copy.inert = true
  return [copy, () => undefined]
}

/** What the stage shows now. It fades in; on its way out it hands itself to `onLeave`. */
function Layer({ onLeave, children }: { onLeave: (node: HTMLElement) => void; children: ReactNode }) {
  const el = useRef<HTMLDivElement | null>(null)
  useLayoutEffect(() => {
    const node = el.current
    return () => {
      if (node) onLeave(node)
    }
  }, [onLeave])
  return (
    <Box
      ref={el}
      sx={{
        position: "absolute",
        inset: 0,
        bgcolor: "var(--pg-code-bg)",
        animation: `pgWalkIn ${FADE_MS}ms ${EASE}`,
        "@keyframes pgWalkIn": { from: { opacity: 0 }, to: { opacity: 1 } },
        "@media (prefers-reduced-motion: reduce)": { animation: "none" },
      }}
    >
      {children}
    </Box>
  )
}

export function PathLabel({ path }: { path: string }) {
  const cut = path.lastIndexOf("/") + 1
  return (
    <Box
      component="span"
      sx={{
        fontFamily: "var(--pg-font-mono)",
        fontSize: 12.5,
        color: "text.secondary",
        minWidth: 0,
        overflow: "hidden",
        textOverflow: "ellipsis",
        whiteSpace: "nowrap",
      }}
    >
      {path.slice(0, cut)}
      <Box component="b" sx={{ color: "text.primary", fontWeight: 500 }}>
        {path.slice(cut)}
      </Box>
    </Box>
  )
}

export function DriftChip({
  drift,
  headLines,
  at,
}: {
  drift?: string | null
  headLines?: [number, number] | null
  at: string
}) {
  if (drift === "moved" && headLines)
    return (
      <Chip tone="wait" testid="walkthrough-drift">
        moved: lines {headLines[0]}–{headLines[1]} at HEAD
      </Chip>
    )
  if (drift === "changed")
    return (
      <Chip tone="wait" testid="walkthrough-drift">
        changed since {at.slice(0, 7)}
      </Chip>
    )
  return null
}

export function CodeStage({
  walk,
  index,
  files,
  tokens,
  hot,
  onHot,
  agent,
  onGo,
  assets,
}: {
  walk: Walkthrough
  index: number
  files: Map<string, WalkthroughFile>
  tokens: Map<string, Token[][]>
  hot: number | null
  onHot: (line: number | null) => void
  agent: string | null
  onGo: (id: string) => void
  assets: Map<string, string>
}) {
  const step = walk.steps[index]
  const code = useRef<HTMLDivElement | null>(null)
  const key = step ? stageKey(step) : "empty"
  const previous = walk.steps[index - 1]
  const shown = useMemo(() => (step ? shownLines(step, files) : null), [step, files])

  // The layer on its way out leaves a still copy under the one fading in.
  const under = useRef<HTMLDivElement | null>(null)
  const leave = useCallback((node: HTMLElement) => {
    const host = under.current
    if (!host || !host.isConnected || reducedMotion()) return
    // Copied now, while it still has its scroll position; shown only if it
    // really left (React's development double-mount cleans up a layer that stays).
    const [copy, settle] = stillCopy(node)
    queueMicrotask(() => {
      if (node.isConnected || !host.isConnected) return
      host.replaceChildren(copy)
      settle()
      window.setTimeout(() => copy.remove(), FADE_MS + 60)
    })
  }, [])

  // Bring the lit lines to the upper middle of the stage: gliding within a
  // file, at once when the file just changed (its layer fades in already).
  const lastKey = useRef<string | null>(null)
  const stop = useRef<(() => void) | null>(null)
  useLayoutEffect(() => {
    const box = code.current
    const span = step ? focusSpan(step) : null
    if (!box || !span) return
    const a = box.querySelector<HTMLElement>(`[data-line="${span[0]}"]`)
    const b = box.querySelector<HTMLElement>(`[data-line="${span[1]}"]`)
    if (!a || !b) return
    const height = b.offsetTop + b.offsetHeight - a.offsetTop
    const top = Math.max(0, a.offsetTop - Math.max(24, (box.clientHeight - height) / 2.6))
    stop.current?.()
    if (lastKey.current === key) stop.current = glide(box, top)
    else box.scrollTop = top
    lastKey.current = key
  }, [step, key])
  useLayoutEffect(() => () => stop.current?.(), [])

  if (!step) return <Box sx={{ ...paneSx }} />
  const fromOther = previous?.file && step.file && previous.file !== step.file
  return (
    <Box
      data-testid="walkthrough-stage"
      data-step={step.id}
      data-stage={key}
      sx={{ ...paneSx, display: "flex", flexDirection: "column", minWidth: 0, minHeight: 0 }}
    >
      <Box
        sx={{
          display: "flex",
          alignItems: "center",
          gap: 1,
          px: 1.5,
          py: 0.75,
          minHeight: 40,
          borderBottom: 1,
          borderColor: "divider",
          flexWrap: "wrap",
        }}
      >
        {step.kind === "code" && step.file ? (
          <>
            {fromOther && (
              <Typography component="span" sx={{ fontSize: 11.5, color: "text.secondary" }}>
                from {shortName(previous!)} →
              </Typography>
            )}
            <PathLabel path={step.file} />
            {step.lines && (
              <Chip tone="muted">
                lines {step.lines[0]}–{step.lines[1]} · {walk.at.slice(0, 7)}
              </Chip>
            )}
            <DriftChip drift={step.drift} headLines={step.headLines} at={walk.at} />
          </>
        ) : step.kind === "diff" && step.diff ? (
          <>
            <PathLabel path={step.diff.file} />
            <DiffChips step={step} />
          </>
        ) : (
          <Typography sx={{ fontSize: 13, fontWeight: 600 }}>
            {step.kind === "call"
              ? (step.edge?.label ?? "Example call")
              : step.kind === "output"
                ? "Output"
                : step.kind === "image" || step.kind === "html"
                  ? step.title
                  : "The route"}
          </Typography>
        )}
      </Box>
      <Box sx={{ flex: 1, minHeight: 0, position: "relative", bgcolor: "var(--pg-code-bg)" }}>
        <Box ref={under} aria-hidden sx={{ position: "absolute", inset: 0, pointerEvents: "none" }} />
        <Layer key={key} onLeave={leave}>
          {step.kind === "code" && shown ? (
            <CodeLines
              ref={code}
              step={step}
              shown={shown}
              tokens={tokens.get(step.file!) ?? null}
              hot={hot}
              onHot={onHot}
              scroll
            />
          ) : step.kind === "diff" ? (
            <DiffStepView step={step} fill />
          ) : step.kind === "call" || step.kind === "output" ? (
            <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
              <CallView key={step.id} step={step} agent={agent} />
            </Box>
          ) : step.kind === "image" || step.kind === "html" ? (
            <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
              {step.kind === "image" ? (
                <ImageView step={step} src={step.image ? (assets.get(step.image.asset) ?? null) : null} fill />
              ) : (
                <HtmlView step={step} src={assets.get(pageSlot(step.id)) ?? null} fill />
              )}
            </Box>
          ) : (
            <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
              <RouteView walk={walk} onGo={onGo} />
            </Box>
          )}
        </Layer>
      </Box>
    </Box>
  )
}
