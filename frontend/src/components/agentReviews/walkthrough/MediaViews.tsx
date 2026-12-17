import Box from "@mui/material/Box"
import Typography from "@mui/material/Typography"
import { useTheme } from "@mui/material/styles"
import type { WalkthroughStep } from "../../../engine"
import { htmlDocument, PAGE_SANDBOX } from "./mediaModel"

// v0.23.1, owner: "can we also enable agents to embed HTML or images in the
// walkthrough?" A picture the agent chose, or a static page it wrote. The
// page runs in an iframe sandbox with no permissions (no scripts, no forms,
// no navigation, an opaque origin) under its own CSP with no network, so it
// can draw but cannot reach the app, the engine or the internet.
// v0.25.0: the sandbox allows the page's own scripts (a canvas, an animation)
// and nothing more: still an opaque origin, still no network. With an engine
// the frame loads the page from its page route (`src`).

function Caption({ text }: { text: string | null | undefined }) {
  if (!text) return null
  return <Typography sx={{ fontSize: 12.5, color: "text.secondary", mt: 0.75, textAlign: "center" }}>{text}</Typography>
}

/** A step's picture, fitted to the space it has; `src` is an object URL (null while it loads). */
export function ImageView({ step, src, fill }: { step: WalkthroughStep; src: string | null; fill?: boolean }) {
  const image = step.image
  if (!image) return null
  return (
    <Box
      data-testid="walkthrough-image"
      sx={{ display: "flex", flexDirection: "column", alignItems: "center", ...(fill ? { height: "100%" } : {}) }}
    >
      <Box
        sx={{
          flex: fill ? 1 : undefined,
          minHeight: 0,
          width: "100%",
          display: "grid",
          placeItems: "center",
          borderRadius: 1,
          border: 1,
          borderColor: "divider",
          bgcolor: "var(--pg-surface)",
          p: 1,
        }}
      >
        {src ? (
          <Box
            component="img"
            src={src}
            alt={image.alt}
            title={image.alt}
            sx={{ display: "block", maxWidth: "100%", maxHeight: fill ? "100%" : 520, objectFit: "contain" }}
          />
        ) : (
          <Typography sx={{ fontSize: 12.5, color: "text.secondary", py: 4 }}>{image.alt}</Typography>
        )}
      </Box>
      <Caption text={image.caption ?? (image.file ? image.file : null)} />
    </Box>
  )
}

/** A step's page: on the stage it fills it, in the notebook it takes the agent's height. */
export function HtmlView({ step, src, fill }: { step: WalkthroughStep; src?: string | null; fill?: boolean }) {
  const mode = useTheme().palette.mode
  const html = step.html
  if (!html) return null
  return (
    <Box
      data-testid="walkthrough-html"
      sx={{ display: "flex", flexDirection: "column", ...(fill ? { height: "100%" } : {}) }}
    >
      <Box
        component="iframe"
        title={html.caption ?? step.title}
        sandbox={PAGE_SANDBOX}
        referrerPolicy="no-referrer"
        {...(src ? { src } : { srcDoc: htmlDocument(html.html, mode) })}
        sx={{
          width: "100%",
          height: fill ? undefined : (html.height ?? 420),
          flex: fill ? 1 : undefined,
          minHeight: 0,
          border: 1,
          borderColor: "divider",
          borderRadius: 1,
          bgcolor: "var(--pg-surface)",
          colorScheme: mode,
        }}
      />
      <Caption text={html.caption} />
    </Box>
  )
}
