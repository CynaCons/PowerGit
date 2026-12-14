import { createContext } from "react"

/** v0.23.0: a handler for in-app links in Markdown (`#…`, a walkthrough's
 *  step links); without one such a link is plain text like any other
 *  non-http link. */
export const MarkdownLinks = createContext<((href: string) => void) | null>(null)
