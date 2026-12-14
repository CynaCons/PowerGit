import { useEffect, useState } from "react"
import type { EngineClient, Walkthrough } from "../../../engine"
import { walkthroughAsset } from "../../../engine/agentReviews"

// v0.23.1: the walkthrough's pictures as object URLs, fetched once each with
// the engine's token and released when the walkthrough closes.

export function useWalkthroughAssets(engine: EngineClient, id: string, walk: Walkthrough): Map<string, string> {
  const names = [...new Set(walk.steps.map((s) => s.image?.asset).filter((n): n is string => !!n))].sort().join("\n")
  const [urls, setUrls] = useState<Map<string, string>>(new Map())
  useEffect(() => {
    if (names === "") return
    const ctrl = new AbortController()
    const made: string[] = []
    void Promise.all(
      names.split("\n").map(async (name) => {
        try {
          const url = URL.createObjectURL(await walkthroughAsset(engine, id, name, ctrl.signal))
          made.push(url)
          if (ctrl.signal.aborted) URL.revokeObjectURL(url)
          return [name, url] as const
        } catch {
          return null
        }
      }),
    ).then((pairs) => {
      if (!ctrl.signal.aborted) setUrls(new Map(pairs.filter((p): p is readonly [string, string] => p !== null)))
    })
    return () => {
      ctrl.abort()
      made.forEach((u) => URL.revokeObjectURL(u))
    }
  }, [engine, id, names])
  return urls
}
