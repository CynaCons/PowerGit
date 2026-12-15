// Compiled everywhere (std only) so Windows/macOS builds type-check and
// unit-test it; only the call in setup() is Linux-only.
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
mod desktop_integration;
mod crash_hooks;
mod snapshot;
mod tinyhttp;
mod logwriter;
pub mod mcp_shim;
mod watchdog;
mod probe;
mod recovery;

use std::ffi::OsString;
use std::fs::{self, File, OpenOptions};
use std::net::TcpListener;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use tauri::{AppHandle, Emitter, Manager, RunEvent};
use tauri_plugin_shell::process::{CommandChild, CommandEvent};
use tauri_plugin_shell::ShellExt;

const ENGINE_HOST: &str = "127.0.0.1";
const ENGINE_DEFAULT_PORT: u16 = 7733;
/// Env var the sidecar reads its shared secret from (see EngineAuth.cs).
const ENGINE_TOKEN_ENV: &str = "POWERGIT_ENGINE_TOKEN";
/// v0.13.11 supervision: at most this many automatic restarts per window,
/// so a sidecar that dies on startup does not spin forever.
const MAX_RESTARTS_PER_WINDOW: u32 = 1;
const RESTART_WINDOW: Duration = Duration::from_secs(60);
const RESTART_BACKOFF: Duration = Duration::from_secs(2);

/// What the frontend needs to talk to the sidecar: where it listens and the
/// per-launch bearer token every request must carry. Both are decided
/// synchronously in `setup`, before the webview can run any frontend code,
/// so the `engine_config` command never races the port decision (see
/// docs/agents/memories/engine-port.md and engine-token.md).
struct EngineState {
    base_url: String,
    port: u16,
    token: String,
    /// Canonical repository path supplied to the packaged executable
    /// (v0.18.19); consumed only during the frontend's starting phase.
    open_path: Option<String>,
    child: Mutex<Option<CommandChild>>,
    /// Timestamped sidecar stderr + exit status, kept on disk for the
    /// recovery panel (v0.13.11). None when the log dir is unavailable.
    log_path: Option<PathBuf>,
    /// Both log files, owned by a writer thread (v0.15.4): logging must never
    /// block its caller, because one caller is the main loop.
    logger: logwriter::Logger,
    /// Restart bookkeeping: (count in the current window, window start).
    restarts: Mutex<(u32, Instant)>,
    /// Set on ExitRequested so a Terminated event during shutdown is not
    /// mistaken for a crash.
    exiting: Mutex<bool>,
    /// v0.14.1 diagnostics: the webview's own log beside engine.log, the
    /// last heartbeat the page sent (None until the first), the last frame
    /// the page painted as reported by that heartbeat (None while the
    /// window is hidden; v0.14.2), the watchdog's memory, the platform's
    /// crash report if any (consumed by the watchdog), and when this shell
    /// started.
    last_beat: Mutex<Option<Instant>>,
    last_paint: Mutex<Option<Instant>>,
    watchdog: Mutex<watchdog::Status>,
    crashed: Mutex<Option<String>>,
    /// Recent snapshot-button presses (v0.15.0): two within PRESS_WINDOW
    /// mean the user cannot see the page's answer.
    presses: Mutex<Vec<Instant>>,
    started: Instant,
    /// v0.24.0: when the sidecar was last spawned; the health monitor leaves
    /// a fresh engine its start-up time before it judges it.
    spawned: Mutex<Instant>,
    /// v0.24.0: health checks the running sidecar failed in a row.
    health_misses: Mutex<u32>,
    /// v0.15.6: the paint / main-loop liveness probe (probe.rs), shared
    /// with the GTK signal handlers and the liveness thread.
    probe: Arc<probe::Probe>,
}

/// Presses of the snapshot button closer together than this count as one
/// "the display is dead" signal.
const PRESS_WINDOW: Duration = Duration::from_secs(15);

#[derive(Clone, serde::Serialize, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
struct Incident {
    at: String,
    snapshot: String,
    /// "script", "paint", "crash", "forced", "presentation" or "loop"
    /// (watchdog::Stall); absent in v0.14.1 files.
    #[serde(default)]
    kind: String,
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct EngineConfig {
    base_url: String,
    token: String,
    open_path: Option<String>,
}

#[derive(Clone, serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct EngineExited {
    status: String,
    restarting: bool,
}

#[derive(Clone, serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct EngineRestarted {
    base_url: String,
}

/// Tauri command: `frontend/src/engine/bootstrap.ts` calls this once at startup.
#[tauri::command]
fn engine_config(state: tauri::State<EngineState>) -> EngineConfig {
    EngineConfig {
        base_url: state.base_url.clone(),
        token: state.token.clone(),
        open_path: state.open_path.clone(),
    }
}

/// First non-flag launch argument, with desktop-entry file URLs converted to
/// a local path (v0.18.19). Existence is checked separately in setup.
fn parse_open_path(args: impl IntoIterator<Item = OsString>) -> Option<PathBuf> {
    let arg = args
        .into_iter()
        .find(|arg| !arg.to_string_lossy().starts_with('-'))?;
    let Some(encoded) = arg.to_str().and_then(|text| text.strip_prefix("file://")) else {
        return Some(PathBuf::from(arg));
    };
    let decoded = percent_decode(encoded)?;
    #[cfg(target_os = "windows")]
    let decoded = decoded
        .strip_prefix('/')
        .filter(|path| path.as_bytes().get(1) == Some(&b':'))
        .unwrap_or(&decoded)
        .to_owned();
    Some(PathBuf::from(decoded))
}

fn percent_decode(value: &str) -> Option<String> {
    let bytes = value.as_bytes();
    let mut decoded = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' {
            let hex = bytes.get(i + 1..i + 3)?;
            let digits = std::str::from_utf8(hex).ok()?;
            decoded.push(u8::from_str_radix(digits, 16).ok()?);
            i += 3;
        } else {
            decoded.push(bytes[i]);
            i += 1;
        }
    }
    String::from_utf8(decoded).ok()
}

/// Tauri command: where the sidecar log lives (shown by the recovery panel).
/// "Terminal here" on the start pane (v0.20.3): a terminal opened in the
/// repository's directory. Windows tries Windows Terminal first and falls
/// back to cmd, which is always there; Linux walks the emulators Debian and
/// Fedora ship, since there is no portable "open a terminal" call; macOS has
/// `open -a Terminal`. The first one that spawns wins, and the caller gets
/// the reason when none does — this is a button, so a silent nothing is the
/// one outcome to avoid.
#[tauri::command]
fn open_terminal(app: AppHandle, path: String) -> Result<(), String> {
    let dir = PathBuf::from(&path);
    if !dir.is_dir() {
        return Err(format!("{path} is not a directory"));
    }
    let attempts = terminal_commands(&dir);
    let mut last: Option<String> = None;
    for (program, args) in &attempts {
        match std::process::Command::new(program)
            .args(args)
            .current_dir(&dir)
            .spawn()
        {
            Ok(_) => {
                log_line(
                    &app.state::<EngineState>(),
                    &format!("terminal opened with {program} in {path}"),
                );
                return Ok(());
            }
            Err(e) => last = Some(format!("{program}: {e}")),
        }
    }
    Err(last.unwrap_or_else(|| "no terminal found".into()))
}

/// The candidates for `open_terminal`, in the order they are tried. Split out
/// so the order is a unit test rather than a guess.
fn terminal_commands(dir: &std::path::Path) -> Vec<(&'static str, Vec<String>)> {
    let d = dir.to_string_lossy().into_owned();
    if cfg!(target_os = "windows") {
        vec![
            ("wt.exe", vec!["-d".into(), d.clone()]),
            ("cmd.exe", vec!["/c".into(), "start".into(), "".into(), "cmd.exe".into()]),
        ]
    } else if cfg!(target_os = "macos") {
        vec![("open", vec!["-a".into(), "Terminal".into(), d])]
    } else {
        vec![
            ("x-terminal-emulator", vec![]),
            ("gnome-terminal", vec![]),
            ("konsole", vec![]),
            ("xfce4-terminal", vec![]),
            ("xterm", vec![]),
        ]
    }
}

#[tauri::command]
fn engine_log_path(state: tauri::State<EngineState>) -> Option<String> {
    state
        .log_path
        .as_ref()
        .map(|p| p.to_string_lossy().into_owned())
}

/// Open the inspector for the requesting window, including release builds.
///
/// v0.15.3 (owner, Ubuntu AppImage: "the fix in 0.15.2 to show the debugger
/// panel did not work"): this returned `()`, so a WebKitGTK inspector that
/// declines to appear reported nothing and the button looked dead. It now
/// answers, and the attempt is logged either way — `engine.log` shows the
/// press even when no window opens, which is itself the diagnosis.
#[tauri::command]
fn open_devtools(app: AppHandle, window: tauri::WebviewWindow) -> Result<(), String> {
    log_line(&app.state::<EngineState>(), "developer tools requested");
    window.open_devtools();
    // `open_devtools` returns nothing, so whether it worked has to be asked
    // afterwards — and asked *late*. The WebKitGTK inspector attaches
    // asynchronously, so reading `is_devtools_open` on this line would report
    // a failure on machines where it is merely still opening. The verdict
    // goes to engine.log rather than back to the caller for the same reason:
    // a wrong error message is worse than the silence it replaces.
    let handle = app.clone();
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(1500));
        let open = window.is_devtools_open();
        log_line(
            &handle.state::<EngineState>(),
            &format!("developer tools open={open}"),
        );
    });
    Ok(())
}

#[tauri::command]
fn app_location() -> Result<String, String> {
    #[cfg(target_os = "linux")]
    if let Some(path) = std::env::var_os("APPIMAGE").filter(|p| !p.is_empty()) {
        return Ok(PathBuf::from(path).to_string_lossy().into_owned());
    }
    std::env::current_exe()
        .map(|p| p.to_string_lossy().into_owned())
        .map_err(|e| e.to_string())
}

/// Tauri command: the page beats every 2 s and says how long ago it last
/// painted a frame (None while hidden). Silence, or beats without frames,
/// is what the watchdog (watchdog.rs) turns into an incident.
#[tauri::command]
fn heartbeat(state: tauri::State<EngineState>, frame_age_ms: Option<f64>) {
    let now = Instant::now();
    *state.last_beat.lock().expect("beat mutex poisoned") = Some(now);
    *state.last_paint.lock().expect("paint mutex poisoned") = frame_age_ms
        .filter(|ms| ms.is_finite() && *ms >= 0.0)
        .map(|ms| now - Duration::from_secs_f64(ms / 1000.0));
}

/// The platform said the web process died (crash_hooks.rs): remembered for
/// the watchdog's next tick, which reloads the webview at once.
fn note_crash(app: &AppHandle, what: String) {
    let state = app.state::<EngineState>();
    log_line(&state, &what);
    *state.crashed.lock().expect("crash mutex poisoned") = Some(what);
}

/// The WebKitGTK the shell links against (Linux); the platform's name elsewhere.
fn webkit_version() -> String {
    #[cfg(target_os = "linux")]
    {
        // SAFETY: plain version getters, no state.
        unsafe {
            format!(
                "webkitgtk {}.{}.{}",
                webkit2gtk::ffi::webkit_get_major_version(),
                webkit2gtk::ffi::webkit_get_minor_version(),
                webkit2gtk::ffi::webkit_get_micro_version()
            )
        }
    }
    #[cfg(windows)]
    {
        "webview2".into()
    }
    #[cfg(not(any(target_os = "linux", windows)))]
    {
        "wkwebview".into()
    }
}

/// How long ago the page painted, as far as the shell knows.
fn paint_age(state: &EngineState) -> Option<Duration> {
    state
        .last_paint
        .lock()
        .expect("paint mutex poisoned")
        .map(|p| p.elapsed())
}

/// engine.log from anywhere that only has the handle (probe.rs, recovery.rs).
pub(crate) fn log(app: &AppHandle, line: &str) {
    log_line(&app.state::<EngineState>(), line);
}

pub(crate) fn is_exiting(app: &AppHandle) -> bool {
    *app.state::<EngineState>().exiting.lock().expect("exiting flag poisoned")
}

/// (age of the last heartbeat, age of the last page frame).
pub(crate) fn heartbeat_ages(app: &AppHandle) -> (Option<Duration>, Option<Duration>) {
    let state = app.state::<EngineState>();
    let beat = state
        .last_beat
        .lock()
        .expect("beat mutex poisoned")
        .map(|b| b.elapsed());
    (beat, paint_age(&state))
}

/// The probe's one-line readout, for the log after a recovery step.
pub(crate) fn probe_readout(app: &AppHandle) -> String {
    let (beat, frame) = heartbeat_ages(app);
    app.state::<EngineState>().probe.readout(beat, frame)
}

/// The native "restart?" dialog: it is drawn by the OS, not the webview,
/// so it shows even when the page is a black rectangle.
fn ask_restart(app: &AppHandle, why: &str) {
    use tauri_plugin_dialog::{DialogExt, MessageDialogButtons, MessageDialogKind};
    let handle = app.clone();
    app.dialog()
        .message(format!(
            "PowerGit's window stopped updating ({why}) and reloading it did not help. \
             A diagnostic snapshot was saved next to the logs.\n\n\
             Restart PowerGit now? Your repository stays open."
        ))
        .title("PowerGit is not responding")
        .kind(MessageDialogKind::Warning)
        .buttons(MessageDialogButtons::OkCancelCustom(
            "Restart PowerGit".into(),
            "Keep waiting".into(),
        ))
        .show(move |restart| {
            if restart {
                let state = handle.state::<EngineState>();
                log_line(&state, "user chose to restart after the watchdog dialog");
                handle.restart();
            }
        });
}

/// The native "snapshot saved" note for a page that cannot paint its own
/// dialog (v0.14.2, owner: "can't use the Diagnostic snapshot button, it's
/// not responsive" — the button worked, the result never showed).
fn tell_snapshot_path(app: &AppHandle, path: &str) {
    use tauri_plugin_dialog::{DialogExt, MessageDialogKind};
    app.dialog()
        .message(format!("Diagnostic snapshot saved:\n{path}"))
        .title("PowerGit")
        .kind(MessageDialogKind::Info)
        .show(|_| {});
}

/// Tauri command: the page streams its diagnostics here so they exist on
/// disk when the page itself can no longer show them.
#[tauri::command]
fn log_frontend(state: tauri::State<EngineState>, lines: Vec<String>) {
    for line in lines {
        state.logger.write(logwriter::Target::Frontend, line);
    }
}

/// Tauri command: writes snapshot-<time>.zip in the log dir and returns its
/// path. `frontend` is the page's own dump (empty when the watchdog calls
/// without a responsive page).
#[tauri::command(async)]
fn diagnostic_snapshot(app: AppHandle, frontend: String) -> Result<String, String> {
    let path = write_snapshot(&app, frontend, "button")?;
    let state = app.state::<EngineState>();
    // The page asked, so its script runs; if it has not painted for a while
    // the in-page dialog will never show — say it natively instead.
    let stalled = paint_age(&state).is_some_and(|a| a >= watchdog::PAINT_THRESHOLD);
    // v0.15.0: the owner pressed the button four times in two seconds on a
    // frozen window whose frames the shell still saw as fine. A second
    // press inside PRESS_WINDOW is the user telling us the display is dead:
    // reload the webview; a third press asks natively whether to restart.
    let now = Instant::now();
    let repeated = {
        let mut presses = state.presses.lock().expect("press mutex poisoned");
        presses.retain(|t| now.duration_since(*t) < PRESS_WINDOW);
        presses.push(now);
        presses.len()
    };
    if repeated >= 2 {
        log_line(
            &state,
            &format!("snapshot button pressed {repeated} times in {}s: treating the display as dead", PRESS_WINDOW.as_secs()),
        );
        let action = watchdog::force(&mut state.watchdog.lock().expect("watchdog mutex poisoned"), now);
        apply_watchdog_action(&app, action);
    }
    if stalled || repeated >= 2 {
        tell_snapshot_path(&app, &path);
    }
    Ok(path)
}

/// Tauri command (v0.18.6, "Save as patch…"): writes `contents` to `path`,
/// the file the user just picked in the Save dialog. The parent directory
/// must exist — this never creates one, so a path the dialog did not hand
/// out cannot grow a tree — and the error text is what the page shows.
/// The engine stays read-only: it streams the text, the shell writes it.
#[tauri::command(async)]
fn write_text_file(path: String, contents: String) -> Result<(), String> {
    write_text_file_at(&PathBuf::from(&path), &contents)
}

fn write_text_file_at(path: &std::path::Path, contents: &str) -> Result<(), String> {
    match path.parent() {
        Some(dir) if !dir.as_os_str().is_empty() && !dir.is_dir() => {
            return Err(format!("{}: the folder does not exist", dir.display()));
        }
        None => return Err(format!("{}: not a file path", path.display())),
        _ => {}
    }
    fs::write(path, contents).map_err(|e| format!("{}: {e}", path.display()))
}

/// Tauri command (v0.15.6): one step of the recovery ladder (recovery.rs),
/// from Ctrl+Shift+F1..F9 or Settings -> Tools. Returns the step's key.
#[tauri::command]
fn recover(app: AppHandle, step: u8) -> Result<String, String> {
    recovery::run(&app, step, recovery::Source::Command)
}

/// The side effects of a watchdog decision (shared by the timer loop and
/// the forced path).
fn apply_watchdog_action(app: &AppHandle, action: watchdog::Action) {
    let state = app.state::<EngineState>();
    match action {
        watchdog::Action::None | watchdog::Action::Stalled(_) | watchdog::Action::Recovered(..) => {}
        watchdog::Action::Reload => {
            log_line(&state, "watchdog: reloading the webview");
            *state.last_paint.lock().expect("paint mutex poisoned") = None;
            match app.get_webview_window("main") {
                Some(w) => {
                    if let Err(e) = w.reload() {
                        log_line(&state, &format!("watchdog: reload failed: {e}"));
                    }
                }
                None => log_line(&state, "watchdog: no main window to reload"),
            }
        }
        watchdog::Action::AskRestart => {
            let why = state
                .watchdog
                .lock()
                .expect("watchdog mutex poisoned")
                .stalled
                .map(|(k, _)| k.describe())
                .unwrap_or("stall");
            log_line(&state, "watchdog: still stalled after reload, asking to restart");
            ask_restart(app, why);
        }
    }
}

/// Tauri command: the incident the watchdog recorded during the previous
/// run, if any; cleared once read so the banner shows once.
#[tauri::command]
fn last_incident(app: AppHandle) -> Option<Incident> {
    let path = app.path().app_log_dir().ok()?.join("incident.json");
    let text = fs::read_to_string(&path).ok()?;
    let _ = fs::remove_file(&path);
    serde_json::from_str(&text).ok()
}

/// Tauri command: the log directory (Settings -> Open logs folder).
#[tauri::command]
fn log_dir(app: AppHandle) -> Option<String> {
    app.path()
        .app_log_dir()
        .ok()
        .map(|p| p.to_string_lossy().into_owned())
}

fn log_dir_path(app: &AppHandle) -> Result<PathBuf, String> {
    let dir = app
        .path()
        .app_log_dir()
        .map_err(|e| format!("log dir: {e}"))?;
    fs::create_dir_all(&dir).map_err(|e| format!("log dir: {e}"))?;
    Ok(dir)
}

/// Assembles the package (snapshot.rs) from the shell's facts, both logs,
/// the page's dump and the engine's answers, and writes it to the log dir.
fn write_snapshot(app: &AppHandle, frontend: String, trigger: &str) -> Result<String, String> {
    let state = app.state::<EngineState>();
    let dir = log_dir_path(app)?;
    // Logging is asynchronous since v0.15.4, so the zip would otherwise miss
    // whatever is still queued — including the lines that explain the press.
    // Bounded: a stuck writer must not stop the snapshot being written.
    state.logger.sync(Duration::from_secs(2));
    let beat_age = state
        .last_beat
        .lock()
        .expect("beat mutex poisoned")
        .map(|b| format!("{:.1}s ago", b.elapsed().as_secs_f64()))
        .unwrap_or_else(|| "never".into());
    let paint = paint_age(&state)
        .map(|a| format!("{:.1}s ago", a.as_secs_f64()))
        .unwrap_or_else(|| "unknown (hidden or never)".into());
    let unresponsive = {
        let w = state.watchdog.lock().expect("watchdog mutex poisoned");
        match w.stalled {
            Some((kind, since)) => format!(
                "{} stall for {:.0}s{}{}",
                kind.describe(),
                since.elapsed().as_secs_f64(),
                if w.reloaded_at.is_some() { ", webview reloaded" } else { "" },
                if w.asked { ", restart dialog shown" } else { "" }
            ),
            None => "no".into(),
        }
    };
    let crashed = state
        .crashed
        .lock()
        .expect("crash mutex poisoned")
        .clone()
        .unwrap_or_else(|| "no".into());
    // The display stack on Linux is where the v0.14.2 freeze lives; these
    // are the facts the next report needs (see docs/agents/memories/diagnostics.md).
    let env_fact = |name: &str| std::env::var(name).unwrap_or_else(|_| "<unset>".into());
    let nvidia = fs::read_to_string("/proc/driver/nvidia/version")
        .ok()
        .and_then(|s| s.lines().next().map(str::to_owned))
        .unwrap_or_else(|| "none".into());
    let child_pid = state
        .child
        .lock()
        .expect("engine state mutex poisoned")
        .as_ref()
        .map(|c| c.pid().to_string())
        .unwrap_or_else(|| "none".into());
    let restarts = state.restarts.lock().expect("restart mutex poisoned").0;
    // v0.15.6: the paint / liveness probe, the fields probe.txt carries.
    let (beat, frame) = heartbeat_ages(app);
    let probe_fields: Vec<(String, String)> = std::iter::once(("probe".to_string(), state.probe.readout(beat, frame)))
        .chain(
            state
                .probe
                .fields(beat, frame)
                .into_iter()
                .map(|(k, v)| (format!("probe {k}"), v)),
        )
        .collect();
    let probe_refs: Vec<(&str, String)> = probe_fields.iter().map(|(k, v)| (k.as_str(), v.clone())).collect();
    let mut all_facts: Vec<(&str, String)> = vec![
        ("powergit", env!("POWERGIT_VERSION").into()),
        ("taken", timestamp()),
        ("trigger", trigger.into()),
        (
            "os",
            format!("{} {}", std::env::consts::OS, std::env::consts::ARCH),
        ),
        ("shell pid", std::process::id().to_string()),
        ("app location", app_location().unwrap_or_else(|e| e)),
        ("XDG_DATA_HOME", env_fact("XDG_DATA_HOME")),
        ("POWERGIT_DATA_DIR", env_fact("POWERGIT_DATA_DIR")),
        (
            "uptime",
            format!("{:.0}s", state.started.elapsed().as_secs_f64()),
        ),
        ("engine port", state.port.to_string()),
        ("engine pid", child_pid),
        ("engine restarts in window", restarts.to_string()),
        ("last webview heartbeat", beat_age),
        ("last webview frame", paint),
        ("webview stalled", unresponsive),
        ("web process crash", crashed),
        ("XDG_SESSION_TYPE", env_fact("XDG_SESSION_TYPE")),
        ("WAYLAND_DISPLAY", env_fact("WAYLAND_DISPLAY")),
        ("GDK_BACKEND", env_fact("GDK_BACKEND")),
        (
            "WEBKIT_DISABLE_DMABUF_RENDERER",
            env_fact("WEBKIT_DISABLE_DMABUF_RENDERER"),
        ),
        (
            "WEBKIT_DISABLE_COMPOSITING_MODE",
            env_fact("WEBKIT_DISABLE_COMPOSITING_MODE"),
        ),
        ("LIBGL_ALWAYS_SOFTWARE", env_fact("LIBGL_ALWAYS_SOFTWARE")),
        ("POWERGIT_WAYLAND", env_fact("POWERGIT_WAYLAND")),
        ("POWERGIT_X11", env_fact("POWERGIT_X11")),
        ("POWERGIT_NO_FRAME_SYNC", env_fact("POWERGIT_NO_FRAME_SYNC")),
        ("POWERGIT_PROBE_PAINT", env_fact("POWERGIT_PROBE_PAINT")),
        ("POWERGIT_SOFTWARE_RENDER", env_fact("POWERGIT_SOFTWARE_RENDER")),
        ("POWERGIT_KEEP_DMABUF", env_fact("POWERGIT_KEEP_DMABUF")),
        ("POWERGIT_KEEP_COMPOSITING", env_fact("POWERGIT_KEEP_COMPOSITING")),
        ("webkit", webkit_version()),
        ("nvidia driver", nvidia),
    ];
    all_facts.extend(probe_refs);
    let facts = snapshot::shell_facts(&all_facts);
    let mut parts = vec![
        snapshot::Part::text("shell.txt", facts),
        snapshot::Part::text("frontend.json", frontend),
    ];
    for name in [
        "engine.log",
        "engine.log.1",
        "frontend.log",
        "frontend.log.1",
    ] {
        let bytes = fs::read(dir.join(name)).unwrap_or_default();
        if !bytes.is_empty() || !name.ends_with(".1") {
            parts.push(snapshot::Part {
                name: name.into(),
                bytes,
            });
        }
    }
    // Engine facts straight from the sidecar; each is best-effort so a dead
    // engine still yields a package that says so.
    let timeout = Duration::from_secs(3);
    let fetch = |path: &str| match tinyhttp::get(state.port, path, &state.token, timeout) {
        Ok(body) => body,
        Err(e) => serde_json::json!({ "error": e }).to_string(),
    };
    let sessions = fetch("/repos/sessions");
    parts.push(snapshot::Part::text("engine/health.json", fetch("/health")));
    parts.push(snapshot::Part::text(
        "engine/sessions.json",
        sessions.clone(),
    ));
    parts.push(snapshot::Part::text(
        "engine/recents.json",
        fetch("/repos/recents"),
    ));
    if let Ok(serde_json::Value::Array(list)) = serde_json::from_str::<serde_json::Value>(&sessions)
    {
        for session in list {
            if let Some(id) = session.get("id").and_then(|v| v.as_str()) {
                parts.push(snapshot::Part::text(
                    &format!("engine/jobs-{id}.json"),
                    fetch(&format!("/repos/{id}/jobs")),
                ));
            }
        }
    }
    let bytes = snapshot::build_zip(&parts)?;
    let name = format!("snapshot-{}.zip", timestamp().replace(':', "-"));
    let path = dir.join(name);
    fs::write(&path, bytes).map_err(|e| format!("write snapshot: {e}"))?;
    log_line(
        &state,
        &format!(
            "diagnostic snapshot ({trigger}) written to {}",
            path.display()
        ),
    );
    Ok(path.to_string_lossy().into_owned())
}

/// The watchdog loop: watchdog.rs decides, this applies the effects.
/// v0.24.0: how often the shell asks the running engine for /health, how
/// long each ask may take, and how many misses in a row mean it is hung.
const HEALTH_INTERVAL: Duration = Duration::from_secs(10);
const HEALTH_TIMEOUT: Duration = Duration::from_secs(5);
const HEALTH_MISSES: u32 = 4;
/// A freshly spawned engine is not judged before this.
const HEALTH_GRACE: Duration = Duration::from_secs(30);

/// What the health monitor does after one check.
#[derive(Debug, PartialEq)]
enum HealthVerdict {
    Fine,
    Miss(u32),
    Hung,
}

fn health_verdict(misses: u32, answered: bool) -> HealthVerdict {
    if answered {
        HealthVerdict::Fine
    } else if misses + 1 >= HEALTH_MISSES {
        HealthVerdict::Hung
    } else {
        HealthVerdict::Miss(misses + 1)
    }
}

/// v0.24.0: the supervisor restarted a sidecar that exited, but one that
/// stayed alive and stopped answering (a deadlock, a starved thread pool)
/// left the app on "Engine unreachable" until it was closed. The monitor
/// kills a sidecar that misses /health HEALTH_MISSES times in a row; its exit
/// then goes through the normal supervised restart.
fn spawn_health_monitor(handle: AppHandle) {
    std::thread::spawn(move || loop {
        std::thread::sleep(HEALTH_INTERVAL);
        if is_exiting(&handle) {
            return;
        }
        let state = handle.state::<EngineState>();
        if state.child.lock().expect("engine state mutex poisoned").is_none() {
            continue;
        }
        if state.spawned.lock().expect("spawned mutex poisoned").elapsed() < HEALTH_GRACE {
            continue;
        }
        let answered = tinyhttp::get(state.port, "/health", &state.token, HEALTH_TIMEOUT).is_ok();
        let misses = *state.health_misses.lock().expect("health mutex poisoned");
        match health_verdict(misses, answered) {
            HealthVerdict::Fine => *state.health_misses.lock().expect("health mutex poisoned") = 0,
            HealthVerdict::Miss(n) => {
                *state.health_misses.lock().expect("health mutex poisoned") = n;
                log_line(&state, &format!("engine missed /health ({n} of {HEALTH_MISSES})"));
            }
            HealthVerdict::Hung => {
                *state.health_misses.lock().expect("health mutex poisoned") = 0;
                log_line(&state, "engine alive but not answering /health; stopping it so it restarts");
                if let Some(child) = state.child.lock().expect("engine state mutex poisoned").take() {
                    let _ = child.kill();
                }
            }
        }
    });
}

/// v0.24.0: the recovery panel's Retry after the supervisor gave up. Its copy
/// always said "retry restarts it", but Retry only polled /health again, so
/// once the restart allowance was spent the engine stayed down until the app
/// was closed. Starts the sidecar again when none runs; true when it did.
#[tauri::command]
fn restart_engine(handle: AppHandle) -> bool {
    let state = handle.state::<EngineState>();
    if is_exiting(&handle) || state.child.lock().expect("engine state mutex poisoned").is_some() {
        return false;
    }
    *state.restarts.lock().expect("restart state poisoned") = (0, Instant::now());
    log_line(&state, "restart requested from the recovery panel");
    spawn_engine(handle.clone());
    let _ = handle.emit(
        "engine-restarted",
        EngineRestarted {
            base_url: state.base_url.clone(),
        },
    );
    true
}

fn spawn_watchdog(handle: AppHandle) {
    tauri::async_runtime::spawn(async move {
        loop {
            tokio::time::sleep(watchdog::INTERVAL).await;
            if is_exiting(&handle) {
                return;
            }
            watchdog_tick(&handle);
        }
    });
}

/// One watchdog step: observe, decide, apply. Also called by the liveness
/// thread (probe.rs) when the main loop stops answering, since a parked loop
/// is the one stall this timer might report late. Never touches the main
/// thread itself: the snapshot is files + tinyhttp, and a Loop stall is never
/// reloaded or asked about.
pub(crate) fn watchdog_tick(handle: &AppHandle) {
    let handle = handle.clone();
    {
        {
            let state = handle.state::<EngineState>();
            let paint = paint_age(&state);
            let obs = watchdog::Observation {
                beat_age: state
                    .last_beat
                    .lock()
                    .expect("beat mutex poisoned")
                    .map(|b| b.elapsed()),
                paint_age: paint,
                crashed: state
                    .crashed
                    .lock()
                    .expect("crash mutex poisoned")
                    .take()
                    .is_some(),
                gdk_paint_age: state.probe.gdk_paint_age(paint.is_some()),
                loop_age: state.probe.loop_age(),
            };
            let action = watchdog::step(
                obs,
                &mut state.watchdog.lock().expect("watchdog mutex poisoned"),
                Instant::now(),
            );
            match action {
                watchdog::Action::None => {}
                watchdog::Action::Stalled(kind) => {
                    let secs = |d: Option<Duration>| d.map(|a| a.as_secs_f64()).unwrap_or(0.0);
                    log_line(
                        &state,
                        &match kind {
                            watchdog::Stall::Script => format!(
                                "webview unresponsive: no heartbeat for {:.0}s",
                                secs(obs.beat_age)
                            ),
                            watchdog::Stall::Paint => format!(
                                "webview not painting: script beats but no frame for {:.0}s",
                                secs(obs.paint_age)
                            ),
                            watchdog::Stall::Crash => "webview process crashed".into(),
                            watchdog::Stall::Forced => "display declared dead by the user".into(),
                            watchdog::Stall::Presentation => format!(
                                "window not painting: page frames fresh but no GTK paint for {:.0}s",
                                secs(obs.gdk_paint_age)
                            ),
                            watchdog::Stall::Loop => format!(
                                "main loop unresponsive: no round-trip for {:.0}s",
                                secs(obs.loop_age)
                            ),
                        },
                    );
                    match write_snapshot(&handle, String::new(), "watchdog") {
                        Ok(path) => {
                            if let Ok(dir) = log_dir_path(&handle) {
                                let incident = Incident {
                                    at: timestamp(),
                                    snapshot: path,
                                    kind: kind.describe().into(),
                                };
                                if let Ok(text) = serde_json::to_string(&incident) {
                                    let _ = fs::write(dir.join("incident.json"), text);
                                }
                            }
                        }
                        Err(e) => log_line(&state, &format!("watchdog snapshot failed: {e}")),
                    }
                }
                watchdog::Action::Reload | watchdog::Action::AskRestart => {
                    apply_watchdog_action(&handle, action)
                }
                watchdog::Action::Recovered(kind, took) => {
                    log_line(
                        &state,
                        &format!(
                            "webview responsive again after {:.0}s ({} stall)",
                            took.as_secs_f64(),
                            kind.describe()
                        ),
                    );
                }
            }
        }
    }
}

/// Picks the port to spawn the sidecar on. The default port is tried first
/// so every existing dev/demo/e2e setup keeps working unchanged; when it is
/// held by anything at all we fall back to an OS-assigned free port. We
/// never reuse a foreign engine: it would not know this launch's token, and
/// the parent-pid watchdog already guarantees no engine of ours outlives us.
fn resolve_engine_port() -> u16 {
    resolve_port_preferring(ENGINE_DEFAULT_PORT)
}

/// `preferred` when it is free, otherwise an OS-assigned free port.
/// Split out so tests can drive it with a port they control.
fn resolve_port_preferring(preferred: u16) -> u16 {
    if port_is_free(preferred) {
        preferred
    } else {
        pick_free_port()
    }
}

/// True when nothing on the engine host holds `port`. Binding (then dropping)
/// is the only reliable, dependency-free probe: a connect attempt would miss
/// a listener that is still starting up.
fn port_is_free(port: u16) -> bool {
    TcpListener::bind((ENGINE_HOST, port)).is_ok()
}

/// Reserves an ephemeral port from the OS by binding then immediately
/// dropping the listener, so the caller can hand that number to a child
/// process it spawns a moment later. There is an inherent, tiny TOCTOU race
/// between the drop and the sidecar's own bind; acceptable here since this
/// only runs on the fallback path where the default port was already taken.
/// Falls back to the default port if even the ephemeral bind fails.
fn pick_free_port() -> u16 {
    TcpListener::bind((ENGINE_HOST, 0))
        .and_then(|listener| listener.local_addr())
        .map(|addr| addr.port())
        .unwrap_or(ENGINE_DEFAULT_PORT)
}

/// 32 random bytes as lowercase hex. Generated once per launch and shared
/// only with the sidecar (env) and the webview (IPC), never written to disk.
fn generate_token() -> String {
    let mut bytes = [0u8; 32];
    getrandom::getrandom(&mut bytes).expect("OS randomness unavailable");
    hex::encode(bytes)
}

/// `YYYY-MM-DDTHH:MM:SS.mmmZ` without pulling in chrono.
fn timestamp() -> String {
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default();
    let secs = now.as_secs();
    let millis = now.subsec_millis();
    // Civil-from-days (Howard Hinnant), good for any date we will see.
    let days = (secs / 86_400) as i64;
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let y = if m <= 2 { y + 1 } else { y };
    let sod = secs % 86_400;
    format!(
        "{y:04}-{m:02}-{d:02}T{:02}:{:02}:{:02}.{millis:03}Z",
        sod / 3600,
        (sod % 3600) / 60,
        sod % 60
    )
}

/// Appends one line to the engine log (and mirrors it to stdout for `tauri dev`).
/// Queues one line for engine.log. Never touches the disk on this thread:
/// the `RunEvent` closure calls this on the main loop (v0.15.4).
fn log_line(state: &EngineState, line: &str) {
    state
        .logger
        .write(logwriter::Target::Engine, format!("{} {line}", timestamp()));
}

/// Decides whether the sidecar may be restarted now (v0.13.11): one bounded
/// restart per window, never while the app is shutting down.
fn may_restart(state: &EngineState) -> bool {
    if *state.exiting.lock().expect("exiting flag poisoned") {
        return false;
    }
    let mut restarts = state.restarts.lock().expect("restart state poisoned");
    if restarts.1.elapsed() > RESTART_WINDOW {
        *restarts = (0, Instant::now());
    }
    if restarts.0 >= MAX_RESTARTS_PER_WINDOW {
        return false;
    }
    restarts.0 += 1;
    true
}

/// Spawns the sidecar and supervises it: stderr goes to the log, an exit is
/// reported to the webview (`engine-exited`), and one automatic restart with
/// backoff is attempted (`engine-restarted` follows) before giving up.
fn spawn_engine(handle: AppHandle) {
    tauri::async_runtime::spawn(async move {
        let state = handle.state::<EngineState>();
        let port = state.port;
        let token = state.token.clone();
        let sidecar = handle
            .shell()
            .sidecar("powergit-engine")
            .expect("sidecar not found");
        let spawned = sidecar
            // --parent-pid lets the engine exit with us even when we
            // are force-killed and never reach RunEvent::Exit below.
            .args([
                "--urls",
                &format!("http://{ENGINE_HOST}:{port}"),
                "--parent-pid",
                &std::process::id().to_string(),
            ])
            .env(ENGINE_TOKEN_ENV, &token)
            .spawn();
        let (mut rx, child) = match spawned {
            Ok(pair) => pair,
            Err(e) => {
                log_line(&state, &format!("failed to spawn sidecar: {e}"));
                let _ = handle.emit(
                    "engine-exited",
                    EngineExited {
                        status: format!("spawn failed: {e}"),
                        restarting: false,
                    },
                );
                return;
            }
        };
        log_line(
            &state,
            &format!("sidecar started on port {port} (pid {})", child.pid()),
        );
        *state.child.lock().expect("engine state mutex poisoned") = Some(child);
        *state.spawned.lock().expect("spawned mutex poisoned") = Instant::now();
        *state.health_misses.lock().expect("health mutex poisoned") = 0;

        let mut status = String::from("terminated");
        while let Some(event) = rx.recv().await {
            match event {
                CommandEvent::Stderr(line) => {
                    log_line(&state, String::from_utf8_lossy(&line).trim_end())
                }
                CommandEvent::Stdout(line) => {
                    log_line(&state, String::from_utf8_lossy(&line).trim_end())
                }
                CommandEvent::Error(e) => log_line(&state, &format!("io error: {e}")),
                CommandEvent::Terminated(payload) => {
                    status = match (payload.code, payload.signal) {
                        (Some(code), _) => format!("exit code {code}"),
                        (None, Some(sig)) => format!("signal {sig}"),
                        _ => "terminated".to_string(),
                    };
                    break;
                }
                _ => {}
            }
        }
        *state.child.lock().expect("engine state mutex poisoned") = None;
        if *state.exiting.lock().expect("exiting flag poisoned") {
            log_line(
                &state,
                &format!("sidecar stopped during shutdown ({status})"),
            );
            return;
        }
        let restarting = may_restart(&state);
        log_line(
            &state,
            &format!(
                "sidecar exited: {status}{}",
                if restarting {
                    ", restarting"
                } else {
                    ", not restarting"
                }
            ),
        );
        let _ = handle.emit(
            "engine-exited",
            EngineExited {
                status: status.clone(),
                restarting,
            },
        );
        if restarting {
            tokio::time::sleep(RESTART_BACKOFF).await;
            let base_url = state.base_url.clone();
            spawn_engine(handle.clone());
            let _ = handle.emit("engine-restarted", EngineRestarted { base_url });
        }
    });
}

/// Opens (append) the engine log under the app's log dir; None when the dir
/// cannot be created — logging must never block startup.
fn open_engine_log(app: &AppHandle) -> (Option<PathBuf>, Option<File>) {
    let Ok(dir) = app.path().app_log_dir() else {
        return (None, None);
    };
    if fs::create_dir_all(&dir).is_err() {
        return (None, None);
    }
    let path = dir.join("engine.log");
    // Keep the file bounded: rotate once past ~2 MB.
    if fs::metadata(&path)
        .map(|m| m.len() > 2 * 1024 * 1024)
        .unwrap_or(false)
    {
        let _ = fs::rename(&path, dir.join("engine.log.1"));
    }
    let file = OpenOptions::new()
        .create(true)
        .append(true)
        .open(&path)
        .ok();
    (Some(path), file)
}

/// frontend.log beside engine.log, same rotation (v0.14.1).
fn open_frontend_log(app: &AppHandle) -> Option<File> {
    let dir = app.path().app_log_dir().ok()?;
    fs::create_dir_all(&dir).ok()?;
    let path = dir.join("frontend.log");
    if fs::metadata(&path)
        .map(|m| m.len() > 2 * 1024 * 1024)
        .unwrap_or(false)
    {
        let _ = fs::rename(&path, dir.join("frontend.log.1"));
    }
    OpenOptions::new()
        .create(true)
        .append(true)
        .open(&path)
        .ok()
}

// The engine sidecar serves git over HTTP. It is spawned at startup and
// supervised for the lifetime of the app; the frontend polls /health and
// shows the recovery panel if it never comes up. The child handle lives in
// managed state so `run`'s exit handler can kill it instead of leaking a
// zombie engine.
#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_shell::init())
        .plugin(tauri_plugin_process::init())
        // In-app updates (v0.14.0): endpoint and public key come from
        // tauri.conf.json (the GitHub release's latest.json). To walk a
        // locally signed build through the flow, build with a --config
        // override of plugins.updater.endpoints (see the release skill).
        .plugin(tauri_plugin_updater::Builder::new().build())
        // Settings -> Open logs folder and the snapshot dialog's "Show in folder".
        .plugin(tauri_plugin_opener::init())
        .invoke_handler(tauri::generate_handler![
            engine_config,
            engine_log_path,
            heartbeat,
            log_frontend,
            open_devtools,
            app_location,
            diagnostic_snapshot,
            write_text_file,
            last_incident,
            log_dir,
            open_terminal,
            recover,
            restart_engine
        ])
        .setup(|app| {
            // Absolute and existing is enough: git resolves the toplevel
            // itself, and fs::canonicalize would hand Windows a verbatim
            // `\\?\C:\…` path that git does not take as a directory.
            let requested_open_path = parse_open_path(std::env::args_os().skip(1));
            let (open_path, open_path_error) = match requested_open_path {
                Some(path) => {
                    let absolute = if path.is_absolute() {
                        path.clone()
                    } else {
                        std::env::current_dir().map(|cwd| cwd.join(&path)).unwrap_or(path.clone())
                    };
                    if absolute.is_dir() {
                        (Some(absolute.to_string_lossy().into_owned()), None)
                    } else {
                        (
                            None,
                            Some(format!("ignoring launch path {}: not a directory", path.to_string_lossy())),
                        )
                    }
                }
                None => (None, None),
            };
            let port = resolve_engine_port();
            let token = generate_token();
            let (log_path, log) = open_engine_log(app.handle());
            let frontend_log = open_frontend_log(app.handle());
            app.manage(EngineState {
                base_url: format!("http://{ENGINE_HOST}:{port}"),
                port,
                token,
                open_path,
                child: Mutex::new(None),
                log_path,
                logger: logwriter::Logger::start(log, frontend_log),
                restarts: Mutex::new((0, Instant::now())),
                exiting: Mutex::new(false),
                last_beat: Mutex::new(None),
                last_paint: Mutex::new(None),
                watchdog: Mutex::new(watchdog::Status::default()),
                crashed: Mutex::new(None),
                presses: Mutex::new(Vec::new()),
                started: Instant::now(),
                spawned: Mutex::new(Instant::now()),
                health_misses: Mutex::new(0),
                probe: Arc::new(probe::Probe::new(
                    std::env::var("POWERGIT_PROBE_PAINT").as_deref() != Ok("0"),
                )),
            });

            let state = app.state::<EngineState>();
            log_line(&state, &format!("PowerGit {} starting", env!("POWERGIT_VERSION")));
            if let Some(error) = open_path_error {
                log_line(&state, &error);
            }
            if port != ENGINE_DEFAULT_PORT {
                log_line(
                    &state,
                    &format!("default port {ENGINE_DEFAULT_PORT} was occupied by another process; spawning sidecar on {port} instead"),
                );
            }

            // Linux AppImage: register a desktop entry + icons so GNOME can
            // show our icon (see desktop_integration.rs). Off the startup
            // path's critical section; failures only reach the log.
            #[cfg(target_os = "linux")]
            if let Some(summary) = desktop_integration::integrate(env!("POWERGIT_VERSION")) {
                log_line(&state, &summary);
            }

            spawn_engine(app.handle().clone());
            spawn_watchdog(app.handle().clone());
            spawn_health_monitor(app.handle().clone());
            crash_hooks::install(app.handle(), note_crash);
            if state.probe.enabled {
                #[cfg(target_os = "linux")]
                probe::install(app.handle(), state.probe.clone());
                probe::spawn_liveness(app.handle().clone(), state.probe.clone());
            } else {
                log_line(&state, "paint probe disabled (POWERGIT_PROBE_PAINT=0)");
            }
            if std::env::var("POWERGIT_DEVTOOLS").as_deref() == Ok("1") {
                if let Some(window) = app.get_webview_window("main") {
                    window.open_devtools();
                    log_line(&state, "developer tools requested at startup");
                }
            }
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building PowerGit")
        .run(|app_handle, event| {
            // Native events survive a stalled page and are flushed to disk.
            if let RunEvent::WindowEvent {
                label,
                event: tauri::WindowEvent::Focused(focused),
                ..
            } = &event {
                let state = app_handle.state::<EngineState>();
                log_line(&state, &format!("window {label} focused={focused}"));
                if label == "main" {
                    state.probe.set_focused(*focused);
                }
            }
            if !matches!(event, RunEvent::ExitRequested { .. } | RunEvent::Exit) {
                return;
            }
            let state = app_handle.state::<EngineState>();
            *state.exiting.lock().expect("exiting flag poisoned") = true;
            // Queued lines would die with the process otherwise (v0.15.4).
            state.logger.sync(Duration::from_secs(1));
            let Some(child) = state.child.lock().expect("engine state mutex poisoned").take() else {
                return;
            };
            let _ = child.kill();
        });
}

#[cfg(test)]
mod tests {
    #[test]
    fn health_monitor_stops_an_engine_only_after_misses_in_a_row() {
        assert_eq!(health_verdict(0, true), HealthVerdict::Fine);
        assert_eq!(health_verdict(2, true), HealthVerdict::Fine);
        assert_eq!(health_verdict(0, false), HealthVerdict::Miss(1));
        assert_eq!(health_verdict(HEALTH_MISSES - 2, false), HealthVerdict::Miss(HEALTH_MISSES - 1));
        assert_eq!(health_verdict(HEALTH_MISSES - 1, false), HealthVerdict::Hung);
    }

    use super::*;

    #[test]
    fn version_comes_from_package_json_via_build_rs() {
        // v0.13.5: Cargo.toml is a 0.0.0 placeholder; the real version is
        // exported by build.rs from frontend/package.json.
        let v = env!("POWERGIT_VERSION");
        assert_eq!(v.split('.').count(), 3, "{v} is not X.Y.Z");
        assert!(
            v.split('.').all(|p| p.parse::<u32>().is_ok()),
            "{v} is not numeric"
        );
        assert_ne!(v, "0.0.0");
    }

    #[test]
    fn token_is_64_lowercase_hex_chars_and_unique() {
        let a = generate_token();
        let b = generate_token();
        assert_eq!(a.len(), 64);
        assert!(a
            .chars()
            .all(|c| c.is_ascii_hexdigit() && !c.is_ascii_uppercase()));
        assert_ne!(a, b);
    }

    #[test]
    fn preferred_port_is_used_when_free_and_replaced_when_held() {
        // Free: reserve an ephemeral port, drop it, expect it back.
        let free = pick_free_port();
        assert_eq!(resolve_port_preferring(free), free);

        // Held by a "stranger" (any listener counts; we never reuse engines):
        // expect a different, bindable port.
        let stranger = TcpListener::bind((ENGINE_HOST, 0)).expect("bind");
        let held = stranger.local_addr().unwrap().port();
        let chosen = resolve_port_preferring(held);
        assert_ne!(chosen, held);
        assert!(port_is_free(chosen));
    }

    #[test]
    fn picked_port_is_free_and_not_default_when_default_is_held() {
        // Hold the default port (or whatever port we can get) and verify the
        // fallback hands out a different, bindable port.
        let held = TcpListener::bind((ENGINE_HOST, 0)).expect("bind");
        let held_port = held.local_addr().unwrap().port();
        assert!(!port_is_free(held_port));
        let picked = pick_free_port();
        assert_ne!(picked, held_port);
        assert!(port_is_free(picked));
    }

    fn state_for_tests() -> EngineState {
        EngineState {
            base_url: String::new(),
            port: 0,
            token: String::new(),
            open_path: None,
            child: Mutex::new(None),
            log_path: None,
            logger: logwriter::Logger::disabled(),
            restarts: Mutex::new((0, Instant::now())),
            exiting: Mutex::new(false),
            last_beat: Mutex::new(None),
            last_paint: Mutex::new(None),
            watchdog: Mutex::new(watchdog::Status::default()),
            crashed: Mutex::new(None),
            presses: Mutex::new(Vec::new()),
            started: Instant::now(),
            spawned: Mutex::new(Instant::now()),
            health_misses: Mutex::new(0),
            probe: Arc::new(probe::Probe::new(false)),
        }
    }

    #[test]
    fn launch_path_uses_the_first_non_flag_argument() {
        assert_eq!(parse_open_path(Vec::new()), None);
        assert_eq!(
            parse_open_path([OsString::from("--verbose"), OsString::from("repo")]),
            Some(PathBuf::from("repo"))
        );
        assert_eq!(
            parse_open_path([OsString::from("plain/path")]),
            Some(PathBuf::from("plain/path"))
        );
    }

    #[test]
    fn launch_path_decodes_file_urls_and_keeps_windows_paths_with_spaces() {
        assert_eq!(
            parse_open_path([OsString::from("file:///home/me/my%20repo")]),
            Some(PathBuf::from("/home/me/my repo"))
        );
        assert_eq!(
            parse_open_path([OsString::from(r"C:\Users\Me\Power Git")]),
            Some(PathBuf::from(r"C:\Users\Me\Power Git"))
        );
    }

    #[test]
    fn restart_budget_is_one_per_window_and_none_while_exiting() {
        let state = state_for_tests();
        assert!(may_restart(&state));
        assert!(
            !may_restart(&state),
            "second crash inside the window must not restart"
        );
        // A new window resets the budget.
        *state.restarts.lock().unwrap() =
            (1, Instant::now() - RESTART_WINDOW - Duration::from_secs(1));
        assert!(may_restart(&state));
        *state.exiting.lock().unwrap() = true;
        assert!(!may_restart(&state));
    }

    #[test]
    fn write_text_file_writes_into_an_existing_folder_and_refuses_a_missing_one() {
        let dir = std::env::temp_dir().join(format!("pg-write-text-{}", generate_token()));
        fs::create_dir_all(&dir).unwrap();
        let file = dir.join("0001-change.patch");
        write_text_file_at(&file, "From abc\n").unwrap();
        assert_eq!(fs::read_to_string(&file).unwrap(), "From abc\n");
        // Overwrites in place, as a Save dialog that confirmed the overwrite expects.
        write_text_file_at(&file, "From def\n").unwrap();
        assert_eq!(fs::read_to_string(&file).unwrap(), "From def\n");

        let missing = dir.join("nope").join("x.patch");
        let err = write_text_file_at(&missing, "x").unwrap_err();
        assert!(err.contains("does not exist"), "{err}");
        assert!(!dir.join("nope").exists(), "must never create directories");
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn timestamp_is_iso8601_utc() {
        let t = timestamp();
        assert_eq!(t.len(), 24, "{t}");
        assert!(t.ends_with('Z'));
        assert_eq!(&t[4..5], "-");
        assert_eq!(&t[10..11], "T");
        assert!(t.starts_with("20"));
    }
    #[test]
    fn terminal_candidates_are_tried_in_order() {
        let dir = std::env::temp_dir();
        let candidates = super::terminal_commands(&dir);
        assert!(!candidates.is_empty());
        if cfg!(target_os = "windows") {
            assert_eq!(candidates[0].0, "wt.exe");
            assert!(candidates[0].1.iter().any(|a| a == &dir.to_string_lossy().into_owned()));
            assert_eq!(candidates[1].0, "cmd.exe");
        } else if !cfg!(target_os = "macos") {
            assert_eq!(candidates[0].0, "x-terminal-emulator");
            assert_eq!(candidates.last().unwrap().0, "xterm");
        }
    }

}
