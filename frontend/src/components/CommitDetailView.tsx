import Box from "@mui/material/Box"
import Typography from "@mui/material/Typography"
import ContentCopyIcon from "@mui/icons-material/ContentCopy"
import { useMemo, useState } from "react"
import type { CommitDetail } from "../engine"
import { exactTime, splitTrailers, timeAgo } from "../format"
import { authorIdentity } from "../graph/authorIdentity"
import { useAuthorDiscs } from "../theme/authorDiscs"
import { copyToClipboard } from "./clipboard"
import { EmptyState, ErrorState, LoadingState } from "./AsyncState"
import type { Loadable } from "./loadable"
import { RefChips, type RefMenuKind } from "./RefChips"

type RefProps = {
  /** Tag and remote names from the ref tree, as the grid gets them (v0.18.3). */
  tagNames?: string[]
  remoteNames?: string[]
  /** The checked-out branch: its chip comes first after HEAD. */
  currentBranch?: string | null
  /** A chip clicked: select that ref's tip in the grid. */
  onSelectRef?: (name: string, kind: RefMenuKind) => void
  /** A chip right-clicked: the ref menu the grid's chips open. */
  onRefContextMenu?: (e: React.MouseEvent, name: string, kind: RefMenuKind, sha: string) => void
}

type Props = RefProps & { detail: CommitDetail }

/** The Commit tab: the load states around CommitDetailView (moved out of
 *  BottomPanel.tsx in v0.18.3 for the lint size limit). */
export function CommitInfo({
  detail,
  hasCurrent,
  onRetry,
  busy,
  ...refProps
}: RefProps & { detail: Loadable<CommitDetail>; hasCurrent: boolean; onRetry: () => void; busy: boolean }) {
  return (
    <Box data-testid="commit-info" sx={{ flex: 1, overflow: "auto", p: detail.kind === "ready" ? 2 : 0 }}>
      {detail.kind === "error" && <ErrorState message={detail.message} onRetry={onRetry} testid="commit-error" />}
      {detail.kind === "loading" && busy && <LoadingState label="Loading commit…" testid="commit-loading" />}
      {detail.kind === "idle" && (
        <EmptyState text={hasCurrent ? "Loading commit…" : "Select a revision"} testid="commit-empty" />
      )}
      {detail.kind === "ready" && <CommitDetailView detail={detail.value} {...refProps} />}
    </Box>
  )
}

// The Commit tab's body (split out of BottomPanel.tsx for the lint size limit).
// v0.18.3, owner: "When I click on a commit and view the Commit summary in
// the bottom panel, I should see the active branches / tags on this commit,
// with the icon to differentiate the local and remote." The Refs row
// (prototype branch-visibility.html tab 2 variant A) shows every ref of
// the commit as the grid's chips one size up, nothing folded; absent when
// the commit carries none. Pending rows never reach this view.
export function CommitDetailView({
  detail,
  tagNames,
  remoteNames,
  currentBranch,
  onSelectRef,
  onRefContextMenu,
}: Props) {
  const tagSet = useMemo(() => new Set(tagNames ?? []), [tagNames])
  const { text, trailers } = useMemo(() => splitTrailers(detail.body ?? ""), [detail.body])
  const who = authorIdentity(detail.author)
  const discs = useAuthorDiscs()
  // GitHub and the like commit merged pull requests: worth a line only when
  // someone other than the author made the commit, or much later.
  const committedApart =
    detail.committer !== detail.author ||
    Math.abs(new Date(detail.commitDate).getTime() - new Date(detail.authorDate).getTime()) > 3_600_000
  return (
    <Box className="commit-head" data-testid="commit-head">
      <Typography component="h2" className="commit-subject">
        {detail.subject}
      </Typography>
      <Box className="commit-byline">
        {discs && (
          <span className="author-disc commit-disc" data-palette={who.palette} aria-hidden>
            {who.initials}
          </span>
        )}
        <span className="commit-author" title={`${detail.author} <${detail.authorEmail}>`}>
          {detail.author}
        </span>
        <span className="commit-when" title={`authored ${exactTime(detail.authorDate)}`} data-testid="commit-when">
          authored {timeAgo(detail.authorDate)}
        </span>
        {committedApart && (
          <span
            className="commit-when"
            title={`${detail.committer} <${detail.committerEmail}>, ${exactTime(detail.commitDate)}`}
            data-testid="commit-committer"
          >
            · committed by {detail.committer} {timeAgo(detail.commitDate)}
          </span>
        )}
        <Box sx={{ flex: 1 }} />
        <CopySha sha={detail.id} />
      </Box>
      {text ? <Typography className="commit-body">{text}</Typography> : null}
      {trailers.length > 0 && (
        <Box className="commit-trailers" data-testid="commit-trailers">
          {trailers.map((t, i) => (
            <span key={i} className="commit-trailer" title={`${t.key}: ${t.value}`}>
              <span className="commit-trailer-key">{t.key}</span>
              {/^https?:\/\//.test(t.value) ? (
                <a href={t.value} target="_blank" rel="noreferrer">
                  {t.value.replace(/^https?:\/\//, "")}
                </a>
              ) : (
                <span>{t.value.replace(/\s*<[^>]*>$/, "")}</span>
              )}
            </span>
          ))}
        </Box>
      )}
      {detail.refs.length > 0 && (
        <Box className="commit-refs" data-testid="commit-refs">
          <Typography variant="caption" color="text.secondary" component="span" className="commit-refs-label">
            Refs
          </Typography>
          <RefChips
            refs={detail.refs}
            tagSet={tagSet}
            remoteNames={remoteNames}
            current={currentBranch}
            big
            onRefClick={onSelectRef}
            onRefContextMenu={
              onRefContextMenu ? (e, name, kind) => onRefContextMenu(e, name, kind, detail.id) : undefined
            }
          />
        </Box>
      )}
      {detail.parents.length > 0 && (
        <Box className="commit-parents" data-testid="commit-parents">
          <span className="commit-refs-label">{detail.parents.length > 1 ? "Parents" : "Parent"}</span>
          {detail.parents.map((p) => (
            <button
              key={p}
              type="button"
              className="commit-sha-chip"
              title={`Go to ${p}`}
              onClick={() => onSelectRef?.(p, "local")}
            >
              {p.slice(0, 7)}
            </button>
          ))}
        </Box>
      )}
    </Box>
  )
}

/** v0.24.0: the full SHA, shortened, that copies itself. */
function CopySha({ sha }: { sha: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <button
      type="button"
      className="commit-sha-chip"
      data-testid="commit-sha"
      title={`${sha} (click to copy)`}
      onClick={() => {
        void copyToClipboard(sha).then(() => {
          setCopied(true)
          window.setTimeout(() => setCopied(false), 1400)
        })
      }}
    >
      {copied ? "copied" : sha.slice(0, 10)}
      <ContentCopyIcon sx={{ fontSize: 12, ml: 0.5, opacity: 0.7 }} />
    </button>
  )
}
