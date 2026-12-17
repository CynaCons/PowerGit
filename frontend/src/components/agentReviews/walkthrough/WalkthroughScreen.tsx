import ArrowBackIcon from "@mui/icons-material/ArrowBack"
import Box from "@mui/material/Box"
import Button from "@mui/material/Button"
import IconButton from "@mui/material/IconButton"
import Typography from "@mui/material/Typography"
import { useTheme } from "@mui/material/styles"
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react"
import { describeThrown, type AgentReview, type AgentReviewThread, type EngineClient } from "../../../engine"
import { askWalkthrough, setWalkthroughPosition } from "../../../engine/agentReviews"
import { deskGap, paneSx } from "../../../theme/panels"
import { copyToClipboard } from "../../clipboard"
import { Markdown } from "../../Markdown"
import { MarkdownLinks } from "../../markdownLinks"
import { Chip } from "../reviewChips"
import { latestRound } from "../roundModel"
import { CodeStage } from "./CodeStage"
import { RouteProgress } from "./RouteProgress"
import { StoryStep } from "./StoryStep"
import { useWalkthroughAssets } from "./useWalkthroughAssets"
import { pageSlot, pageUrl } from "./mediaModel"
import { useStoryScroll } from "./useStoryScroll"
import { useWalkthroughFiles } from "./useWalkthroughFiles"
import {
  driftCounts,
  isOpenQuestion,
  linkSteps,
  questionsByStep,
  startIndex,
  stepOfHref,
  toMarkdown,
} from "./walkthroughModel"

// v0.23.0: a guided code walkthrough (docs/design/walkthroughs.md, layout A
// of docs/prototypes/walkthroughs-v1.html, owner: "This is very good. You
// can build it and release it."). The agent's story on the left, read by
// scrolling; the code stage on the right holds still while a step is read
// and moves when the next takes over; a progress line shows where you are.
// Under 1100 px the story becomes a notebook: each step carries its own code.
//
// v0.23.2, owner: "I don't need to click on the one at the top. It can be
// read-only. I would prefer to click on the steps on the left." The steps of
// the story are the navigation (StoryStep), the top is a read-only progress
// line (RouteProgress), and the scrolling is useStoryScroll's.

const NOTEBOOK_PX = 1100
const POSITION_MS = 800
const NO_QUESTIONS: AgentReviewThread[] = []
const noHot = () => {}

export function WalkthroughScreen({
  engine,
  session,
  reload,
  onBack,
  onChanged,
}: {
  engine: EngineClient
  session: AgentReview
  reload: () => Promise<void>
  onBack: () => void
  onChanged: () => void
}) {
  const walk = latestRound(session)!.walkthrough!
  const steps = walk.steps
  const open = session.status === "pending"
  const { files, tokens } = useWalkthroughFiles(engine, session.id, walk)
  const pictures = useWalkthroughAssets(engine, session.id, walk)
  // v0.25.0: each HTML step's page URL rides beside the pictures (pageSlot).
  const mode = useTheme().palette.mode
  const assets = useMemo(() => {
    const all = new Map(pictures)
    for (const s of walk.steps) {
      const url = pageUrl(engine.baseUrl, engine.repoPath(), session.id, s, mode)
      if (url) all.set(pageSlot(s.id), url)
    }
    return all
  }, [pictures, walk.steps, engine, session.id, mode])
  const questions = useMemo(() => questionsByStep(session.comments), [session.comments])
  const [hot, setHot] = useState<number | null>(null)
  const [asking, setAsking] = useState<string | null>(null)
  const [notebook, setNotebook] = useState(false)
  const [copied, setCopied] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const screen = useRef<HTMLDivElement | null>(null)
  const story = useRef<HTMLDivElement | null>(null)
  const stepEls = useRef(new Map<string, HTMLDivElement>())
  const [start] = useState(() => startIndex(walk))
  const { reading, staged, go, stepBy, onScroll, onGrab } = useStoryScroll(steps, story, stepEls, start)
  const drift = driftCounts(steps)
  const waiting = [...questions.values()].flat().filter(isOpenQuestion).length

  // The notebook below 1100 px of the screen's own width.
  useLayoutEffect(() => {
    const el = screen.current
    if (!el) return
    const fit = () => setNotebook(el.clientWidth < NOTEBOOK_PX)
    fit()
    const ro = new ResizeObserver(fit)
    ro.observe(el)
    return () => ro.disconnect()
  }, [])

  useEffect(() => setHot(null), [staged])

  // Remember where the owner is; the last step marks the walkthrough read.
  const reported = useRef(walk.position ?? null)
  useEffect(() => {
    const id = steps[reading]?.id
    if (!id || id === reported.current) return
    const t = window.setTimeout(() => {
      reported.current = id
      setWalkthroughPosition(engine, session.id, id)
        .then(() => {
          if (reading === steps.length - 1) onChanged()
        })
        .catch(() => {})
    }, POSITION_MS)
    return () => window.clearTimeout(t)
  }, [engine, onChanged, reading, session.id, steps])

  const askNow = async (stepId: string, body: string) => {
    setError(null)
    try {
      await askWalkthrough(engine, session.id, stepId, body)
      await reload()
      onChanged()
    } catch (e) {
      setError(describeThrown(e))
      throw e
    }
  }

  // v0.24.0: stable props for the memoised steps; the latest closures run.
  const latest = useRef({ askNow, setAsking })
  latest.current = { askNow, setAsking }
  const ask = useCallback((stepId: string, body: string) => latest.current.askNow(stepId, body), [])
  const askOpen = useCallback((stepId: string, on: boolean) => setAsking(on ? stepId : null), [])
  const stepRefs = useRef(new Map<string, (el: HTMLDivElement | null) => void>())
  const stepRef = (id: string) => {
    let f = stepRefs.current.get(id)
    if (!f) {
      f = (el) => {
        if (el) stepEls.current.set(id, el)
        else stepEls.current.delete(id)
      }
      stepRefs.current.set(id, f)
    }
    return f
  }

  // Keys while no text box has the focus: J / K or Space / Shift+Space step,
  // Q asks about the step being read, Esc goes back.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null
      if (target && (target.tagName === "TEXTAREA" || target.tagName === "INPUT" || target.isContentEditable)) return
      if (e.ctrlKey || e.altKey || e.metaKey) return
      const k = e.key.toLowerCase()
      if (e.key === "Escape") onBack()
      else if (k === "j" || (e.key === " " && !e.shiftKey)) stepBy(1)
      else if (k === "k" || (e.key === " " && e.shiftKey)) stepBy(-1)
      else if (k === "q" && open && steps[reading]) setAsking(steps[reading].id)
      else return
      e.preventDefault()
    }
    window.addEventListener("keydown", onKey)
    return () => window.removeEventListener("keydown", onKey)
  })

  const follow = useCallback(
    (href: string) => {
      const id = stepOfHref(href)
      if (id) go(id)
    },
    [go],
  )
  const copy = async () => {
    await copyToClipboard(toMarkdown(session, walk, files))
    setCopied(true)
    window.setTimeout(() => setCopied(false), 1600)
  }

  return (
    <MarkdownLinks.Provider value={follow}>
      <Box
        ref={screen}
        data-testid="walkthrough-screen"
        data-reading={steps[reading]?.id}
        data-staged={steps[staged]?.id}
        data-notebook={notebook ? "true" : "false"}
        sx={{ flex: 1, minHeight: 0, minWidth: 0, display: "flex", flexDirection: "column", gap: deskGap }}
      >
        <Box data-testid="walkthrough-header" sx={{ ...paneSx, flexShrink: 0 }}>
          <Box sx={{ display: "flex", alignItems: "center", gap: 1, flexWrap: "wrap", px: 1.5, pt: 1 }}>
            <IconButton
              size="small"
              aria-label="Back to the agent reviews"
              data-testid="agent-review-back"
              onClick={onBack}
            >
              <ArrowBackIcon fontSize="small" />
            </IconButton>
            <Typography sx={{ fontWeight: 600 }}>{session.title}</Typography>
            <Chip tone="agent">walkthrough</Chip>
            <Chip tone="muted">
              {steps.length} step{steps.length === 1 ? "" : "s"}
            </Chip>
            {open && !walk.done && (
              <Chip tone="agent" testid="walkthrough-writing">
                {session.agent ?? "the agent"} is still writing…
              </Chip>
            )}
            {waiting > 0 && (
              <Chip tone="wait">
                {waiting} question{waiting === 1 ? "" : "s"} waiting
              </Chip>
            )}
            {drift.moved + drift.changed > 0 && (
              <Chip tone="wait" testid="walkthrough-drift-count">
                {[drift.changed > 0 && `${drift.changed} changed`, drift.moved > 0 && `${drift.moved} moved`]
                  .filter(Boolean)
                  .join(" · ")}{" "}
                since {walk.at.slice(0, 7)}
              </Chip>
            )}
            {!open && <Chip tone="muted">closed</Chip>}
            <Box sx={{ flex: 1 }} />
            <Button
              size="small"
              data-testid="walkthrough-copy"
              onClick={() => void copy()}
              sx={{ textTransform: "none" }}
            >
              {copied ? "Copied" : "Copy as Markdown"}
            </Button>
          </Box>
          <Typography sx={{ fontSize: 12, color: "text.secondary", px: 1.5, pl: 6, mt: -0.25 }}>
            {[session.agent, `at ${walk.at.slice(0, 7)}`, session.branch].filter(Boolean).join(" · ")}
          </Typography>
          {walk.atGone && (
            <Box
              data-testid="walkthrough-at-gone"
              sx={{
                mx: 1.5,
                mt: 0.75,
                px: 1.25,
                py: 0.75,
                borderRadius: 1,
                bgcolor: "var(--pg-review-todo-bg)",
                color: "var(--pg-review-todo)",
                fontSize: 12.5,
              }}
            >
              Commit {walk.at.slice(0, 7)} is no longer in this repository. The steps show the lines as the agent stored
              them.
            </Box>
          )}
          {error && (
            <Typography data-testid="agent-review-error" color="error" sx={{ fontSize: 12, px: 1.5, mt: 0.5 }}>
              {error}
            </Typography>
          )}
          <Box sx={{ borderTop: 1, borderColor: "divider", mt: 0.75 }}>
            <RouteProgress steps={steps} index={reading} questions={questions} />
          </Box>
        </Box>
        <Box
          sx={{
            flex: 1,
            minHeight: 0,
            display: "grid",
            gridTemplateColumns: notebook ? "minmax(0, 1fr)" : "minmax(360px, 5fr) minmax(0, 7fr)",
            gap: deskGap,
          }}
        >
          <Box
            ref={story}
            data-testid="walkthrough-story"
            onScroll={onScroll}
            onWheel={onGrab}
            onTouchStart={onGrab}
            onPointerDown={onGrab}
            sx={{
              ...paneSx,
              position: "relative",
              overflow: "auto",
              minHeight: 0,
              scrollbarWidth: "thin",
              // A step's tint and number never shift when the scrollbar comes and goes.
              scrollbarGutter: "stable",
              overflowAnchor: "none",
            }}
          >
            <Box
              data-testid="walkthrough-intro"
              sx={{
                px: 2.5,
                pt: 2.25,
                pb: 1.75,
                mb: 0.5,
                borderBottom: 1,
                borderColor: "divider",
                maxWidth: notebook ? 860 : undefined,
                mx: notebook ? "auto" : 0,
              }}
            >
              {walk.question && (
                <Box
                  sx={{
                    borderLeft: "3px solid var(--pg-border-strong)",
                    pl: 1.25,
                    mb: 1.25,
                    color: "text.secondary",
                    fontSize: 13.5,
                  }}
                >
                  <Typography sx={{ fontSize: 11.5, mb: 0.25 }}>You asked</Typography>
                  <Markdown text={walk.question} />
                </Box>
              )}
              <Box sx={{ fontSize: 14.5, lineHeight: 1.6, "& p": { my: 0.75 } }}>
                <Markdown text={linkSteps(walk.answer, steps)} />
              </Box>
            </Box>
            <Box sx={{ maxWidth: notebook ? 860 : undefined, mx: notebook ? "auto" : 0 }}>
              {steps.map((s, i) => (
                <StoryStep
                  key={s.id}
                  ref={stepRef(s.id)}
                  step={s}
                  n={i + 1}
                  walk={walk}
                  active={i === reading}
                  questions={questions.get(s.id) ?? NO_QUESTIONS}
                  agent={session.agent}
                  hot={i === staged ? hot : null}
                  onHot={i === staged || notebook ? setHot : noHot}
                  onGo={go}
                  onAsk={open ? ask : null}
                  asking={asking === s.id}
                  onAskOpen={askOpen}
                  notebook={notebook}
                  files={files}
                  tokens={tokens}
                  assets={assets}
                />
              ))}
              <Box
                data-testid="walkthrough-end"
                sx={{ px: 6.5, py: 2.5, color: "text.secondary", fontSize: 13, minHeight: notebook ? 0 : "70vh" }}
              >
                {open && !walk.done
                  ? `${session.agent ?? "The agent"} is still adding steps.`
                  : "End of the walkthrough."}
              </Box>
            </Box>
          </Box>
          {!notebook && (
            <CodeStage
              walk={walk}
              index={staged}
              files={files}
              tokens={tokens}
              hot={hot}
              onHot={setHot}
              agent={session.agent}
              onGo={go}
              assets={assets}
            />
          )}
        </Box>
      </Box>
    </MarkdownLinks.Provider>
  )
}
