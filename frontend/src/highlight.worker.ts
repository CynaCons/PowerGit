import { highlightToHtmlHere, tokenizeLinesHere } from "./highlight"

// v0.24.0: Shiki runs here, off the main thread. A 900-line file took
// 100–300 ms of the main thread per tokenize, so opening a walkthrough, an
// agent review, a diff or a file stalled scrolling and clicks while it
// coloured. The main thread keeps the cache and falls back to doing the work
// itself if this worker cannot start, dies or stops answering (highlight.ts).

type Job =
  | { id: number; kind: "tokens"; code: string; lang: string; mode: "light" | "dark" }
  | { id: number; kind: "html"; code: string; lang: string }

self.onmessage = (e: MessageEvent<Job>) => {
  const job = e.data
  const work =
    job.kind === "html" ? highlightToHtmlHere(job.code, job.lang) : tokenizeLinesHere(job.code, job.lang, job.mode)
  work.then(
    (answer) => self.postMessage({ id: job.id, answer }),
    () => self.postMessage({ id: job.id, answer: null }),
  )
}
