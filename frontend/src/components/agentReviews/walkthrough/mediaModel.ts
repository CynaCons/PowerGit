// v0.23.1: the document an HTML step's iframe shows. The agent's page gets a
// CSP with no network (belt to the iframe sandbox's braces), the app's text
// colour and font, and the theme's colour scheme so a page without its own
// background reads in dark mode too.
//
// v0.25.0, owner: "Any sort of HTML canvas would be good too." The page may
// run its own inline scripts. With an engine, the frame loads the page from
// the engine's page route (WalkthroughPages.cs builds the same document there,
// because the app's CSP would block an inline script in a srcdoc frame); this
// copy is the fallback for a page without a key.

const CSP =
  "default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval'; style-src 'unsafe-inline'; " +
  "img-src data: blob:; font-src data:; media-src data: blob:; worker-src blob:; form-action 'none'; base-uri 'none'"

/** v0.25.0: the frame's permissions: its own scripts, an opaque origin, nothing else. */
export const PAGE_SANDBOX = "allow-scripts"

/** v0.25.0: where the frame loads an HTML step's page from (null: no key, use srcdoc). */
export function pageUrl(
  base: string,
  repoPath: string,
  session: string,
  step: { id: string; html?: { key?: string | null } | null },
  mode: "light" | "dark",
): string | null {
  const key = step.html?.key
  if (!key) return null
  return `${base}${repoPath}/walkthroughs/${encodeURIComponent(session)}/pages/${encodeURIComponent(step.id)}?key=${key}&mode=${mode}`
}

/** v0.25.0: the media map carries each page's URL beside the pictures, under this key. */
export const pageSlot = (stepId: string) => `page:${stepId}`

export function htmlDocument(html: string, mode: "light" | "dark"): string {
  const ink = mode === "dark" ? "#e6e8eb" : "#1d2125"
  return [
    "<!doctype html>",
    '<html><head><meta charset="utf-8">',
    `<meta http-equiv="Content-Security-Policy" content="${CSP}">`,
    `<meta name="color-scheme" content="${mode}">`,
    `<style>:root{color-scheme:${mode}}html,body{margin:0;background:transparent}body{padding:12px 14px;color:${ink};font:14px/1.5 system-ui,"Segoe UI",Ubuntu,sans-serif}table{border-collapse:collapse}td,th{border:1px solid rgba(127,127,127,.35);padding:4px 8px;text-align:left}img,svg,canvas{max-width:100%}</style>`,
    "</head><body>",
    html,
    "</body></html>",
  ].join("")
}
