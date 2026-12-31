# CLAUDE.md

Guidance for Claude Code when working in this repository. Keep it current when the architecture
or the rules below change.

> This repository is **public**. Nothing committed here (this file, READMEs, code comments,
> tests, workflows) may contain names of other, private projects, local machine paths, user
> names or machine specifics.

## What this is

**Screen Recorder** — a small Windows screen recorder (WPF, .NET 10). Repo:
`github.com/akon47/ScreenRecorder`. Published on **winget as `kimhwan.ScreenRecorder`** — this
exact PackageIdentifier is **fixed**. **Do NOT change the publisher prefix**: a different prefix
is a different winget package, and existing users would be orphaned with no upgrade path.
Localized **English + Korean + Simplified Chinese**.

Its identity is the **compact toolbar** (240×72, one status card + record / stop / time,
window buttons and a settings gear) with a settings flyout underneath. Keep that layout and
size; new features go into the flyout, the context menu, the tray icon or shortcuts — not into
a bigger window.

Toolbar rules that came out of use:
- **The width never changes with the state.** The window is sized to its content, so every
  status text is laid out invisibly in the status cell (the cell is as wide as the longest one,
  in any language) and buttons that only apply while idle are *hidden*, not collapsed. Keep
  status texts short ("Ready", "Recording", "Paused").
- **Per-recording choices sit on the toolbar, set-once choices in the flyout.** The microphone
  is a toolbar toggle (visible but locked while recording); the flyout's on/off options are
  grouped by what they affect (Audio / Picture); "Advanced settings" is a view switch at the
  bottom, not an option among the others — and its values apply only while it is open, which a
  line under it says.
- **A pick can wait for its start** ("Record right away" off → `RecordingState.Armed`): the
  picker closes and the desktop is usable again, the target's border is on screen in the
  accent color (red only once it records), and the toolbar's own buttons take over — record
  starts it, stop lets it go, picking again replaces it; the shortcut does pick → start → stop.
  The start is never a button inside the picker: its overlay freezes the desktop, and setting
  the scene after framing it is the whole point. While a pick waits nothing is recorded, so
  settings and the microphone toggle stay open (`RecordingService.CanPrepare`).
- **Minimizing hides to the notification area** (`TrayIconService`): the global shortcuts make
  the window optional. The tray icon restores on click, shows the app menu on right-click and
  carries a red / amber dot while recording / paused; a second launch brings the running
  instance back (`App.SignalRunningInstance`). New icons start in the hidden part of the tray
  on Windows 11, hence the one-time hint.
- **The level meter** (`Controls.LevelMeter`, under the time) shows the mix that goes into the
  file, only while recording — metering while idle would keep the microphone open.
- **A new version shows up quietly** (`UpdateCoordinator`): it is announced once, by the
  notification a saved recording uses — never while something is recorded, picked or counted
  down — and after that only where one looks: a dot on the settings button, a line at the
  bottom of the flyout, and the menu's "Check for updates…" reading "Update to x.y.z". The
  toolbar gets nothing else. Nothing is downloaded before the user says so; there is no
  "skip this version" (the announcement comes once anyway). The on/off switch is an advanced
  setting.

> Respond to the maintainer in **Korean**.

## Branch, commit and release rules

- Work on a feature branch off `develop`; never commit directly to `develop`.
- **Commit / push only when the maintainer asks.** Commit messages are **Korean**
  (e.g. "코드를 정리합니다").
- Tags are bare `X.Y.Z` (no `v`). Pushing a tag runs `.github/workflows/release.yml`: tests →
  installer + portable zip → update manifest signed → draft Release → published once every file
  is uploaded → winget submission. `ci.yml` builds and tests every push / pull request
  and compiles the installer.
- **Installed copies update themselves from the Releases** (see "Self-update" below), so a
  release is a promise to them: the installer keeps the name `ScreenRecorder_Setup_v<X.Y.Z>.exe`,
  the tag stays the bare version, and a release is never published half uploaded or unsigned.
- GitHub issues: implemented requests are closed by the commit / release that ships them
  (`Closes #N`), not before.
- Dependencies must stay GPL-3.0 compatible (**no Prism**).

## Build, run, test

- **FFmpeg DLLs are not committed.** Put the 5 FFmpeg 8.x shared DLLs (`avcodec-62`,
  `avformat-62`, `avutil-60`, `swresample-6`, `swscale-9`) in `Externals\ffmpeg\win-x64\`
  (see `Externals\ffmpeg\README.md`). The Engine project copies them next to every executable.
  The binding (FFmpeg.AutoGen 8.1.0) pins the FFmpeg major version.
- App: `dotnet run --project ScreenRecorder\ScreenRecorder.csproj`
  (`--lang en|ko-KR|zh-CN`, `--theme light|dark` override the system settings).
- Tests: `dotnet test ScreenRecorder.Tests\ScreenRecorder.Tests.csproj` (engine) and
  `dotnet test ScreenRecorder.App.Tests\ScreenRecorder.App.Tests.csproj` (app).
  Engine test categories: none = pure logic; `Integration` = real FFmpeg encodes into a temp
  folder; `Hardware` = needs a GPU and an interactive desktop (CI runs
  `--filter "TestCategory!=Hardware"`).
- Manual engine runs: `ScreenRecorder.EncoderHarness` (`--screen-encoder` is the app's exact
  recording path; flags `--auto --gif --all-displays --region x,y,w,h --audio-only --codec
  --pause --monitor`; also `--screen`, `--audio-capture`, `--dpi-map`).
- Installer + portable zip: `Installers\build_setup.bat <version>` (needs NSIS).

**Every change comes with tests.** Behavior that can be expressed as a function goes into a
unit test; encode / mux behavior into an `Integration` test that probes the written file. A bug
found by hand gets a test that fails without the fix.

### Verifying UI

- **Do not drive the maintainer's live desktop on your own initiative** with synthetic mouse /
  keyboard input: it lands in whatever they are working in, and screenshots contain their
  private content. By default, look at UI by rendering the real XAML **off-screen** (create the
  view, take its content, measure / arrange it, `RenderTargetBitmap`), and probe
  window-manager behavior with a passive window that neither takes focus nor needs input.
- **When the maintainer asks for a check with real input**, guard every action: click only
  where the window under the point belongs to the app (or is the app's own tray icon), send
  keys only while the app is the foreground window or the key is a hotkey the app is known to
  hold, find controls through UI Automation (tooltip text is the element's help text) instead
  of guessed coordinates, and capture only a backdrop window you put up yourself — topmost,
  never activated — never the desktop around it. Dialogs open in the middle of the screen;
  put the backdrop there. Windows excluded from capture (the recording border, and everything
  while "exclude from capture" is on) do not appear in screenshots: check them through UI
  Automation instead.
- The README images in `docs/images/` are such off-screen renders of the real views (EN / KO,
  dark / light) over a gradient; the system material, corners and shadow are drawn in, because
  they come from the window manager.

## Layout

```
ScreenRecorder.sln
ScreenRecorder/                  the app (WPF)
  App.xaml(.cs)                  composition root: DI container, language, theme, render mode
  Models/                        CaptureTarget (typed: kind + display), OptionItem, ContainerFormat
  Services/
    Settings/                    AppSettings, SettingsStore (settings.json), SettingsMigration,
                                 LegacySettingsImporter (one-time import of the old XML files)
    RecordingService             the recording workflow (target → countdown → engine → saved)
    RecordingRequestBuilder      pure: settings + resolved target → engine RecordingOptions
    Update/                      UpdateService (look for / download / start the installer),
                                 UpdateVerifier (signed manifest), UpdateCoordinator (when to
                                 check, how to tell the user)
    FileLog                      ScreenRecorder.log next to the settings (the engine's IEngineLog)
    ShortcutService              global hotkeys      CaptureExclusionService   own windows out of the picture
    ClickHighlightService        click rings         DialogService (IDialogService) every dialog / picker
    TrayIconService              notification-area icon (hide / restore / state badge)
  Controls/                      LevelMeter (audio level under the time), WordWrapText
  ViewModels/                    MainViewModel, SettingsViewModel, UpdateViewModel (CommunityToolkit.Mvvm)
  Views/                         MainWindow (toolbar), SettingsFlyout, ToastWindow, MessageDialog,
                                 UpdateWindow, RecordingFrameWindow, ClickRingWindow
  Region/                        on-screen picker: one overlay window PER MONITOR (see Gotchas)
  Shortcut/                      shortcut editor, GlobalHotKey, KeyGestureFormatter
  Theming/                       ThemeManager (light / dark / high contrast tokens, accent),
                                 WindowBackdrop (Mica / Acrylic, corners), RenderModeHelper,
                                 DesktopPlacement (windows in desktop pixels), TextClarity
  Themes/                        Tokens.{Dark,Light,HighContrast}.xaml + Controls.xaml (all styles)
ScreenRecorder.Engine/           capture, audio, encode, mux — no UI
  Encoder/                       ScreenEncoder (facade the app talks to), RecordingOptions,
                                 IEngineLog (notes for the app's log)
  VideoSource/                   WgcCapture, PacedClock / FrameGrid, FrameEmissionPolicy,
                                 CaptureLayout (which part of which monitor goes where), ScreenVideoSource
  DirectX/                       Direct3D11Device, FrameConverter (VideoProcessor: crop / scale /
                                 compose → NV12 or BGRA), SharedNv12Ring, MonitorInfo
  AudioSource/                   WASAPI loopback + microphone, timelines, mixer, AudioRateServo, AudioPeakMeter
  FFmpeg/                        video / audio encoders, container, resampler, SharedTextureInput
  Gif/                           ColorQuantizer, LZW + GifEncoder (delta frames), GifRecorder
  Recorder.cs                    encode + mux pipeline (video thread, audio thread, mux thread)
  Native/ Codecs/ Timing/ Data/  HardwareEncoders, MediaFormat, enums, clocks, pools, queues
ScreenRecorder.Tests/            engine tests        ScreenRecorder.App.Tests/   app tests
ScreenRecorder.EncoderHarness/   console harness (not shipped)
Installers/                      NSIS installer + portable zip scripts; sign-update.ps1,
                                 new-update-key.ps1, update-keys/*.pub (built into the app)
.github/                         ci.yml, release.yml, actions/fetch-ffmpeg
docs/images/                     README images
```

App structure rules: **Microsoft.Extensions.DependencyInjection + CommunityToolkit.Mvvm**
(`[ObservableProperty]`, `[RelayCommand]`). Views bind to view models; view models talk to
services; anything that shows a window goes through `IDialogService` so logic stays testable.
No static singletons, no magic strings for capture targets (`CaptureTarget` is the type).
Settings are one `AppSettings` object saved as JSON by `SettingsStore` (debounced, atomic);
every new setting gets a default, a `Validate()` rule and a round-trip test. A value that cannot
be read costs only itself, never the other settings.

## Engine design (do not regress)

**One clock.** A single QPC `t0` is taken at record start and given to video and audio.
Video frames sit on an ideal grid (`FrameGrid`: index k ↔ `t0 + k / rate`), audio timestamps are
derived from the sample count; the muxer rescales both. Pause shifts the reference, so paused
time is not in the file — and both pacing threads read *when* and *for how long* from the same
`RecordingClock` (`GetPauseState`). Each timing the pause by when its own thread noticed it
shifts sound against picture by a few milliseconds per pause, adding up.

**Audio never loses time.** The audio timeline is the sample count, so a sample that goes
missing pulls everything after it ahead of the picture for good. A block the stalled pipeline
cannot take is therefore replaced by silence (`Recorder.PushAudioFrame`), and a capture buffer
starts — and restarts after running dry — only with a cushion in hand (`SourceTimeline`), so
sound that begins after silence comes out whole instead of in pieces.

**Frame emission** (`FrameEmissionPolicy`) is the only place that decides what a grid tick does:
- *Fixed rate* = CFR: exactly one frame per tick; a late or unchanged tick repeats the last picture.
- *Automatic* (`FrameRate == 0`, the default) = VFR on the same grid: a tick encodes only when
  the capture delivered a new picture; an unchanged screen is kept alive with one repeat per
  second; the last frame is emitted at stop so the duration is right. The grid rate comes from
  the monitor's refresh rate (`AutoFrameRate`). In "Bitrate" mode the ticks shortly after a new
  picture (0.1 s) are filled with repeats: the encoders spread the bitrate over the grid rate, so
  30 pictures a second on a 60 Hz grid got half of it. Left out while the encoder is behind.

**Hot path = no allocations, no per-frame COM wrappers.** WGC frames are read through raw
vtable calls, buffers come from `UnmanagedBufferPool`, hand-over goes through bounded
`WorkQueue<T>`s; per-frame logging, LINQ, lambdas capturing state and `IMessenger` are out.
The harness prints managed allocation per second — keep it at ~0.

**GPU path.** Capture → `FrameConverter` (D3D11 VideoProcessor) → NV12. With NVENC the NV12
picture stays on the GPU: `SharedNv12Ring` (shared textures on the capture device) →
`SharedTextureInput` (FFmpeg's own D3D11 device) → encoder. Other encoders read back through a
pipelined 2-slot staging readback. Every step has a fallback (GPU input → CPU input → software
encoder) and the app shows which encoder is really in use.

**Failure containment.** Capture, encode and mux failures raise `Faulted` / `Interrupted`
events and end the recording with a finalized file; they never take the process down. What was
contained is written down: every fall-back, device failure and interruption goes to
`IEngineLog` (a few lines per recording, never per frame; file names without their folders —
logs get posted in public issues). A file that could not be finalized is reported as an error,
never announced as "saved".

**Files.** MP4 / MOV are written *hybrid fragmented* (playable after a crash, regular MP4 once
finalized) and every completed fragment is flushed to disk; other containers are flushed once a
second (GIF too). A recording that never got a packet is deleted instead of leaving a stub.
Windows signing out or shutting down ends the recording first (`App.OnSessionEnding`).

## Feature checklist (must survive any rewrite)

Video H.264 / H.265 / AV1 · hardware encode NVENC, Quick Sync, AMF with software fallback ·
containers mp4, mkv, mov, ts, avi (AVI: H.264 only) · audio AAC / MP3, audio-only m4a / mp3 · frame rate Auto +
15/24/25/30/48/50/60/120/144 · bitrate or constant-quality rate control · capture **display /
all displays / area (may span monitors) / window (as itself; picked on screen or from the
list of open windows in the menu)** · cursor toggle · own windows
excluded from capture · recording-area border · click highlight · system sound + microphone
with device selection (microphone toggle on the toolbar) · audio level meter · pre-record
countdown (0/3/5/10 s) · pick first and start later (optional; default records right away) ·
pause / resume · **GIF recording** (rate, size) · global shortcuts
(start, pause, stop, area: Alt+Shift+R, GIF: Alt+Shift+G) · hide to the notification area,
restore by tray click or second launch · saved notification · self-update from the GitHub
Releases (signed manifest; installer in `/UPDATE` mode; the portable copy is pointed to the
download page) · diagnostic log · JSON settings with import of the old XML files · portable mode (`portable`
marker next to the exe → `UserData\`; the portable zip ships the marker, the installer must
NOT) · EN / KO · light / dark / high contrast · software-rendering fallback.

## Gotchas

- **DPI.** The app is per-monitor DPI aware (`app.manifest`) — without that, Windows stretches
  its windows on a scaled display and all text is blurred. So there are two units: **desktop
  coordinates are real pixels** (`Screen`, `GetWindowRect`, DWM frame bounds, WGC items, the
  picker's result, the saved toolbar position), **WPF lays out in 1/96 inch**. Never set
  `Window.Left` / `Top` (they are read in the scale of whichever monitor the window is on);
  place windows with `DesktopPlacement`, which works in pixels. The engine still maps between
  virtualized and physical coordinates (`MonitorInfo.VirtualToPhysical`,
  `DesktopPhysicalToVirtual`): a no-op in the app, needed by hosts that are not DPI aware.
- **Text rendering follows the scale** (`TextClarity`): fitted to the pixels at 100 %, the
  font's own widths from 125 %. Do not set `TextOptions.TextFormattingMode` in views.
- **Fonts follow the language** (`UiFonts`): Malgun Gothic lacks the simplified Chinese
  characters, so Chinese puts its own font first. A new language needs a look at that list.
- **Korean text that can wrap goes into `Controls.WordWrapText`**: WPF breaks Korean inside words.
- **The region selector is one window per monitor**, never one spanning window: a window is
  drawn in the scale of a single monitor, so a spanning overlay fits only one of two
  differently scaled ones. A drag that crosses monitors is tracked by the session and
  recorded as a desktop rectangle (`RegionSelectionResult.DeviceName == null`).
- **System backdrop (Mica / Acrylic).** DWM shows the material only for the *active* window;
  an inactive one gets a flat color. That is the intended Windows behavior — do not force the
  frame active. A backdrop type set before the window is on screen is not composed until the
  window is resized, so `WindowBackdrop` sets it again after the first render
  (through "none": setting the same value is ignored). Windows need `WindowStyle="None"`
  (otherwise DWM also draws its own caption buttons) and a transparent composition background.
- **Flyout tint.** The tint over acrylic (`AcrylicTintFillColorBrush`) has to keep text readable
  by itself: Windows does not always blur what is behind the window, and nothing tells the app
  (tested for the worst case, black or white right behind it).
- **Software rendering.** With no display attached to the GPU, hardware-rendered WPF windows
  come up blank; `RenderModeHelper` detects that and switches to software rendering (the
  backdrop is then off and surfaces use solid colors).
- **The MP4 muxer crashes in `av_write_trailer` when no packet was written** (access violation,
  not catchable). `FFmpegFileContainer.Complete` skips the trailer for an empty MOV-family file.
- **The minimum NVIDIA driver is set by the FFmpeg build**, not by this code: it follows the
  NVIDIA codec SDK headers FFmpeg was compiled with (FFmpeg 8.1 → driver 570.0). The READMEs
  state it, and a test compares them with the value inside the shipped `avcodec` DLL — update
  both READMEs whenever the FFmpeg build changes.
- **NVENC rate control uses the `rc` option**; the older boolean `cbr` option does not exist
  for AV1. The "Bitrate" mode is `vbr` capped at the bitrate, not `cbr`: in constant-bitrate
  mode the H.264 encoder pads every frame up to the rate (whatever `cbr_padding` says), so a
  still desktop cost the full bitrate — measured 4.0 Mbps against 0.17.
- **`tune zerolatency` on libx264 / libx265 is about crash safety, not latency.** Without it
  the encoder holds a dozen frames back; with a still screen (one keep-alive frame a second)
  those are a dozen seconds missing from the file after a crash. H.264 on NVENC is limited to 4096 px width — wider captures (all
  displays) fall back automatically.
- **Hardware encoders are probed by really opening them** (`HardwareEncoders.Detect`, in the
  background at start-up); availability is machine dependent, so every path keeps its software
  fallback. Quick Sync and AMF paths exist but have had far less real-hardware testing than NVENC.
- **Ask `HardwareEncoders` with the rate control** (`GetBest(codec, rateControl)`): which encoder
  is used depends on it, and what the settings show has to be what the recording does.
- **The shortcuts work while a message is up.** Bring the recording service into its final state
  first, then show the message: another recording may already have started when it is closed.
- **A low-level mouse hook must live on its own thread** with nothing else to do
  (`ClickHighlightService`): Windows calls it synchronously for every mouse event in the system.
- **WPF resource URIs**: use `pack://application:,,,/ScreenRecorder;component/...` — the short
  form resolves against the entry assembly and breaks under a test host.
- **No default playback device = no system sound.** Loopback capture needs a render endpoint;
  without one the recording is silent (the level meter stays empty) — an environment state,
  not a failure. `EncoderHarness --audio-probe` tells.
- **A selection that spans monitors is drawn by several overlay windows.** Each draws the
  outline of the *whole* rectangle clipped to its own part; drawing the outline of its part
  would put a line on the seam between the monitors.
- **WASAPI capture restart** (device change) must not block the audio callback thread; restart
  is serialized by an init gate. A capture that stops with an error or cannot be started is
  opened again *after a pause* (`DelayedRetry`): a format change invalidates the stream without
  any device notification following, and right then the device often cannot be opened yet.
- **winget submission needs the maintainer's fork of `winget-pkgs` to be syncable.** The
  release workflow's winget job first syncs that fork with upstream; when upstream changed a
  workflow file, GitHub refuses the sync unless `WINGET_TOKEN` has the `workflow` scope
  (besides `public_repo`). Symptom: the Release is published but the `winget` job fails with
  "refusing to allow a Personal Access Token to create or update workflow". Fix the token (or
  sync the fork by hand), then re-run only the failed job.
- **Minimized windows cannot be captured** (Windows delivers no frames for them): they are
  left out of the window list, and a window minimized while it is recorded freezes on its
  last picture. A window that is closed ends the recording with a message. A picked window is
  looked up again right before the engine starts: gone, hidden or minimized means a message,
  never a recording of whatever is on the screen in its place.
- **Tooltips and menus are windows of their own** and are kept out of recordings by
  `CaptureExclusionService` when they open; a new toast or dialog has to be registered there
  (`DialogService`). The click ring is the exception: it has to be recorded.
- **List controls write null through a two-way binding when their list is replaced**, even in a
  flyout closed long ago. Bind such a selection to a view model property that ignores null
  (`SelectedSystemAudioDevice`), and never overwrite a stored choice because it is not offered
  at the moment (`SelectedVideoCodec`).
- **AMD's H.265 encoder hangs on very narrow pictures** (128 px) and takes the graphics driver
  with it: `HardwareEncoders.IsSafeSize` keeps such sizes in software. Never try it on hardware.
- **winget / installer.** The installer must support silent install (`/S`), keep the ARP values
  `DisplayName=ScreenRecorder`, `Publisher=kimhwan`, and remove the legacy MSI
  (`{EF13AAC9-A649-43B9-9215-11278B23B107}`) in `.onInit`; the manifest carries
  `AppsAndFeaturesEntries` for correlation. Releases are unsigned for now (code signing deferred).
  `/S` never starts the app (winget); only `/UPDATE` does.
- **The installer runs elevated; nothing it starts may inherit that.** The app is started
  through `explorer.exe` (`LaunchApp`), from the finish page and after an update alike. For
  the same reason the "updated" notification is not a command-line flag: the app compares its
  version with `AppSettings.LastRunVersion`.
- **The installer asks the app to quit before it kills it**: it sets the `ScreenRecorder.Quit`
  event (`App.QuitEventName`), waits for the single-instance mutex to go, and only then uses
  `taskkill` — without `/T`, which would also end programs the app merely started. Killed
  outright, a running recording is not finalized. A test keeps the names in Setup.nsi and the
  app in step.

## Self-update

`UpdateService` looks at the newest published release through the address that always leads
there (`…/releases/latest/download/update.json` + `.sig` — no API, no rate limit), verifies
the manifest's signature (`UpdateVerifier`: ECDSA P-256, public keys from
`Installers\update-keys\*.pub` built into the app), downloads the installer the manifest names
and checks size and SHA-256, then starts it with `/UPDATE` and the app closes. The installer
waits for the app, shows only its progress page, and starts the app again.

- **The signature is the only thing between a swapped download and a program running with
  administrator rights** (the installer is not code-signed). Never add a way around a failed
  verification, and never run a file that was closed after it was checked (`VerifiedInstaller`
  keeps it open).
- **Keys.** `Installers\new-update-key.ps1` creates the key pair: the public key is committed,
  the private key goes straight into the repository secret `UPDATE_SIGNING_KEY` and exists
  nowhere else — lose it and installed copies cannot update, hence the optional reserve key
  (`-ReserveKeyFile`). A key is replaced by first shipping a version that also knows the new
  public key, signed with the old one — so the new private key goes into another secret
  (`-SecretName`; the script refuses to overwrite the one in use) until `release.yml` is switched
  over to it. Without any `.pub` file the build offers no updates
  (`IUpdateService.IsSupported`) and the workflow signs nothing.
- **Nothing is installed while a recording is under way** — checked before the download and
  again before the installer is started (the shortcuts work whatever window is open).
- **Per-machine install = one Windows permission prompt per update.** Declining it is a
  cancellation, not an error; the app stays open.
- **The portable copy** only gets the notification and the download page.
- Not verifiable by tests here: the round trip through the real installer (permission prompt,
  files replaced, app restarted). Check it by hand when Setup.nsi's update mode changes — build
  two versions with a test key (`-p:UpdateTestKey=<file.pub>`).

## Conventions

- Match the surrounding file. Comments say *why* (a constraint, a trap, a measured fact), in
  English, and never describe history or other projects.
- User-visible text lives in `Properties\Resources.resx` + `Resources.ko-KR.resx` +
  `Resources.zh-CN.resx` (+ the Designer file); tests check that all languages have the same keys and placeholders.
- Colors and brushes are theme tokens (`DynamicResource`), never literals in views; the three
  token dictionaries must define the same keys (tested).
- Two READMEs, `README.md` (EN) and `README-ko.md` (KO): keep them in sync.
- GPL-3.0. Versioning: tags `MAJOR.MINOR.PATCH`; the assembly version is stamped from
  `-p:Version` at release.
