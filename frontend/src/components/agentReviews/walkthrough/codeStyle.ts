// v0.23.0: the walkthrough code's line height and its callout bubbles.

export const LINE_PX = 20

export const bubbleSx = {
  width: 16,
  height: 16,
  borderRadius: "50%",
  bgcolor: "var(--pg-agent)",
  color: "var(--pg-surface)",
  fontSize: 9.5,
  fontWeight: 700,
  lineHeight: "16px",
  textAlign: "center",
  fontFamily: "system-ui, sans-serif",
  flexShrink: 0,
  display: "inline-block",
} as const
