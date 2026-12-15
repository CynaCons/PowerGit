import { tokenizeLinesHere } from "./highlight"

// v0.24.0: Shiki's tokenizing runs here, off the main thread. A 900-line file
// took 100–300 ms of the main thread per tokenize, so opening a walkthrough,
// an agent review or a diff stalled scrolling and clicks while it coloured.
// The main thread keeps the cache and falls back to tokenizing itself if
// this worker cannot start or dies (highlight.ts tokenizeLines).

type Request = { id: number; code: string; lang: string; mode: "light" | "dark" }

self.onmessage = (e: MessageEvent<Request>) => {
  const { id, code, lang, mode } = e.data
  tokenizeLinesHere(code, lang, mode).then(
    (tokens) => self.postMessage({ id, tokens }),
    () => self.postMessage({ id, tokens: null }),
  )
}
