import Box from "@mui/material/Box"
import { useState } from "react"
import type { Walkthrough, WalkthroughStep } from "../../../engine"
import { Chip } from "../reviewChips"
import { redact, sequenceOf, shortName } from "./walkthroughModel"

// v0.23.0: what the stage shows when a step is not a file: an example call
// (or a run's output) as the agent reported it, and the route as a sequence
// diagram drawn from the walkthrough's actors and its steps' edges.

const blockSx = {
  border: 1,
  borderColor: "divider",
  borderRadius: 1,
  overflow: "hidden",
  "& pre": {
    m: 0,
    px: 1.5,
    py: 1.25,
    fontFamily: "var(--pg-font-mono)",
    fontSize: 12.5,
    lineHeight: "20px",
    whiteSpace: "pre-wrap",
    wordBreak: "break-word",
    fontVariantLigatures: "none",
  },
} as const

const headSx = {
  display: "flex",
  alignItems: "center",
  gap: 1,
  px: 1.25,
  py: 0.5,
  bgcolor: "var(--pg-surface-sunken)",
  borderBottom: 1,
  borderColor: "divider",
  fontSize: 11.5,
  color: "text.secondary",
} as const

/** An example call: PowerGit cannot check it, so it says whose report it is. */
export function CallView({ step, agent }: { step: WalkthroughStep; agent: string | null }) {
  const [tab, setTab] = useState(0)
  const call = step.call
  if (!call) return null
  const responses = call.responses ?? []
  const shown = responses[Math.min(tab, responses.length - 1)]
  return (
    <Box data-testid="walkthrough-call" sx={{ display: "flex", flexDirection: "column", gap: 1.5 }}>
      <Box
        sx={{
          display: "flex",
          alignItems: "center",
          gap: 0.75,
          flexWrap: "wrap",
          fontSize: 12,
          color: "text.secondary",
        }}
      >
        <Chip tone="agent" testid="walkthrough-reported">
          Reported by {agent ?? "the agent"}
        </Chip>
        {call.source && (
          <>
            from{" "}
            <Box component="code" sx={{ fontFamily: "var(--pg-font-mono)", fontSize: 11.5 }}>
              {call.source}
            </Box>
          </>
        )}
        <span>· not checked by PowerGit</span>
      </Box>
      {call.request && (
        <Box sx={blockSx}>
          <Box sx={headSx}>{step.kind === "output" ? "Command" : "Request"}</Box>
          <pre>{redact(call.request)}</pre>
        </Box>
      )}
      {shown && (
        <Box sx={blockSx}>
          <Box sx={headSx}>
            {step.kind === "output" ? "Output" : "Response"}
            {responses.length > 1 && (
              <Box role="tablist" sx={{ ml: "auto", display: "flex", gap: 0.25 }}>
                {responses.map((r, i) => (
                  <Box
                    key={i}
                    component="button"
                    role="tab"
                    aria-selected={i === tab}
                    data-testid="walkthrough-response-tab"
                    onClick={() => setTab(i)}
                    sx={{
                      border: 0,
                      font: "inherit",
                      fontSize: 11.5,
                      px: 1,
                      py: 0.25,
                      borderRadius: 0.75,
                      cursor: "pointer",
                      color: i === tab ? "text.primary" : "text.secondary",
                      bgcolor: i === tab ? "background.paper" : "transparent",
                      boxShadow: i === tab ? "var(--pg-card-shadow)" : "none",
                    }}
                  >
                    {r.label}
                  </Box>
                ))}
              </Box>
            )}
          </Box>
          <pre>{redact(shown.body)}</pre>
        </Box>
      )}
    </Box>
  )
}

/**
 * The recap: one lifeline per actor, one numbered arrow per step with an
 * edge; a number opens its step. Without edges, the steps as a list.
 */
export function RouteView({ walk, onGo }: { walk: Walkthrough; onGo: (id: string) => void }) {
  const { actors, messages } = sequenceOf(walk)
  if (actors.length < 2 || messages.length === 0) {
    return (
      <Box data-testid="walkthrough-route-list" component="ol" sx={{ m: 0, pl: 3, fontSize: 13, lineHeight: 1.9 }}>
        {walk.steps.map((s) => (
          <li key={s.id}>
            <Box
              component="a"
              href="#"
              onClick={(e: React.MouseEvent) => {
                e.preventDefault()
                onGo(s.id)
              }}
              sx={{ color: "primary.main" }}
            >
              {s.title}
            </Box>{" "}
            <Box
              component="span"
              sx={{ color: "text.secondary", fontFamily: s.file ? "var(--pg-font-mono)" : undefined, fontSize: 12 }}
            >
              {shortName(s)}
            </Box>
          </li>
        ))}
      </Box>
    )
  }
  const width = 600
  const gap = width / actors.length
  const x = (i: number) => gap / 2 + i * gap
  const rowH = 46
  const top = 70
  const height = top + messages.length * rowH + 20
  return (
    <Box data-testid="walkthrough-sequence" sx={{ "& text": { fontFamily: "system-ui, sans-serif" } }}>
      <svg
        viewBox={`0 0 ${width} ${height}`}
        width="100%"
        role="img"
        aria-label="The route as a sequence of calls between actors"
      >
        <defs>
          <marker
            id="wt-arrow"
            viewBox="0 0 10 10"
            refX="9"
            refY="5"
            markerWidth="7"
            markerHeight="7"
            orient="auto-start-reverse"
          >
            <path d="M0 0L10 5L0 10z" fill="var(--pg-text-secondary)" />
          </marker>
        </defs>
        {actors.map((a, i) => (
          <g key={a}>
            <rect
              x={x(i) - gap / 2 + 10}
              y={8}
              width={gap - 20}
              height={34}
              rx={6}
              fill="var(--pg-surface-sunken)"
              stroke="var(--pg-border)"
            />
            <text x={x(i)} y={30} textAnchor="middle" fontSize={13} fontWeight={600} fill="var(--pg-text)">
              {a}
            </text>
            <line x1={x(i)} y1={42} x2={x(i)} y2={height - 6} stroke="var(--pg-border-strong)" strokeDasharray="3 4" />
          </g>
        ))}
        {messages.map((m, k) => {
          const y = top + k * rowH
          const self = m.from === m.to
          const dir = m.to >= m.from ? 1 : -1
          const x1 = x(m.from)
          const x2 = x(m.to)
          const cx = self ? x1 - 16 : x1 + dir * 18
          return (
            <g
              key={m.id}
              data-testid="walkthrough-sequence-step"
              role="button"
              tabIndex={0}
              onClick={() => onGo(m.id)}
              onKeyDown={(e) => (e.key === "Enter" || e.key === " ") && onGo(m.id)}
              style={{ cursor: "pointer" }}
            >
              {self ? (
                <path
                  d={`M${x1} ${y - 9} h34 v18 h-34`}
                  fill="none"
                  stroke="var(--pg-text-secondary)"
                  strokeWidth={1.4}
                  markerEnd="url(#wt-arrow)"
                />
              ) : (
                <line
                  x1={x1 + dir * 30}
                  y1={y}
                  x2={x2 - dir * 6}
                  y2={y}
                  stroke="var(--pg-text-secondary)"
                  strokeWidth={1.4}
                  markerEnd="url(#wt-arrow)"
                />
              )}
              <text
                x={self ? x1 + 42 : (x1 + x2) / 2}
                y={self ? y + 4 : y - 7}
                textAnchor={self ? "start" : "middle"}
                fontSize={11.5}
                fill="var(--pg-text-secondary)"
              >
                {m.label}
              </text>
              <circle cx={cx} cy={y} r={9.5} fill="var(--pg-surface)" stroke="var(--pg-primary)" strokeWidth={1.5} />
              <text x={cx} y={y + 3.8} textAnchor="middle" fontSize={10.5} fontWeight={700} fill="var(--pg-primary)">
                {m.n}
              </text>
            </g>
          )
        })}
      </svg>
    </Box>
  )
}
