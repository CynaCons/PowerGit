import Box from "@mui/material/Box"
import { useMemo } from "react"
import type { DiffDto, WalkthroughStep } from "../../../engine"
import { DiffView } from "../../DiffView"
import { Chip } from "../reviewChips"

// v0.25.0, owner: "In powergit for walkthrough we should also support normal
// diff views on the right side." A diff step shows git's own diff of one file
// between two commits (PowerGit ran it, the agent only named the range), in
// the same diff view as the Diff tab: hunk bands, line numbers, syntax colour.

const short = (sha: string | null) => (sha ? sha.slice(0, 7) : "root")

/** The range and the size of the change, for the stage's header and the notebook's. */
export function DiffChips({ step }: { step: WalkthroughStep }) {
  const d = step.diff
  if (!d) return null
  return (
    <>
      <Chip tone="muted" testid="walkthrough-diff-range">
        {short(d.from)} → {short(d.to)}
      </Chip>
      <Box component="span" sx={{ fontSize: 12, fontVariantNumeric: "tabular-nums", whiteSpace: "nowrap" }}>
        <Box component="span" sx={{ color: "var(--pg-diff-added)" }}>
          +{d.added}
        </Box>{" "}
        <Box component="span" sx={{ color: "var(--pg-diff-removed)" }}>
          −{d.removed}
        </Box>
      </Box>
    </>
  )
}

/** The diff itself: it fills the stage, or takes its own height in the notebook. */
export function DiffStepView({ step, fill }: { step: WalkthroughStep; fill?: boolean }) {
  const d = step.diff
  const dto = useMemo<DiffDto | null>(
    () =>
      d
        ? {
            path: d.file,
            text: d.text,
            binary: false,
            sizeBytes: d.text.length,
            truncated: false,
            truncatedReason: null,
          }
        : null,
    [d],
  )
  if (!dto) return null
  return (
    <Box
      data-testid="walkthrough-diff"
      sx={{
        display: "flex",
        flexDirection: "column",
        minHeight: 0,
        minWidth: 0,
        bgcolor: "var(--pg-code-bg)",
        ...(fill ? { position: "absolute", inset: 0 } : { maxHeight: 460 }),
      }}
    >
      <DiffView diff={dto} />
    </Box>
  )
}
