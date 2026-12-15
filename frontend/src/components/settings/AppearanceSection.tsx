import Box from "@mui/material/Box"
import Button from "@mui/material/Button"
import Typography from "@mui/material/Typography"
import { setThemePreference, useThemePreference, type ThemePreference } from "../../theme/appearance"
import { setAuthorDiscs, useAuthorDiscs } from "../../theme/authorDiscs"
import { setGridDates, useGridDates, type GridDates } from "../../theme/gridDates"
import { setBarLayout, useBarLayout, type BarLayout } from "../../theme/barLayout"
import { ZOOM_DEFAULT, setZoom, stepZoom, useZoom, zoomPercent } from "../../theme/zoom"
import { SettingCheck, SettingSelect } from "./controls"
import { SettingRow } from "./SettingRow"
import { SettingsSection } from "./SettingsSection"
import { isShown, type SettingId } from "./settingsCatalog"

// Appearance (v0.18.0): theme, command placement and zoom read their
// stores and write them on change — what used to be a draft until Save
// (v0.13.18) now applies as it is made, and the row's Reset is the way
// back.

// The zoom stepper's − / + are IconButton-sized (28 × 28), not text-wide.
const STEP_SX = { minWidth: 28, width: 28, height: 28, p: 0 } as const

export function AppearanceSection({ visible }: { visible: Set<SettingId> | null }) {
  const theme = useThemePreference()
  const bar = useBarLayout()
  const zoom = useZoom()
  const discs = useAuthorDiscs()
  const dates = useGridDates()
  return (
    <SettingsSection id="appearance" visible={visible}>
      <SettingRow
        id="appearance.theme"
        hidden={!isShown(visible, "appearance.theme")}
        changed={theme !== "system"}
        onReset={() => setThemePreference("system")}
      >
        <SettingSelect
          value={theme}
          onChange={(v) => setThemePreference(v as ThemePreference)}
          label="Appearance"
          testid="settings-appearance"
        >
          <option value="system">System</option>
          <option value="light">Light</option>
          <option value="dark">Dark</option>
        </SettingSelect>
      </SettingRow>
      <SettingRow
        id="appearance.commandBar"
        hidden={!isShown(visible, "appearance.commandBar")}
        changed={bar !== "rail"}
        onReset={() => setBarLayout("rail")}
      >
        <SettingSelect
          value={bar}
          onChange={(v) => setBarLayout(v as BarLayout)}
          label="Command bar"
          testid="settings-bar-layout"
        >
          <option value="rail">Left rail</option>
          <option value="top">Title bar</option>
        </SettingSelect>
      </SettingRow>
      <SettingRow
        id="appearance.zoom"
        hidden={!isShown(visible, "appearance.zoom")}
        changed={zoom !== ZOOM_DEFAULT}
        onReset={() => setZoom(ZOOM_DEFAULT)}
      >
        {/* v0.18.2: the stepper as in the prototype — 28 px square − / +
            with the percentage between, Reset as a text button. */}
        <Box sx={{ display: "flex", alignItems: "center", gap: 0.5 }}>
          <Button
            size="small"
            variant="outlined"
            onClick={() => setZoom(stepZoom(zoom, -1))}
            aria-label="Zoom out"
            sx={STEP_SX}
          >
            −
          </Button>
          <Typography sx={{ minWidth: 44, textAlign: "center", fontVariantNumeric: "tabular-nums" }}>
            {zoomPercent(zoom)}
          </Typography>
          <Button
            size="small"
            variant="outlined"
            onClick={() => setZoom(stepZoom(zoom, 1))}
            aria-label="Zoom in"
            sx={STEP_SX}
          >
            +
          </Button>
          <Button
            variant="text"
            size="small"
            onClick={() => setZoom(ZOOM_DEFAULT)}
            aria-label="Reset zoom"
            sx={{ ml: 0.5 }}
          >
            Reset
          </Button>
        </Box>
      </SettingRow>
      {/* v0.18.1: off is the pre-disc look; the pill's Mark then only bolds the name. */}
      <SettingRow
        id="appearance.authorDiscs"
        hidden={!isShown(visible, "appearance.authorDiscs")}
        changed={!discs}
        onReset={() => setAuthorDiscs(true)}
      >
        <SettingCheck label="Show" checked={discs} testid="settings-author-discs" onChange={setAuthorDiscs} />
      </SettingRow>
      <SettingRow
        id="appearance.gridDates"
        hidden={!isShown(visible, "appearance.gridDates")}
        changed={dates !== "relative"}
        onReset={() => setGridDates("relative")}
      >
        <SettingSelect
          value={dates}
          onChange={(v) => setGridDates(v as GridDates)}
          label="Dates in the history"
          testid="settings-grid-dates"
        >
          <option value="relative">How long ago</option>
          <option value="exact">Exact time</option>
        </SettingSelect>
      </SettingRow>
    </SettingsSection>
  )
}
