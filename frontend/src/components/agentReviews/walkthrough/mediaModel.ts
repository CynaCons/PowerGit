// v0.23.1: the document an HTML step's iframe shows. The agent's page gets a
// CSP with no network and no scripts (belt to the iframe sandbox's braces),
// the app's text colour and font, and the theme's colour scheme so a page
// without its own background reads in dark mode too.

const CSP = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:"

export function htmlDocument(html: string, mode: "light" | "dark"): string {
  const ink = mode === "dark" ? "#e6e8eb" : "#1d2125"
  return [
    "<!doctype html>",
    '<html><head><meta charset="utf-8">',
    `<meta http-equiv="Content-Security-Policy" content="${CSP}">`,
    `<meta name="color-scheme" content="${mode}">`,
    `<style>:root{color-scheme:${mode}}html,body{margin:0;background:transparent}body{padding:12px 14px;color:${ink};font:14px/1.5 system-ui,"Segoe UI",Ubuntu,sans-serif}table{border-collapse:collapse}td,th{border:1px solid rgba(127,127,127,.35);padding:4px 8px;text-align:left}img,svg{max-width:100%}</style>`,
    "</head><body>",
    html,
    "</body></html>",
  ].join("")
}
