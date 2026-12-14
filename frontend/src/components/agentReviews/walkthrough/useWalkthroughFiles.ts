import { useTheme } from "@mui/material/styles"
import { useEffect, useState } from "react"
import type { EngineClient, Walkthrough, WalkthroughFile } from "../../../engine"
import { walkthroughFiles } from "../../../engine/agentReviews"
import { languageForPath, tokenizeLines, type Token } from "../../../highlight"

// v0.23.0: the files a walkthrough's code steps show, as read at its pinned
// commit, and their syntax colours (each file tokenized whole so multi-line
// constructs keep their state). Read again when a step names a new file.

export type WalkFiles = { files: Map<string, WalkthroughFile>; tokens: Map<string, Token[][]>; loaded: boolean }

export function useWalkthroughFiles(engine: EngineClient, id: string, walk: Walkthrough): WalkFiles {
  const mode = useTheme().palette.mode
  const paths = [...new Set(walk.steps.filter((s) => s.kind === "code" && s.file).map((s) => s.file!))]
    .sort()
    .join("\n")
  const key = `${walk.at}|${walk.atGone ? 1 : 0}|${paths}`
  const [files, setFiles] = useState<{ key: string; map: Map<string, WalkthroughFile> }>({ key: "", map: new Map() })
  const [tokens, setTokens] = useState<Map<string, Token[][]>>(new Map())

  useEffect(() => {
    if (walk.atGone || paths === "") {
      setFiles({ key, map: new Map() })
      return
    }
    const ctrl = new AbortController()
    walkthroughFiles(engine, id, ctrl.signal)
      .then((r) => setFiles({ key, map: new Map(r.files.map((f) => [f.path, f])) }))
      .catch(() => {
        if (!ctrl.signal.aborted) setFiles({ key, map: new Map() })
      })
    return () => ctrl.abort()
  }, [engine, id, key, paths, walk.atGone])

  useEffect(() => {
    let cancelled = false
    const next = new Map<string, Token[][]>()
    const work = [...files.map.values()].map(async (f) => {
      const lines = await tokenizeLines(
        f.text,
        languageForPath(f.path, f.start === 1 ? f.text.split("\n", 1)[0] : undefined),
        mode,
      )
      if (lines) next.set(f.path, lines)
    })
    void Promise.all(work).then(() => {
      if (!cancelled) setTokens(next)
    })
    return () => {
      cancelled = true
    }
  }, [files, mode])

  return { files: files.map, tokens, loaded: files.key === key }
}
