import Box from "@mui/material/Box"
import Button from "@mui/material/Button"
import TextField from "@mui/material/TextField"
import Typography from "@mui/material/Typography"
import { useState } from "react"
import type { AgentReviewThread, WalkthroughStep } from "../../../engine"
import { Markdown } from "../../Markdown"
import { EASE, TONE_MS } from "./motion"
import { isOpenQuestion, linkSteps } from "./walkthroughModel"

// v0.23.0: under a step of the story, the owner's questions with the agent's
// answers, and a quiet "Ask about this step" that opens a composer.

export function StepQuestions({
  questions,
  steps,
  agent,
}: {
  questions: AgentReviewThread[]
  steps: WalkthroughStep[]
  agent: string | null
}) {
  if (questions.length === 0) return null
  return (
    <Box sx={{ mt: 1.5, display: "flex", flexDirection: "column", gap: 1.25 }}>
      {questions.map((t) => (
        <Box
          key={t.id}
          data-testid="walkthrough-question"
          data-open={isOpenQuestion(t) ? "true" : "false"}
          sx={{ borderLeft: "2px solid var(--pg-review-todo)", pl: 1.25, fontSize: 13 }}
        >
          <Typography sx={{ fontSize: 12, color: "text.secondary" }}>You asked</Typography>
          <Box sx={{ "& p": { my: 0.25 } }}>
            <Markdown text={t.body} />
          </Box>
          {t.replies.map((r, i) => (
            <Box
              key={i}
              data-testid="walkthrough-answer"
              sx={{ mt: 0.75, pl: 1.25, borderLeft: r.author === "human" ? 0 : "2px solid var(--pg-agent)" }}
            >
              <Typography
                sx={{
                  fontSize: 12,
                  color: r.author === "human" ? "text.secondary" : "var(--pg-agent)",
                  fontWeight: 600,
                }}
              >
                {r.author === "human" ? "You" : r.author}
              </Typography>
              <Box sx={{ "& p": { my: 0.25 } }}>
                <Markdown text={linkSteps(r.body, steps)} />
              </Box>
            </Box>
          ))}
          {isOpenQuestion(t) && (
            <Typography sx={{ fontSize: 12, color: "var(--pg-review-todo)", mt: 0.25 }}>
              Waiting for {agent ?? "the agent"}…
            </Typography>
          )}
        </Box>
      ))}
    </Box>
  )
}

export function StepAsk({
  agent,
  active,
  asking,
  onAsk,
  onAskOpen,
}: {
  agent: string | null
  active: boolean
  asking: boolean
  onAsk: (body: string) => Promise<void>
  onAskOpen: (open: boolean) => void
}) {
  const [draft, setDraft] = useState("")
  const [sending, setSending] = useState(false)
  const send = async () => {
    if (!draft.trim()) return
    setSending(true)
    try {
      await onAsk(draft.trim())
      setDraft("")
      onAskOpen(false)
    } finally {
      setSending(false)
    }
  }
  if (!asking)
    return (
      <Button
        size="small"
        data-testid="walkthrough-ask"
        onClick={() => onAskOpen(true)}
        sx={{
          mt: 1,
          ml: -0.75,
          textTransform: "none",
          color: "text.secondary",
          px: 0.75,
          minWidth: 0,
          // Always in the layout, so a step never changes height as it takes over.
          opacity: active ? 1 : 0,
          transition: `opacity ${TONE_MS}ms ${EASE}`,
          "&:focus-visible": { opacity: 1 },
          ".wt-step:hover &": { opacity: 1 },
        }}
      >
        Ask about this step
      </Button>
    )
  return (
    <Box sx={{ mt: 1.25, display: "flex", flexDirection: "column", gap: 0.75 }}>
      <TextField
        autoFocus
        multiline
        minRows={2}
        size="small"
        placeholder={`Ask ${agent ?? "the agent"} about this step`}
        value={draft}
        onChange={(e) => setDraft(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
            e.preventDefault()
            void send()
          } else if (e.key === "Escape") {
            e.stopPropagation()
            onAskOpen(false)
          }
        }}
        slotProps={{ htmlInput: { "data-testid": "walkthrough-ask-input" } }}
      />
      <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end" }}>
        <Button size="small" onClick={() => onAskOpen(false)} sx={{ textTransform: "none" }}>
          Cancel
        </Button>
        <Button
          size="small"
          variant="contained"
          disabled={sending || !draft.trim()}
          data-testid="walkthrough-ask-send"
          onClick={() => void send()}
          sx={{ textTransform: "none" }}
        >
          Ask
        </Button>
      </Box>
    </Box>
  )
}
