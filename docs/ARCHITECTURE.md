# Architecture

This document describes how **WSL Container Desktop** is put together, for contributors. It
covers the layer boundaries, the key runtime services, and a few non-obvious design decisions.

> User-facing setup and features live in the top-level `README.md`. This document is for people
> changing the code.

---

## Overview

WSL Container Desktop is a native **WinUI 3 / .NET 10** desktop app that manages:

- **WSL containers** via the `wslc.exe` CLI (WSL/wslc 3.1 or later),
- a single-node **Kubernetes (k3s)** cluster hosted inside a WSL distro, and
- **container registries** (Docker Hub, generic, and Azure Container Registry).

It is a packaged (MSIX) app that minimizes to the system tray and can start at sign-in.

The app follows **MVVM** with constructor **dependency injection**
(`Microsoft.Extensions.DependencyInjection`). There is no business logic in the views; pages are
thin and bind to view models, which call services.

```
Views (XAML + code-behind)      Pages, dialogs, and small UserControls. No business logic.
        |  binds to
ViewModels (CommunityToolkit)   Observable state + [RelayCommand]s. Orchestrate services.
        |  calls
Services                        All I/O: process execution, settings, registries, k3s, Azure.
        |  shells out to
External processes              wslc.exe, wsl.exe, az, curl | k3s installer.
```

Supporting layers: **Models** (DTOs, parsers, and simple state records), **Helpers**
(converters, native interop, formatting, `UiSafe`), and **Tray** (Win32 notify-icon).

---

## Project layout

| Folder | Contents |
|--------|----------|
| `Services/` | All I/O and orchestration services (see below). |
| `ViewModels/` | One view model per page, plus row/detail view models. |
| `Views/` | Pages and their code-behind. `Views/Controls/` holds extracted `UserControl`s. |
| `Dialogs/` | `ContentDialog` subclasses built in code (Run, Pull, Build, Apply YAML, …). |
| `Models/` | Data holders, `kubectl`/`wslc` JSON parsers, option builders. |
| `Helpers/` | Value converters, `NativeMethods` (P/Invoke), formatting, `UiSafe`. |
| `Tray/` | System-tray icon and its status-driven icon rendering. |

---

## Application startup

`Program.cs` is a custom entry point (the XAML-generated `Main` is disabled via
`DISABLE_XAML_GENERATED_MAIN`). It:

1. enforces a **single running instance** using `AppInstance` key registration and redirects a
   second launch's activation to the primary instance, then exits;
2. starts the WinUI application.

`App.xaml.cs`:

- builds the DI container in `ConfigureServices()` (constructed on the UI thread);
- installs global exception handlers (`UnhandledException`, `AppDomain.UnhandledException`,
  `TaskScheduler.UnobservedTaskException`) that route to the logger;
- in `OnLaunched`, resolves the `StatusMonitor`, wires the tray, creates the main window, and
  either shows it or hides it to the tray (honoring the *Start minimized* setting and detecting
  launch-at-sign-in via the `StartupTask` activation kind);
- performs the initial WSL/wslc requirement check, starts the `EngineEventStream`, and attaches the
  `ActivityLog` before background health/restart/autostart services subscribe to monitor updates;
- disposes the DI container on exit so `IDisposable` singletons are torn down.

---

## Key services

### Foundry Local standalone integration

Foundry is a separate local inference provider, not an Ollama container backend.
Its explicitly configured endpoint and model must remain independent of OpenAI,
Azure and Ollama settings and credentials. Standalone runtime ownership must not
depend on WSLC engine state, container labels, mounts or GPU create flags.
The existing assistant service still owns approval, original validated action
closures, sanitized journals, conversation isolation and cancellation outcomes.
Positive capability observations remain required for tool-enabled chat.

The revised product direction uses an external REST host and app-guided,
explicitly confirmed standalone installation/initial-model setup. It does not
introduce a Foundry native SDK into the WinUI process or an app-owned inference
broker. Read-only CLI status and `/v1/models` are distinct from
inference and explicit CLI load/unload. Legacy GET mutation routes are not used
by the selected 0.10.3 adapter. Catalog device/provider fields are target
hints, not observed hardware support. Acquisition is not enabled without
authoritative version, publication-date and license evidence.

`FoundryLocalSetupService` now exposes separately confirmed **runtime-only**
registration. A compiled package allowlist pins the inspected Microsoft MSIX and
prerequisite archive; `FoundryLocalDownloader` streams bounded, hash-verified
payloads into `ApplicationData.Current.LocalCacheFolder.Path`, extracts only the
exact prerequisite APPX, and rehashes retained cache before offline reuse.
`FoundryLocalInstaller` runs fixed read-only preflight and deployment scripts
through `ProcessExecutor` without starting Foundry. Existing Foundry installations
block replacement; newer Microsoft VCLibs are preserved. Cancellation is not rollback.
No model/EP download, native-initialization claim or automatic runtime start is
implied by package registration.

`FoundryLocalModelArtifacts` stages one compiled, audited CPU variant through
exact-origin conditional HTTPS requests, with per-file receipts and offline
rehash. Settings/setup own explicit consent and cancellation. This preparation
does not itself invoke the CLI or claim load readiness.
`FoundryLocalInitialSetupService` composes this with `FoundryLocalModelRegistration`
using the real scanner layout, an owned cache leaf and a `download.tmp` sentinel.
One original approval covers runtime installation if missing, model terms,
registration, conditional daemon start and exact CLI load plus synthetic readiness.
Only successful preparation updates Foundry-specific settings. Failures retain
partial resources; no shared server is automatically stopped or adopted.
`FoundryLocalStandaloneRuntimeService` binds loaded-model evidence to the CLI
load/completion and process/start identity, not identical pre/post model lists.
The observed unversioned catalog ID maps only to the pinned canonical CPU v4 ID.

Foundry 0.10.3 catalog listing requires network even with cached files. Daemon
startup may acquire Microsoft-selected EPs through Windows; these vendor-managed
components are disclosed, not chosen/pinned/audited by this app. The app's audit
gates remain on the runtime/prerequisite/model payloads it selects and downloads.

See [Foundry standalone scope and compatibility](FOUNDRY-LOCAL.md) for pinned
installer research, external-host memory ownership, the real standalone CPU
exercise and the remaining signed app-MSIX/hardware evidence gaps.

### Owned local AI runtime (`LocalAiSetupService`)

Ollama container lifecycle is separate from native providers and capability observation.
Setup serializes with removal, resolves discovery names to full inspected IDs, and requires
managed/operation labels plus a matching labelled model-volume snapshot and exact loopback
API binding. New setup pulls `ollama/ollama:latest` only when no usable cached image exists (after
the capability preflight, before any resource is created), then creates from the cached image ID
with `--pull never` (or without the flag when create definitively lacks it; a content ID cannot be
fetched from a registry, so there is still no implicit download). Pull progress is reported per
layer by `ImagePullProgress`, since redirected `wslc pull` output has no byte counts. Shared create-help
tri-state capabilities select GPU or definitive unsupported CPU before any mutation.
Create/verify/start is not retried through another backend on failure.

Only a current-operation labelled container can be automatically cleaned up, by immutable ID,
under a bounded recovery token. Existing/unrelated resources and all model data are retained.
Volume deletion by mutable name has no atomic ownership guarantee in WSLC, so runtime removal
returns separate runtime/data outcomes and explicitly reports unfulfilled model deletion.
`LocalRuntimeResourceState` can be reused by native runtimes; container labels, mounts and GPU
creation rules must not leak into a Foundry adapter. Capability caches are invalidated before
owned changes and after completion/failure. Running/created is not model or tool readiness.
See `AI-CONTRACT-TESTS.md` for regression coverage, preparation policy and recovery limitations.

### Process execution (`ProcessExecutor`, `ProcessRunner`, `WslRootShell`)

Every external command goes through a **single** helper, `ProcessExecutor.RunAsync`, which owns
process start, UTF-8 output draining, optional stdin, an optional streaming callback, an optional
timeout, and cancel/timeout process-tree kill. Callers only build a `ProcessStartInfo`:

- `ProcessRunner` wraps `wslc.exe` for container/image/volume/network operations.
  `RunNonInteractiveAsync` (prunes and deletes) redirects stdin and closes it immediately, bounds the
  call with `MutationTimeout`, and reports a successful exit whose output is only a `[y/N]` prompt as
  a failure — a declined WSLC confirmation exits 0 without changing anything. Other wslc calls keep
  their console stdin. Every `ProcessRunner` child joins `ChildProcessJob.Shared`, a kill-on-close
  Job object whose handle lives until the app exits, so a hung wslc cannot outlive the app. Other
  `ProcessExecutor` callers (installers, `az`, devcontainer host commands) opt out, since they may
  legitimately leave processes running.
- `WslRootShell` wraps `wsl.exe -u root -e sh -c "…"` for all k3s operations, and centralizes
  **shell-argument escaping** (`ShellEscape`, `SafeKind`, `NsSelector`, `NsArg`).
- `AzureCliService` builds its own `ProcessStartInfo` for `az` (with a default timeout).

Long-lived child processes (streaming `logs -f`, `wslc events`, `kubectl port-forward`, and the k3s
keep-alive session) are **not** run through `ProcessExecutor`; they are owned by `LogStreamer`,
`EngineEventStream`, `PortForwardManager` and `KubernetesKeepAlive` respectively, which hold the
`Process` and tear it down on stop/dispose.

The app now gates on WSL/wslc **3.1** and treats commands/flags advertised by that help as the
baseline, not as optional probes. Code directly uses native `restart`, `stop -t/-s`,
run/create `--stop-timeout`, structured `--mount`, `network connect`/`disconnect`, pull/push
`--all-tags`, `images --digests`, `list`/`inspect --size`, `logs --timestamps`,
`container cp --follow-link --quiet`, and `save`/`load`/`import`/`export`/`attach`. The service
layer also accepts `images --all` and `logs --details`, but the UI does not offer them: intermediate
layers and the (usually empty) log details are not useful to people using the app.
`IWslcCapabilitiesService` is only for future features beyond that baseline (currently
run/create `--health-start-interval`) and must never reintroduce 2.9.x-style fallbacks.

Image builds use folder-based contexts and Dockerfile paths. The dialog and service reject
the stdin sentinel `-` for either input; the app has no build-input stream to supply.
Single-target `start` and `container cp` remain supported by WSLC 3.1; batch start,
the top-level `cp` alias, and stdin builds do not require new app workflows.

**Secrets never touch a command line.** Registry logins use `wslc login --password-stdin` and the
token/password is written to stdin. ACR tokens obtained from `az acr login --expose-token` live
only in memory and are never logged.

### Kubernetes (`KubernetesService` facade + collaborators)

`KubernetesService` implements `IKubernetesService` but is a thin **facade**. The work is split
into cohesive collaborators over the shared `WslRootShell`:

- `K8sInstaller` — install/upgrade/uninstall/start/stop and version resolution.
- `K8sResourceClient` — status probes, resource list queries, single-object actions, `apply`.
- `PortForwardManager` — the lifecycle of `kubectl port-forward` sessions.
- `KubernetesKeepAlive` — the one idle WSL session that keeps the k3s distribution running while the
  app runs (below).
- `K8sManifestSanitizer` — a pure function that strips server-managed fields so a live
  `kubectl get -o yaml` can be re-applied.
- `K8sStatusProtocol` — the marker protocol (below).
- `K8sFooterProbePolicy` and `K8sKeepAlivePolicy` — pure rules for what background status may
  launch and which distribution is kept running.

k3s is the only feature that needs a WSL **distribution**: WSL containers (wslc) run in their own
VM. `WslDistroInventory` reads the user's registered distros from the `HKCU\…\Lxss` registry key
(language-neutral, and it doesn't launch `wsl.exe`): name, WSL 2 (`Flags & 0x8`,
`LXSS_DISTRO_FLAGS_VM_MODE`; the `Version` value is the storage layout, not WSL 1/2) and whether it
is `DefaultDistribution`. `KubernetesHostCheck` picks the host the same way `wsl.exe` does (the
pinned `WslDistro`, else the default) and rejects it when it is missing, WSL 1, or owned by another
tool (`docker-desktop*`, `rancher-desktop*`, `podman-*`). Then `K8sResourceClient` reports
`ClusterState.NoDistribution` with a `KubernetesHostProblem` without probing, and the Kubernetes page
hides Install and explains the fix. If the registry can't be read, the page's status check still
probes, but the background footer check doesn't.
`KubernetesViewModel` pins `WslDistro` to the host after a successful install, or when it first sees
an existing cluster. This means a later change of WSL's default distribution can't orphan the cluster.
The pin therefore means "k3s was seen installed here": a successful uninstall from the app clears it,
and a probe that finds k3s missing is remembered for the session.
`K8sInstaller` checks that PID 1 is systemd before downloading the installer.

**Background status must not repeatedly start a distribution (issue #126).** Repeated WSL cold
starts reset the display and sleep idle timers in the controlled reproduction. WSLg starts were
correlated, but the particular startup component resetting the timer was not isolated. v2.0.0
polled the footer status about every 16.5 s, just past WSL's default 15 s `instanceIdleTimeout`, so
every poll cold-started the default distribution, and the display never turned off. The footer status
(`KubernetesService.GetFooterStatusAsync`) now follows `K8sFooterProbePolicy`:

- It only checks the pinned distribution, so users who never installed k3s get no background WSL
  activity. A cluster the user stopped from the app is reported Stopped without launching anything.
- Only while a held session exists, it asks `IWslSystemService.GetRunningDistributionsAsync` (`wsl --list --running --quiet`, which
  starts nothing), and runs the probe (`K8sResourceClient.ProbeFooterAsync`) only when the
  distribution is running **and** `KubernetesKeepAlive` holds it.
- Otherwise it reports Unknown, NotInstalled or Stopped without launching anything. Stopped carries
  `DistroStopped` when the running list confirms the distribution isn't running, or `NotKeptRunning`
  when the app has no session holding it. No running-list command is needed in the latter case.

The probe needs the keep-alive's session, not just a running distribution. WSL's idle timer fires
15–16 s after a distribution's last session ends, so one that nothing holds can stop between the
running check and the probe, and the probe then starts it again; a poll whose period is close to that
timeout keeps landing in the gap. Never add a periodic background command that runs inside a
distribution the app doesn't hold.

The hold check and a separate WSL command are not atomic against an external `wsl --shutdown`.
An already admitted command can race that shutdown. The session's reference identity is checked
before and after each status probe; session loss invalidates its result and stops subsequent
startup checks, without automatic hold acquisition or retries.

**Keeping k3s running while the app runs.** WSL keeps a distribution up only while a WSL session is
open; systemd services such as k3s don't count, per Microsoft's systemd documentation. It stops the
distribution `instanceIdleTimeout` (15 s by default) after the last session ends, and k3s and its pods
stop with it.

- `KubernetesKeepAlive` holds one idle session, `sh -c 'exec cat >/dev/null'`, into the distribution
  chosen by `K8sKeepAlivePolicy`: the pinned one, unless `KubernetesStoppedByUser` is set or k3s was
  found missing.
- The app keeps the session's stdin open and never writes to it. When the app exits, normally or not,
  `cat` reads end-of-file and the session ends; the process is also in `ChildProcessJob`. After that,
  WSL's normal idle shutdown applies, exactly as for a k3s install made by hand. Users who want k3s
  independent of the app set `instanceIdleTimeout=-1` themselves; the app changes no WSL or Windows
  configuration.
- `IKubernetesService.SyncKeepAliveAsync` runs at launch; deliberate discovery and Start synchronize
  the hold inside the lifecycle owner, never from a poll. After it newly holds a distribution, one state-only probe
  (`K8sStatusProtocol.BuildStateProbeScript`) confirms k3s is still installed. The session has just
  started the distribution, so this starts nothing more.
- If k3s was removed outside the app, or the footer later finds it missing, the session is released.
  Releasing never starts anything, so it is safe from a poll.
- Nothing restarts the session after an unexpected exit (`wsl --shutdown`, a WSL update), so it can
  never become a boot loop. Start, the page, or the next launch restores it.
- The facade's `StartAsync`/`StopAsync`, also used by the assistant's cluster tools, update
  `KubernetesStoppedByUser`. A successful install or uninstall clears it, and so does going back to
  WSL's default distribution from the page.
- `KubernetesService.GetStatusAsync` doesn't start the distribution of a cluster the user stopped,
  because k3s's service starts whenever its distribution boots: with `KubernetesStoppedByUser` set,
  it reports Stopped unless WSL reports the distribution already running. When a status check does
  find k3s running or starting (something else booted the distribution and the service started with
  it), the flag is cleared and the keep-alive synced, so the page never shows a running cluster the
  app won't keep running, and Start is never hidden while it is stopped. Background checks never
  change the flag.
- Holding one session doesn't block display-off or sleep: only repeated distribution starts did.

**Lifecycle ownership.** `K8sClusterLifecycle` serializes status I/O, Start/Stop, install/upgrade/
uninstall, host selection, and keep-alive synchronization with an async semaphore. A revision
invalidates observations queued before or during a lifecycle change. A Stop cannot complete and
then be undone by an older status response; failed/canceled Stop retains no-auto-start intent and
releases the hold. Shutdown also fences late hold acquisition. Footer checks do not wait behind
lifecycle work: they report an operation in progress so the shared container monitor keeps polling.
Automatic assistant tool discovery uses `ObserveStatusAsync`, not boot-capable discovery.

Lifecycle changes cancel the active observation before waiting for the gate, and pending changes
prevent new observations from overtaking them. The observation keeps the gate until its process
cleanup and cancellation callbacks finish; caller cancellation still propagates, while superseded
observations report Unknown. Detailed, footer, and state-only probes have a 30-second process
timeout through `ProcessExecutor` (no retry); install and upgrade commands retain their existing
execution policy. Read-only cancellation does not terminate the separately owned keep-alive.
Probe output must contain a recognized whole-line state marker and the command must succeed.
A failed node query after a Running marker reports Unknown with the service evidence and error,
not a healthy cluster. Unknown discovery leaves Stop intent, the host pin, and the hold untouched.

**Starting state.** Right after the distribution boots, `systemctl is-active k3s` reports `activating`
for several seconds. The probe emits `@@STATE=starting`, which becomes `ClusterState.Starting`. The
footer shows it. While the page is visible it re-checks after 2 s, backing off to every 10 s, until
k3s is up, the held session ends, or the page is left. `K8sStartupWatcher` uses observation-only
status and rechecks visibility after its delay. Losing the hold stops watching and shows a message
to Refresh or Start explicitly. Canceling detaches the watcher immediately; its old continuation
cannot clear a replacement or publish stale state. Page-visit and refresh revisions also reject
late initialization results after navigation. Resource polling stops when the hold is lost.

### Engine events (`EngineEventStream`, `WslcEventParser`, `ActivityLog`)

`EngineEventStream` owns the long-lived `wslc events` process. The command is text-only in 3.0.1,
so `WslcEventParser` parses lines shaped like:

```text
<RFC3339 timestamp> <Type> <Action> <ActorID> (key=value, key=value)
```

Attributes are split only on `, ` followed by another key, so values may contain spaces or angle
brackets. Malformed lines are skipped with debug logging. Events are delivered on the UI thread via
the captured `DispatcherQueue`, stored in a 500-entry in-memory ring buffer, and de-duplicated by a
stable key (`timestamp|type|action|actor|attributes`).

The parser retains coverage for recorded 3.0.1 and 3.0.2 text formats; this does not relax the
application's WSL 3.1 minimum. JSON event output was added in 3.0.2, but the app continues using
the established text parser. Historical differences that matter:

- 3.0.2 adds container `health_status: <state>` events, whose action contains a space. The parser
  accepts a `word: value` action and normalizes it, and `EngineEventActivity` maps it to a
  `ContainerHealth` entry; an `unhealthy` state is shown as an error. 3.0.1 never emits these.
- 3.0.1 reports an exit as one `stop` carrying `exitCode`. 3.0.2 reports it as `die` with `exitCode`,
  followed, for a user stop, by a `stop` without one at the same time. `EngineEventActivity` drops
  that extra `stop` (or replaces it if it arrived first), so each stop shows once in Activity. A
  `stop` that carries an exit code is never dropped.
- 3.0.2 timestamps have nine fractional digits and use `Z` for UTC; `DateTimeOffset` parses both forms.

When the stream exits, it reconnects with exponential backoff from 1 to 30 seconds. After the first
event, reconnects pass `--since <last-event-unix-seconds>` and rely on the stable-key de-dup set to
avoid replay duplicates. Settings or requirement changes kill the current process so the next loop
uses the new executable or waits for the gate to become `Ok`.

Events complement polling; they are **not** health truth. `StatusMonitor` debounces container and
network events into a refresh request, and it lengthens its ordinary poll interval while the event
stream is connected, but container state, native health and k8s status still come from the monitor's
poll snapshots. Exit toasts are decided only by the poll-snapshot diff (which skips removed
containers and self-initiated stops); events merely make that diff run sooner. `ActivityLog` records
parsed engine events, and falls back to snapshot-diff container entries only while the stream is
disconnected, into
`activity.json`; the Activity page can seed the last hour through `wslc events --since/--until`,
filter/search by category, show live connection state, pause display updates and clear the persisted
timeline.

### Status polling (`StatusMonitor`)

A **single** background poller is the source of truth for engine and cluster health, so the tray,
the status bar, and every page observe one stream instead of polling independently. It:

- consults `WslRequirementService` first and publishes a gated/down engine snapshot instead of
  polling `wslc` while the 3.1 requirement is not satisfied,
- polls the container engine on the configured cadence (slower while `EngineEventStream` is
  connected, with event-triggered refreshes in between), and the k3s footer status only while the
  window is viewable (see below). The footer status never starts a WSL distribution (see
  *Kubernetes*),
- raises `StatusChanged` / `K8sStatusChanged` **on the UI thread** (via the captured
  `DispatcherQueue`),
- compares consecutive snapshots to emit toast notifications for engine up/down transitions
  and for containers that stopped running (via `INotificationService`), and
- periodically refreshes Azure ACR tokens in the background.

Because it needs the UI `DispatcherQueue`, it is registered with a DI **factory** that captures
`DispatcherQueue.GetForCurrentThread()`; it is first resolved from `OnLaunched` on the UI thread.

### UI-only polling and window visibility (`IWindowVisibility`)

The app usually sits in the tray, so polling that only feeds visible UI must stop when nobody can
see it.

- `WindowVisibility` combines the main window's state with the display's power state.
  - The window state is shown/hidden and minimized, which `MainWindow` republishes on every
    `AppWindow.Changed` (restoring from minimized raises only size and position changes).
  - The display state comes from Windows App SDK `PowerManager.DisplayStatus`.
  - It starts not viewable, because the app can start in the tray.
- These wait on `WhenViewableAsync` before each iteration, and resume as soon as the window is
  visible again: Dashboard and container-detail stats, Kubernetes resource polling, the Kubernetes
  startup re-check, and `StatusMonitor`'s k3s footer check.
- `KubernetesViewModel` is a singleton, so leaving the page calls `Deactivate`, and the resource
  poller and the startup re-check only start while the page is open. An install, start or status
  check that finishes after the user has left can't leave them running for a page nobody is on.
- Work that enforces behavior is never paused: the engine poll (tray, notifications, health
  observations), the event stream, the health and restart watchdogs, container autostart, log
  streams, port-forwards and the k3s keep-alive.

### Notifications (`NotificationService`)

Wraps the Windows App SDK `AppNotificationManager` (available because the app has package
identity) to raise toasts for noteworthy events: image pull/build completion or failure,
container-stopped, and engine down/recovered. Toasts carry a `page` argument so a click routes
back into the app and navigates the relevant page (`App` handles both live `NotificationInvoked`
clicks and cold-start `AppNotification` activation). Every toast respects the Settings toggles —
a master *Show notifications* switch plus per-category switches — so notifications can be globally
muted (also from the tray menu).

The **tray** menu is status-driven: it shows the live running-container count, per-container quick
start/stop actions, and a *Mute notifications* toggle.

The tray's hidden top-level window also answers Windows' close requests. `WM_QUERYENDSESSION`
(sign-out, shutdown, and Restart Manager / MSIX servicing during an app update) marks the app as
exiting so close-to-tray no longer vetoes `AppWindow.Closing`; `WM_ENDSESSION` with `wParam` true
queues the normal `ExitApplication` cleanup (it cannot run synchronously because it destroys the
window handling the message), and `false` (cancelled) clears the flag. Without this, servicing
waited ~40 seconds, logged an application hang, and terminated the process without cleanup.

### Flag help (`FlagHelp`, `InfoTip`)

Every option whose effect is not obvious from its label — typically one that maps to an engine flag
or a non-obvious engine concept — has one entry in `Helpers/FlagHelp.cs` (title, flag, plain-language text) and is shown through
`Views/Controls/InfoTip`: an (i) button whose tooltip gives the text on hover and whose flyout gives
the title, flag and text on click or Enter. Code-built dialogs use `InfoTip.Header(...)` for field
headers. Buttons (including toggle and drop-down buttons) never get a separate (i): they show the
title, flag and text in their own rich hover tooltip. Self-explanatory fields (name, ports,
environment, volumes, command, tag) get no help. Controls are only offered when they are useful:
actions that cannot work in the current state (for example Kill or Attach on a stopped container,
or opening a port that is not published) are hidden rather than left as no-ops.
Keep wording accurate to the engine's help output and to what the app actually passes.

### Settings (`SettingsService`)

Plain-JSON settings persisted to `settings.json` under the app's local data folder. **No
credentials are stored** — only registry host/username metadata; the actual login is delegated to
the engine's credential store. Corrupt settings never crash the app (they fall back to defaults
and log a warning).

### In-app updates (`AppUpdateService`, `AppUpdateViewModel`)

On launch (unless *Check for updates when the app starts* is off) the app asks the GitHub API for
the repository's latest release, retrying a failed check after 1, 5 and 20 minutes (the network is
often not up yet at sign-in). `AppUpdateReleaseParser` accepts only a non-draft, non-prerelease
`vX.Y.Z` tag with an uploaded `WSLContainerDesktop_X.Y.Z_<arch>.msix` asset whose download URL is
exactly that release's asset URL — the asset name the release workflow produces is therefore a
contract. A newer release opens the `InfoBar` at the top of `MainWindow` and raises a toast whose
**Update now** button activates with action `update`.

Installing is deliberately paranoid, because the result goes to the package installer:

1. **Download** to `LocalCacheFolder\Updates` (the real path, since the deployment service reads
   it) with a dedicated `HttpClient`; the byte count must equal the size GitHub reports and, when
   the API publishes one, the SHA-256 digest must match (`AppUpdatePackageVerifier.DownloadAsync`).
   Meanwhile the app waits until it has run for 65 s, because Windows ignores
   `RegisterApplicationRestart` for younger processes. Waiting *before* verification means the
   verified file is installed immediately rather than sitting in a user-writable folder.
2. **Verify** (`AppUpdatePackageVerifier.Verify`, `MsixPackageInspector`): the MSIX manifest's
   `Identity` must have this package's name, publisher and architecture and exactly the advertised,
   strictly newer version; and the single signer of its `AppxSignature.p7x` — whose signature is
   checked with CryptoAPI — must have the same certificate (SHA-256 thumbprint) as the installed
   package's own `AppxSignature.p7x`. A development registration of loose files has no signature,
   so it can see updates but not install them. Because of this pin, rotating the signing
   certificate ends automatic updates for existing installs (see `build/README-signing.md`); a
   list of accepted thumbprints would not help, since Windows also refuses a self-signed package
   until the user has trusted its exact certificate.
3. **Install**: write `pending-update.json`, register for restart, stop port-forwards,
   then `PackageManager.AddPackageAsync(..., ForceApplicationShutdown)`. Windows closes the app,
   installs, and relaunches it. If the package manager refuses instead, the restart registration
   and marker are removed and the error is shown in the bar.
4. **Next launch**: `CompleteLaunch` reads the marker, reports success (or an update that did not
   finish) in the bar, forces the window visible, and deletes the downloaded files.

No new dependencies are involved: GitHub is queried with `HttpClient`, and signatures are read with
`crypt32.dll` rather than `System.Security.Cryptography.Pkcs`, which is not part of the shared
framework the app runs on.

The close → install → relaunch steps cannot be unit tested. `tools/update-e2e` builds a signed,
side-by-side test copy that checks a scratch repository, so the real path can be exercised on a
developer machine without touching the installed app; run it after changing the updater.

### WSL virtual machine (`WslSystemService`)

Host-level operations on the **WSL VM itself**, as opposed to the container engine, backing the
*WSL engine* page. It reads `.wslconfig` resource limits (`[wsl2]` memory/processors/swap), reports
platform info via `wsl --version` and the distro list via `wsl -l -v` (both run with `WSL_UTF8=1`
so `wsl.exe` emits UTF-8, not UTF-16LE), and shuts WSL down via `ShutdownWslAsync`
(`wsl --shutdown`). `wsl --update` installs an MSI from a non-elevated, windowless `wsl.exe`, so
Windows often defers its UAC prompt to a flashing taskbar shield. `WslUpdateElevation` supplies the
shared guidance text and, while the update runs, polls for the consent UI (`consent.exe`) so the
requirement gate and the WSL engine page can say when Windows is waiting for approval.
`wsl --version` prints a localized message (labels and even the colon vary by language), so
`WslVersionOutputParser` reads the WSL and kernel versions by position rather than by label.
`wsl -l -v`'s table, by contrast, has fixed English headers and state words in every language.
`WslDistroListParser` accepts a `wsl -l -v` row only when its last column is a
WSL version (1 or 2), so the header in any display language, and the prose `wsl.exe` prints (with a
non-zero exit) when no distro is installed, are never shown as distros. An empty list is reported as
"none installed" only when the Lxss registry agrees; otherwise the page says the list couldn't be
read. Note that a WSL `.vhdx` grows but never shrinks on its own; the reliable way to
reclaim space is pruning images/containers/volumes on the *Disk usage* page.
`GetRunningDistributionsAsync` runs `wsl --list --running --quiet` with a bounded timeout. It is the
only way background code may ask about a distribution, because unlike any command run inside one, it
starts nothing. It returns null when the list can't be read; callers treat that as "don't probe".

### WSL container requirement gate (`WslRequirementService`)

`WslRequirementService` is the hard gate for container-engine features. `WslcRequirements` defines
the minimum `Version(3, 0, 1, 0)` and the GA announcement link; `WslcVersionParser` accepts
`wslc N.N[.N[.N]]` or `container N.N[.N[.N]]` version output and normalizes missing build/revision
components to zero. A requirement snapshot is one of:

- `Ok(foundVersion)` — the configured executable exists, is allowed by policy, and is at least 3.1;
- `NotInstalled` — the configured `wslc.exe` path is empty or missing;
- `TooOld(foundVersion)` — the parsed version is below 3.1;
- `DisabledByPolicy` — `WslPolicyService` or the engine says WSL containers are disabled;
- `Unknown(diagnostic)` — the executable ran but could not be verified, or an I/O/access/process
  error prevented evaluation.

The initial re-check starts from `App.OnLaunched` on the UI thread; `StatusMonitor` publishes no
snapshot (and so no transition baseline) until that first evaluation completes. The service
re-evaluates when settings change (including the `wslc.exe` path), automatically with capped backoff
while not `Ok` (5 → 15 → 30 → 60 seconds for `Unknown`/`NotInstalled`, every 60 seconds for
`TooOld`/`DisabledByPolicy`), and the gate UI exposes explicit **Update WSL**
(`IWslSystemService.UpdateWslAsync(includePreRelease: false)`) and **Re-check** actions. `StatusMonitor`
listens for requirement changes and publishes a down/empty engine snapshot instead of polling
containers while the state is not `Ok`; `EngineEventStream` stops or waits while gated. `MainWindow`
uses `RequirementGateView` over gated pages and disables their nav items. Settings, WSL Engine and
Kubernetes remain reachable; Dashboard remains selectable as the landing surface for the gate, and
container-engine pages (Containers, Images, Volumes, Networks, Activity, Registries, Compose,
Dev Containers, Templates, Reclaim space and Endpoints) are blocked until the requirement is `Ok`.

### Enterprise WSL policy (`WslPolicyService`, `WslRegistryPolicyGuard`)

`RegistryWslPolicyRegistryReader` reads `HKLM\Software\Policies\WSL`. `AllowWSL` and
`AllowWSLContainer` are `REG_DWORD` values where absent or nonzero means allowed and `0` means
blocked. `WSLContainerRegistryAllowlist` is a subkey containing `REG_SZ` values; empty strings are
ignored, values are trimmed/deduplicated case-insensitively, and absent/empty means unrestricted.
Non-string values or registry read failures make the allowlist `Invalid`, which fails closed for
registry operations.

The policy service feeds three choke points:

- the requirement gate treats disabled WSL/WSL-container policy as `DisabledByPolicy`;
- `WslcService` pre-checks image references for run/create, pull and push (local `save`, `load`,
  `import` and `tag` are not checked because they contact no registry), including
  Docker Hub aliases (`docker.io`, `index.docker.io`, `registry-1.docker.io`);
- image builds are refused whenever an allowlist is configured or invalid, because `wslc build`
  cannot prove every registry contacted by the Dockerfile is allowed. The Images page disables its
  Build action accordingly, and Compose build reconciliation returns the same blocker before
  mutating workloads.

`CommandErrorText.Friendly` maps engine policy errors into the same user-facing language:
"WSL container is disabled by the computer policy", invalid allowlist text, and registry-blocked
messages are replaced with administrator/action guidance rather than surfacing raw engine output.
The Registries page shows the current allowlist or invalid-policy banner.

### WSL container system info and settings file

`WslcService.GetSystemInfoAsync` runs `wslc system info --format json` without session scoping and
deserializes the client and server model (`WslcSystemInfo`): client/version/platform fields,
`Client.SettingsFile`, server session-manager version and active sessions. The WSL Engine page
uses the active sessions to populate its session list and per-action choices. Scoped
`ProcessRunner` instances prepend `--session <name>` for explicitly captured targets; version,
settings and system-info diagnostics remain unscoped. The background `EngineEventStream` follows
the Default CLI session. Storage-path changes explicitly target and, when requested, restart the
Default CLI session. `AiDiagnosticsService`
adds the sanitized model to diagnosis evidence,
and the assistant tool catalog exposes the same read-only data as `engine_system_info`;
`WslcSystemInfo.Sanitized` replaces the user's profile prefix in `SettingsFile` with
`%USERPROFILE%`.

`WslcSettingsFileService` reads the settings path from `system info` (`Client.SettingsFile`) and
falls back to `%LOCALAPPDATA%\wslc\settings.yaml` only when system info is unavailable. It parses
plain YAML scalars for `session.storagePath`, `session.cpuCount`, `session.memorySize`,
`session.maxStorageSize`, `session.defaultBindingAddress` and top-level `credentialStore`.
Changing container storage validates that the chosen directory exists, is a directory and is empty,
then edits only `session.storagePath` using a single-quoted YAML scalar so Windows backslashes,
`#` and `: ` remain literal; `default` stays an unquoted scalar.

The service deliberately rewrites only an **existing** settings file in place. In a packaged app,
creating a new file, temp file or replacement below `%LOCALAPPDATA%` would be redirected into the
package's private AppData where external `wslc.exe` cannot see it; Windows 10 before 1903 also lacks
the copy-on-write behavior needed for safe in-place AppData edits, so direct editing is disabled
there. When direct edit is unavailable, the WSL Engine page falls back to **Edit settings file**
(`wslc settings`) and displays the reason. Storage size is estimated by scanning `.vhdx`/`.vhd`
files under the effective storage path; it is presentation data, not prune authorization.

### Combined WSLC session view

The existing resource pages show **active** sessions returned by `system info` together; this is
not a merged engine namespace. Opening or explicitly refreshing a resource page discovers and loads
all active sessions.
`WslcSessionInventoryReader` uses a fixed executable and a named session for every read, limits
concurrent sessions, applies timeouts, retains per-resource failures, and compares session ID,
creator PID and name before and after the observation. `WslcCombinedInventory` keeps every resource
qualified by its owner and marks unknown ports and incomplete totals rather than treating failure
as an empty list. Viewing a session does not change `WslcSessionContext` or enroll workloads in
background management. WSLC session names are compared case-sensitively;
names that differ only by case are not merged or treated as the same management target.
Changing the configured executable clears the combined discovery and loaded rows. Actions reject
rows no longer in the displayed snapshot and hold the engine path stable through confirmation,
execution, and follow-up refresh.

The WSLC [3.0.1 session tasks](https://github.com/microsoft/WSL/blob/3.0.1/src/windows/wslc/tasks/SessionTasks.cpp)
resolve an explicitly named session with `OpenSessionByName`; only the unscoped default path uses
open-or-create. The [session manager](https://github.com/microsoft/WSL/blob/3.0.1/src/windows/service/exe/WSLCSessionManager.cpp)
returns an error when the named session is absent. An active session is not necessarily a running
VM: the [session runtime](https://github.com/microsoft/WSL/blob/3.0.1/src/windows/wslcsession/WSLCSessionRuntime.cpp)
can start an idle VM for an inventory lease. Resource-page inventories are loaded on demand, while
the shared status monitor observes the sessions needed for automatic actions in the background.
The UI warns that either kind of observation can wake an idle session.

Resource grids keep their authoritative inventories separate from a filtered and sorted
presentation projection. The projection preserves row instances and batches inventory updates;
table headings and a filter-and-sort flyout in each action bar share the same sort state. The
button indicates an active filter, and no-match text remains visible outside the flyout. Container
sorting applies within each Compose or Standalone group. Selection is restored for still-visible
rows after reordering, and bulk actions exclude anything hidden by the current filter.

The dashboard refreshes container inventory about every 15 seconds while visible, reusing the last
complete image/volume/network inventory for up to a minute. A newly discovered generation forces a
full inventory; incomplete metadata is never reused as a successful empty result. Explicit refresh
always reads the full inventory. Navigation can reuse a complete full inventory up to 15 seconds old,
but action-time identity validation is never cached. Partial refreshes retain the metadata's older
observation timestamp rather than making its age look newer. Engine version is read at most once
per five minutes during automatic polling, and immediately on executable changes or manual refresh.
Unchanged image/volume/network projections retain their wrappers and do not notify hidden resource
pages to rebuild their lists on a container-only update. Session changes and selection changes still
remove resources whose owners are no longer in scope.
Session-bound live statistics run between inventory refreshes with a post-batch delay of
`clamp(reportingSessions, 2, 5)` seconds, or 15 seconds for an empty dashboard.
Reads use bounded concurrency, verify
the session generations before and after the statistics calls, and retain separate rows even when
different sessions report the same container ID. Missing or failed observations remain visible
as incomplete instead of becoming zero. Identical, fully identified running containers retain their
last sample and its timestamp across inventory refreshes; changed or unknown generations invalidate
the sample. The performance table remains available while navigation is expanded, with horizontal
scrolling if required. Hiding or unloading the dashboard cancels its inventory-refresh consumer.
The combined refresh cancels discovery and resource reads when its last consumer leaves; a
refresh still needed by another page continues. These UI-only reads can wake idle
session VMs. Combined container CPU is a sum of reported percentages, not host utilization.
Statistics batches, their concurrency queue, GPU probes and the polling delay also cancel on
visibility loss. The loop waits on the visibility event without a hidden-window polling timer,
then refreshes inventory before resuming statistics. Cancelled GPU checks remain eligible for retry.

The status monitor separates startup-history-only sessions from sessions with configured supervision
or an active operation demand. The shell's aggregate status consumes those observations, selected
session snapshots and completed combined-page inventories. `SessionStatusTracker` retains only
session generation, counts, classification and timestamp, pruning removed sessions on successful
discovery and discarding older updates. Observations over 90 seconds old become unknown, never
healthy or empty. Saved stopped sessions are neutral; restore/cleanup failures need attention.
Summary/details recompute on existing events and when opened, with no added poller or commands.
The popup and tooltip share localized text, refreshed in place on language changes.

The status monitor separates startup-history-only sessions from sessions with configured supervision
or an active operation demand. Startup-only container lists use batches of at most two with before/after
session-generation validation, publishing each completed batch without waiting for all sessions.
Their total budget is five seconds after supervised work, with a two-second listing timeout.
The cursor advances past attempted sessions, including a timed-out batch, so slow sessions cannot
starve later ones. Each observation is timestamped when its list starts, not when the sweep starts.
This trades extra generation discoveries (two per pair) for bounded delays and fresher publication.
Startup history still runs while hidden, but a slow or deferred session can miss short-lived states.
These sessions retain only lightweight availability timestamps in the coordinator, not health/restart
workers, container lists or Compose scopes. Workers are disposed when supervision demand disappears.
Supervised observations retain their existing health enrichment and are always scheduled first.

Containers-page GPU, network, size and navigation reads link to the page and window visibility.
GPU/network enrichment starts only for rows intersecting the effective list viewport and skips hidden
windows. A UI-thread pump creates at most four active tasks, with no task or visibility subscription
per queued row. Scrolling away cancels that row's work; failed checks retry on a subsequent inventory
or visibility update rather than spinning. In-flight probes are deduplicated per row.
GPU display results are shared by the singleton
session-action service, capped at 256 entries and five minutes; keys include executable, session
generation, container identity and known state-change timestamp. Unknown state-change timestamps
are not cached. Explicit refresh and lifecycle actions invalidate applicable GPU entries.
The cache is display-only, never an authorization or mutation shortcut. Size scans run only on explicit
Refresh; navigation and visibility return retain any previously known size without scanning sessions.
Dashboard row and sample matching use identity-indexed lookups, retaining duplicate rejection and
case-sensitive session identities without repeatedly scanning the full inventory per row.
These reductions avoid repeated process launches and parsing rather than
adding another background poller.

Live container updates carry the observed executable and full session generation. A different
generation with the same name invalidates the previously loaded resources instead of relabeling
the replacement's containers with an old session identity; an explicit refresh loads the new owner.

Container and resource actions capture the session and resource identity and re-read the session
and resource immediately before acting. Volume removal confirms the currently observed creation timestamp and revalidates it
after confirmation; the volume may have changed before that observation. Session ID and creator
PID can be reused after a service restart, and WSLC's CLI opens by name rather than by a generation
handle, so the final check and mutation cannot be made atomic. Failures or cancelled mutations are
not retried automatically; refresh before retrying. Run/import, image pull/build/load, resource
creation and pruning, cleanup, registry actions, local AI setup, and template launches use the sole
active session automatically and ask when multiple sessions are active. New workloads can start Default CLI when none are active;
cleanup and sign-out require an active session and do not start one before confirmation. A saved-only
Compose import does not start a dormant session. Running an image from a resource row instead uses
that row's owner. These actions capture and revalidate the destination generation; there is no
user-selected global management session. The background engine monitor and event stream continue
to follow the Default CLI session, explicitly labeled in the shell and WSL engine page. The
dashboard counts all observed active sessions. Executable-path changes are blocked while guarded
operations are in progress. Opening a combined endpoint also rechecks the running container and
its published port; the check and browser launch cannot be atomic. New stopped-container
notifications and engine activity events carry their originating engine and session, and navigation
refreshes and validates that session. Older records without
ownership route to the list and ask the user to choose instead of guessing which container's logs
to show. Activity reads up to one hour of events from each active session on page entry and refreshes
incrementally while visible, with bounded concurrency, session-generation verification and explicit
partial-failure reporting. Inactive sessions and older gaps may not appear. These UI-only reads can
wake idle sessions and stop when the page is left or the window is not viewable. Event
deduplication is scoped to the owner.
Event batches are applied and persisted together so loading history from several sessions does not
rewrite the activity file once per event. Image pull and build outcomes retain their chosen session.

The normal `StatusMonitor` remains the single background health poller. Port caches are keyed by
executable and session, and `EngineEventStream` discards stale events after its scope changes.
Changing the engine path also invalidates observations without starting an immediate poll on each
edit. Dev Container and selected-session operations hold a selection lease while their scoped
clients retain and revalidate their captured session generation. Compose reviews reject execution
if their captured selection changes before approval.
Assistant operations choose a destination before preparing approval, use the saved owner for Compose
lifecycle actions, and revalidate the generation immediately before execution. An inactive session
must be started separately before the assistant operation is requested again. Dev Container
definitions store their owner; legacy unassigned definitions select one before use, and existing
single containers require matching ownership labels.
Registry definitions load without a session prompt; removing a definition only removes the shared
list entry and leaves credentials unchanged. Explicit status checks and sign-in/sign-out choose a
session locally, but their credential backend can be shared across sessions. Compose status reads each project's active owner and does not start the
Default CLI session merely to display another session's projects.
Local AI presence is read across active sessions when Settings opens; this can wake idle sessions.
Removing the app-managed Ollama runtime disconnects the selected provider when its endpoint points
at that runtime, before releasing the port. Providers targeting other endpoints are preserved;
capability observation is invalidated and refreshed.
Reclaim Space discovers and scans active session generations with bounded concurrency, labels
partial results, and shows session-qualified rows. Cleanup scans the chosen active session before
confirmation and pins subsequent pruning to that generation, refusing cleanup when its scan
predates a session or engine-path change; afterward the combined view is refreshed. Images,
Volumes and Networks bind rows to session generations and
reject stale rows; network and volume usage probes are cancelled on navigation. Container rows
retain their owning session; selection changes stop their log and stats streams, clear detail state,
and invalidate staged preview identities. File previews are partitioned by engine, session,
container, and source path. Image push refuses a destination tag already owned by another local
image; checks and CLI mutations cannot be atomic if another client changes that tag concurrently.

**App-created sessions.** `ManagedSessionService` owns SDK handles and saves definitions in an
atomic `ManagedSessionStore` under `LocalCacheFolder`, so WSLC can access their GUID-named storage.
Definitions restore before automatic-start restoration. Session generations include the SDK
creator PID and are revalidated before stopping; an external replacement is never adopted.
Deletion intent is persisted before removing app-owned storage and remains retryable on failure;
external storage is never deleted. Keeping data forgets the definition but displays the retained
path. Missing previously initialized storage is reported, not recreated as an empty session.
The package's local data may be removed on uninstall. WSL does not offer a session rename API.

**Automatic-action ownership.** App-owned health checks, legacy restart rules, Compose projects and automatic-start
history are qualified by executable and case-sensitive session name. Legacy entries without a
valid owner remain paused until explicitly assigned on the WSL Engine page. Legacy policy choices
are persisted against fingerprints in a separate atomic store; changed policies need a new choice.
`StatusMonitor` supplies bounded, incrementally published per-session container observations to
`SessionAutomationCoordinator`; it remains the only inventory scheduler. A slow or failed session
does not discard successful observations from other sessions or hold up the selected-session poll.
Per-session watchdogs and Compose recovery run for every available owning session. They pause on
failure or stale observations and revalidate the session generation before mutations. When restart-on-launch is enabled, automatic-start tracking records
running containers across available sessions. These background reads can wake idle session VMs and
increase power and resource use. Startup restoration uses scoped
clients for assigned owners and waits for unavailable named sessions without creating them.
Native exit restart policies are stored/enforced by WSLC, not these desktop workers; pausing
desktop monitoring does not disable a container's native policy.
Status-driven retries do not depend on the selected session being healthy. Manual-stop intent is
also session-scoped, including actions against the Default CLI session's discovered name. The
shell displays persistent unresolved-action and persistence warnings, with an actionable Windows
notification where notifications are enabled. A fresh, successful session observation being
initialized does not count as unavailable automatic-start tracking; incomplete, failed, stale,
or removed-session observations still surface their problems. This does not mark the watchdog
or Compose worker ready before reconciliation completes. Settings are written by atomic replacement and
failures stay visible until a later successful save. When settings cannot be read, the original
file is not overwritten; watchdog startup, Compose recovery and automatic-start restoration
and tracking are paused, and the shell warns that repair and restart are needed.

An explicit session stop fences its automatic actions, disposes its scoped supervision workers,
and queues its remembered running-container history without extra engine reads. Paused owners
do not produce availability warnings or restore probes. Starting a saved session releases its stop
fence, retries that owner's queued automatic-start entries, and requests shared monitor refreshes.
External named sessions resume on a freshly observed replacement generation, never on a late
observation of the stopped generation. Actual failures and unassigned legacy settings still require
attention; normal pauses do not.
The stop fence retains a lightweight resuming marker after release. Availability warnings wait
for an observation started after release and any worker reconciliation, not merely for session
creation. Fresh failed reads end that suppression too; the existing 90-second freshness budget
bounds it if no read arrives. This uses existing events without another timer or engine command.

An explicit stop of the default CLI session additionally cancels the selected
event stream, and waits for in-flight automatic-start restoration and the selected-session poll
to finish before termination. The selected
status is shown as paused, not as an engine outage; unrelated session observations continue.
The session list retains a Start/Resume action and the existing automatic-start history. This
pause is scoped to the current app run and executable: another app can start the session, and
reopening this app may start it again. Starting it explicitly revalidates the new generation and
releases the stop fence without accepting observations captured before the release.

**Additional review validation (2026-11-04):** the unshipped Debug x64 build uses manifest version
`2.4.0.0` and built without warnings. The full non-runtime suite passed 2,660 portable and 3,989
Windows tests, with 3 and 23 runtime-guarded tests skipped; subsequent focused localization,
local AI, Compose and disk checks passed 159 portable and 210 Windows tests. An isolated packaged fixture (`2.4.0.1`) checked a
movable image tag, the local AI hint and provider label in English and Simplified Chinese, and
confirmed that a non-default provider and its endpoint survive language switches. The fixture
used fake sessions and credentials. Real engine mutations and screen-reader behavior were not
exercised; the installed app was not redeployed.

**Review-fix validation (2026-11-04):** the unshipped Debug x64 build, manifest version `2.4.0.0`,
completed with no warnings. The full non-runtime suite passed 2,658 portable and 3,984 Windows
tests, with 3 and 23 runtime-guarded tests skipped; the final wording and layout were then checked
with 52 portable and 121 Windows image, disk, automatic-action and localization tests. An isolated
packaged fixture (`2.4.0.1`) checked unknown disk
metadata, registry removal confirmation without active sessions, and in-place English/Simplified
Chinese switching. It used synthetic sessions and credentials; real engine mutations and
screen-reader behavior were not exercised. The installed app was not redeployed.

**Combined disk usage and registry validation (2026-11-04):** the unshipped Debug x64 build uses
manifest version `2.4.0.0` and built without warnings. Focused session, cleanup, registry and
localization checks passed 78 portable and 115 Windows tests. An isolated packaged fixture
(`2.4.0.1`) checked opening both pages without a chooser, all-session and partial disk usage,
unknown container sizes, session-qualified cleanup confirmation, no-active-session behavior,
explicit registry status selection and language switching in English and Simplified Chinese.
The fixture used synthetic sessions and credentials; real multi-session engine mutations and
screen-reader behavior were not exercised. The installed app and real user sessions were not changed.

**Global-session removal validation (2026-11-02):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused session, activity, Compose, registry, automatic-action and localization
checks passed 102 portable and 980 Windows tests. An isolated packaged fixture (`2.4.0.1`) checked
the removed selector, action-time choices, session-qualified Compose confirmation and registry
status, multi-session activity, partial failures, hidden-page polling, concurrent live events,
persistence, and in-place language switching in English and Simplified Chinese. It used synthetic sessions and credentials;
real multi-session engine mutations, Windows toast rendering and screen-reader behavior were not
exercised. The installed app and real user sessions were not changed.

**Navigation status validation (2026-10-29):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused layout and localization tests passed 44
portable and 45 Windows tests. An isolated packaged fixture (`2.4.0.1`) checked the narrower
expanded pane, complete paused-session wording, Kubernetes status, language switching, long
message tooltips, and collapse/reopen behavior in English and Simplified Chinese. The fixture
used synthetic status data; screen-reader behavior and real session changes were not exercised.

**Session-destination validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused session-choice, assistant, Dev Container,
local AI, image, registry, cleanup, Compose, resource, and localization checks passed 197 portable
and 991 Windows tests. An isolated packaged fixture (`2.4.0.1`) checked the session picker,
destination dialogs, cleanup, registry guidance, Dev Container ownership, and local AI status in
English and Simplified Chinese, including in-place language changes and retained input. Its
sessions, credentials, and stores were synthetic; real multi-session engine mutations were not
exercised. The installed app and real user sessions were not changed.

**Default-session stop validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused session, process, automation, and
localization checks passed 124 portable and 236 Windows tests. An isolated packaged fixture
(`2.4.0.1`) checked stop progress, disabled conflicting actions, Start/Resume, failure guidance,
language switching, preserved tracking, and unrelated and genuine engine warnings. Its sessions
and engine were synthetic; real WSLC stop behavior and the tray tooltip were not visually tested.
The installed app and real user sessions were not changed.

**Dashboard responsiveness validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused dashboard identity, session, and localization
checks passed 68 portable and 85 Windows tests. An isolated packaged fixture (`2.4.0.1`) checked
the aligned table near the expanded-navigation boundary, horizontal overflow, compact cards, and
language switching in English and Simplified Chinese. It verified that unchanged inventory
refreshes retain readings and timestamps, while incomplete inventories and replaced sessions
clear stale samples.
The fixture used synthetic sessions; real WSLC performance and power use were not measured.

**All-session dashboard validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. Focused dashboard, session identity, service, and
localization checks passed 90 portable and 160 Windows tests. An isolated packaged fixture
(`2.4.0.1`) checked aggregate totals, session-qualified rows with matching container IDs, partial
failures, unavailable totals, language switching, and wide and compact layouts in English and
Simplified Chinese. It also checked that polling pauses when the display is unavailable or the
page is left, resumes afterward, and rejects navigation to a replaced session. The fixture used
synthetic sessions; it did not validate real WSLC behavior or actual Windows power transitions.
The installed app and real user sessions were not changed.

**Automatic-start warning validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. The focused automation, session lifecycle, and
localization checks passed 97 Windows tests. An isolated packaged fixture (`2.4.0.1`) used synthetic
sessions and a notification counter to check that initialization produces no warning, while an
unrelated unavailable session and a later observation failure still notify. Its warning UI was
checked in English and Simplified Chinese. No real sessions or installed app data were changed.

**Compact-controls validation (2026-10-28):** the unshipped Debug x64 build uses manifest version
`2.4.0.0` and built without warnings. Focused presentation, projection, and localization checks
passed 48 portable and 49 Windows tests. An isolated packaged fixture (`2.4.0.1`) exercised all five
resource pages in English and Simplified Chinese, in wide and 650-DIP layouts: the action-bar
button and flyout, sortable headings, filter and no-match indications, clearing, selection, and
language switching with the flyout open. The fixture used synthetic resources; the installed app
and real user sessions were not changed.

**Grid and session-choice validation (2026-10-28):** the unshipped Debug x64 build uses manifest
version `2.4.0.0` and built without warnings. The full suite passed 2,624 portable and 3,812 Windows
tests before the final compact-layout changes, with 3 and 23 runtime-guarded tests skipped. Final
focused session, grid, and localization checks passed 52 portable and 66 Windows tests. An isolated
packaged fixture (`2.4.0.1`) checked the sole-session choice, sortable headings, filter and no-match
states, selection retention, and wide and compact views in English and Simplified Chinese across
all five resource pages. It used synthetic sessions and did not verify real WSLC startup or change
the installed app or user data.

**Validation record (2026-10-27):** the unshipped Debug x64 build uses manifest version
`2.4.0.0` and builds with zero warnings. The full sequential suite passed 2,581 portable and
3,729 Windows-target tests; 3 and 20 runtime-guarded tests respectively were skipped. Isolated
WSLC `3.0.4` runtime tests created uniquely named SDK sessions with separate temporary storage and an
offline-generated image. They verified same-named containers, images, networks and volumes,
session-specific lifecycle, logs, file copy and deletion, then terminated the sessions and removed
their storage. A separately registered synthetic package,
using fake engine and isolated stores, displayed session-qualified rows on all five resource pages
in English and Simplified Chinese. Container rows were checked in narrow and wide layouts;
selected rows, the automatic-action session choice, and a detail-page search survived in-place
language switches. A session-qualified activity event opened the correct same-named container,
and an older event prompted for manual selection. The automatic-action warning opened its review
page. The synthetic build did not verify clicking a Windows notification or switching language
during an in-flight operation. Windows notification history contained the automatic-action reminder
with its review-page argument and a stopped-container notification with its session arguments. The
installed app's package identity was not redeployed. Developer Mode was observed enabled after
originally being disabled; this work did not change it.

**Session-management follow-up (2026-10-27):** an isolated Debug x64 synthetic package, version
`2.4.0.1`, displayed the combined container table and session chooser in English and Simplified
Chinese. A Docker-run import retained its image and name; synthetic runs in two different sessions
left the management selection unchanged. The session-management page, keep/delete/cancel removal
choices and external-session stop warning were inspected, and both launch and configure for a
Compose template opened the session chooser. The synthetic monitor and coordinator were disabled,
so those UI checks did not exercise real background automation. An isolated WSLC runtime test
deployed and removed a Compose project in a second session without changing the management
selection. With test-supplied observations, the session coordinator restarted a container in its
owning WSLC session while a same-named container in the selected session remained stopped.
Language switching during an in-flight operation and Windows notification click-through
were not manually verified. The user's installed app was not redeployed for this follow-up.

**Session-removal follow-up (2026-10-28):** the Debug x64 build and source-linked removal,
automatic-start, resource-parity and language-switch tests were exercised with fake sessions and
disposable directories. A separately registered synthetic package (`2.4.0.1`) rendered removal
progress, success, failure and the targeted tracking action in English and Simplified Chinese.
Its in-app test kept a fake removal active across a language switch, simulated two container
records and an expected failed observation, and verified that no new attention banner appeared;
an unrelated warning remained visible. No real user session or storage was deleted. The
computer-use inspection tools were unavailable, so these checks used the isolated app's own
rendered test output rather than external UI interaction.

### Run profiles (`RunProfileStore`, `ComposeImporter`)

Reusable named run configurations (image, name, ports, env vars, volumes, network, flags) are
persisted to `run-profiles.json` next to `settings.json`, so a workload can be relaunched in one
click without re-entering the same options. The Run dialog offers a profile picker (prefill) plus
*Save as profile* / *Delete*; the Images page exposes a per-image **Run profile** submenu.

The Containers toolbar has an **Import from docker run** button (`DockerRunParser` →
`ImportDockerRunDialog`): a pasted `docker run`/`podman run` command line is tokenized (honoring
quotes and `\` line continuations) and mapped onto `RunContainerOptions`, then the Run dialog opens
pre-filled; unrepresentable flags are reported as warnings rather than failing. (The two dialogs are
shown sequentially so no nested `ContentDialog` is ever open.) Conversely, an **existing container can
be saved as a profile** (`ContainerConfigImporter` → `SaveRunProfileDialog`): the container's
`wslc inspect` JSON is diffed against the image's `inspect` so only user-specified
env/cmd/entrypoint/workdir/user are kept. `ContainerMounts` normalizes available inspect metadata;
recoverable named volumes and absolute Windows/UNC binds (including read-only mode) are captured.
Anonymous, internal/Linux, ambiguous or conflicting mounts are omitted with warnings shown before
saving; absent mount metadata remains unknown, not an empty mount configuration.
`HostConfig.RestartPolicy.Name` and `MaximumRetryCount` are captured as the native policy and
exact retry limit. Missing or invalid restart metadata remains null and produces a localized
review warning rather than inventing `no`. A zero retry count maps to `on-failure:0` (unlimited).
Existing profiles keep their original schema. Hostname recovery remains unavailable.
`ComposeImporter` seeds profiles from a *basic* `docker-compose.yml` (one profile per service,
common single-container fields only) using a small indentation-aware reader. Load/parse failures
never crash the app.

### Container inventory, capabilities and volume usage

`WslcJsonParser.ParseContainers` accepts numeric or textual states and structured or display port
fields in arrays or object streams. Unknown state/date/port information remains
explicitly unknown. `ContainerPortResolver` bounds and caches inspect work for authoritative
published ports; it is not a live health cache. Malformed inventory or failed list commands throw:
only successful empty responses count as a complete zero-container inventory.

`IWslcCapabilitiesService` probes the configured executable using bounded, non-mutating help/version
commands for optional features beyond the gated **WSL/wslc 3.1** baseline. Snapshots report
`Supported`, `Unsupported` or `Unknown` independently per optional feature, currently separate
run/create `--health-start-interval` probes. Executable identity changes invalidate cached results,
and concurrent callers share probes. Code calls 3.1 baseline commands directly; unknown optional
evidence surfaces a diagnostic, and failed native mutations are never retried through another path.
`WslcPruneCommand` always appends `--force` after the app's own confirmation because 3.0.1 advertises
prompting prune commands for containers, images, volumes and networks.
`AiCapabilityGuidance.GetAsync` shares sanitized feature/state guidance with diagnosis, each chat
turn and the read-only `engine_capabilities` tool. It excludes executable paths, raw help and probe
errors, distinguishes partial/unavailable evidence from definitive absence, and does not infer
optional flags from versions. Availability is not Docker parity or proof of app integration.

`get_health_observations` reads immutable `IHealthObservationSource` snapshots from the existing
`StatusMonitor`, plus `IAppHealthObservationSource` results from `HealthWatchdog`; neither read
starts probes or auto-heal. Native evidence has an explicit conservative 15-second display window;
watchdog rows use their own maximum age and must match the poller's container ID/start generation.
Stale evidence becomes Unknown, retaining timestamps/age. Engine path changes or unavailable
inventory suppress prior observations. Native/process/app-supervision states remain separate.
`get_volume_usage` invokes the existing `VolumeUsageResolver` over an all-container inventory and
projects its Exact/Partial/Estimated/Unknown/Unused classifications, scan timestamps and diagnostic
completeness. It is a non-atomic mount scan, not disk consumption or deletion authorization.
`k8s_status` remains available on failed/unknown discovery; mutation tools require observed
Running/Stopped cluster state.

Saved-project assistant lifecycle tools accept only an exact `projectName` from saved inventory:
`start_compose_project` maps to Up, `stop_compose_project` to Stop, `restart_compose_project` to
Restart, and `down_compose_project` to Down (volumes retained). All use the same private review
binder as generated/template Compose, with a supervisor token held in a trusted closure, mandatory
explicit approval, retirement on decline and saved-source revalidation. No provider approval flag,
service filter or volume-deletion switch is accepted. Shared supervisor ownership, dependency,
manual-stop suppression and revalidation remain authoritative; results use the common sanitized
per-instance outcome formatter, never internal execution objects.

`VolumeUsageResolver` builds one bounded inspect snapshot across all containers, including stopped
containers and volumes shared by several containers. `Exact`, `Partial`, `Unknown`, `Estimated` and
`Unused` distinguish positive mount evidence, incomplete metadata and timestamp estimates.
Only confirmed `Unused` volumes enter the reclaimable display; unknown/estimated absence is never
proof of eligibility. Prune behavior is unchanged and the engine remains the deletion authority.

### Templates gallery (`TemplateCatalog`, `TemplateConfigStore`, `ImageUpdateService`)

The **Templates** page (`TemplatesViewModel`) renders a curated, static catalog (`TemplateCatalog`)
of `StackTemplate`s grouped by category. Single-container templates carry prefilled
`RunContainerOptions`; Compose templates carry raw `docker-compose.yml` text. **Launch** starts a
template directly with no dialog — single containers via `wslc run` (offering to replace a
name-conflicting container first, since named volumes keep the data), Compose stacks via
`ComposeViewModel.ImportAndUpAsync` (import + resolved compatibility review + confirmed bring-up). A per-card **Settings**
button opens the Run dialog (single container) or `ConfigureComposeDialog` (editable project name +
YAML) to configure *before* starting; confirming both starts the template **and** saves the choices.
Saved per-template configs are keyed by `StackTemplate.Id` and persisted to `template-configs.json`
(next to `settings.json`) by `TemplateConfigStore`, so a later Launch reuses the most recent config.
Load/persist failures never crash the app.

`ImageUpdateService` powers the Images page's **Check for updates**: it reads each local image's
repo-digests and compares them against the registry's current manifest digest, flagging images that
are behind so the UI can show an **↓ Update** badge and offer a one-click pull.

### Container file transfers (`WslcFileTransfer`)

Transfers use native `wslc container cp --quiet`; downloads can add `--follow-link`. Native failures
are not retried through another backend.
Transfer destinations are directories:
basenames are preserved, host destinations are created, and upload archives include the requested
destination hierarchy to retain mkdir-p behavior. Native container paths and all download sources
must be absolute and traversal-free.

`ContainerDownloadPath` validates downloads before filesystem mutation: the POSIX
basename must be a safe Windows filename (including device-name, alternate-stream and trailing
dot/space rejection), its canonical target must stay in the selected directory, and the destination
must be below a drive/share root. Existing destination ancestors and overwritten trees are checked
for symbolic links, including dangling links; non-link cloud placeholders remain supported. Uploads
stage a traversal-free tar archive for native stdin copy.
Preview/open and drag-out use the validated source basename rather than raw file-listing names.

Native transfer does not require an in-container shell, but still uses host `tar.exe` and staging.
Uploads use streamed, disk-backed PAX archives under the concrete MSIX `LocalCacheFolder` path.
`WslcCopyInput` is a narrow exception to ordinary `ArgumentList` execution: a fixed
`cmd /d /v:off /s /c` template redirects an archive file to seekable stdin, needed by WSLC's
archive Content-Length handling. Its optional named-session form is also a fixed template.
Executable/session/target/archive values use quoted, single-expansion, child-only environment
entries; quote/newline/NUL delimiters and oversized strings are rejected. The session and
executable are captured when a transfer begins, before an upload archive is prepared. No dynamic
command fragments, `CALL`, AutoRun or delayed expansion are allowed.

Source links are archived without enumerating directory-link targets; native extraction may follow
existing container destination-directory links. Overwriting a host symbolic link is rejected.
No ownership/metadata preservation guarantee is made (`--archive` is not emitted; upstream treats
it as a compatibility no-op). Cancellation can leave partial destination contents. Only the
operation-owned staging archive is cleaned; sharing-violation cleanup retries are bounded, and a
retained archive path is surfaced rather than silently abandoned.

**Evidence boundary:** native archive behavior is based on the current `wslc container cp` help
contract and controlled local stopped/shell-removed transfer fixtures. This is not a promise of
Docker parity.
When the file list is unavailable (stopped container, or listing failed), the Files tab shows an
empty state with the reason (`FilesUnavailableReason`) and **Download by path…** for known-path
transfers; **New folder** is hidden because it needs the same shell. Browsing, text preview, path
editing and diff remain shell-dependent. Downloads always pass `--follow-link`, because copying a
bare symbolic link to Windows is almost never what the user meant.

### Dev-container host command approval

Single-container `initializeCommand` hooks are host execution, not container execution.
The supervisor requires an explicit per-operation review of the Windows workspace and exact
commands before running hooks or preparing/changing containers. A missing reviewer, denial or
cancellation cannot silently skip the gate and continue. Execution uses the immutable reviewed
workspace/commands even if the imported configuration changes while approval is pending.
Display projections visibly escape backslashes and invisible control/format characters to prevent
misleading reviews; those display strings are never used for execution.
Nonempty host initialization requires a conventional drive-letter workspace path below 260
characters; UNC/device/extended-length paths fail before review, because CMD can silently replace
their working directory. No-host-command operations keep their existing workspace behavior.
Approval is not persisted as workspace trust, and every start/rebuild requires a fresh decision.
Compose-backed initialization remains blocked by its existing compatibility review.

### Container filesystem diff (`WslcService.DiffContainerAsync`)

The container detail **Changes** tab is a `docker diff` equivalent. Because `wslc` exposes no `diff`
primitive, the changeset is **emulated**: the running container's root filesystem is walked via
`wslc exec … find / -xdev -exec stat …` and compared against a pristine baseline walk of the same
image (`wslc run --rm --entrypoint sh <image> -c …`). `-xdev` keeps the walk on the root device, so
pseudo filesystems and volumes drop out automatically; the container's own `/proc/mounts` targets
(plus `/.dockerenv`) are additionally excluded so engine-injected bind mounts like `/etc/hosts` and
`/etc/resolv.conf` don't show up as spurious changes. Comparing the `mode|size|mtime` of each path
yields **added / changed / deleted** entries. The baseline requires an image with a shell, so
distroless/scratch images surface a friendly message instead of a diff.

### Compose projects (`ComposeProjectStore`, `ComposeProjectSupervisor`)

For fuller compose support the app acts as the **orchestration layer above `wslc`**
("desktop-as-daemon"). `ComposeImporter.ParseProject` reads a much larger subset of the spec into a
`ComposeProject` (services + dependency graph): `image`, `build` (context/dockerfile/args/target/
labels), `container_name`, `command`, `entrypoint`, `ports` (short and long form), `environment`
(list/map), `env_file`, `volumes` (short and long form), `networks`/`network_mode` (multiple networks
per service), `user`, `working_dir`, `hostname`, `domainname`, `labels`,
`cpus`/`mem_limit`/`deploy.resources.limits`, `deploy.resources.reservations.devices` (GPU), `tmpfs`, `ulimits`, `shm_size`, `stop_signal`,
`dns`/`dns_search`/`dns_opt`, `secrets`/`configs` refs, `restart`, `stop_grace_period`, `profiles`,
`extra_hosts`, `depends_on` (list and `condition:` form, including `service_completed_successfully`),
and `healthcheck`. Top-level `networks:`, `volumes:`, `secrets:` and
`configs:` blocks are parsed too. YamlDotNet 16.3.0 reads syntax into a bounded private value tree;
`ComposeImporter.Yaml` handles aliases/merge keys and value-only interpolation, and
`ComposeImporter.Merge` handles Compose normalization/merging independently of YAML parsing.
Nested default/required/alternative expressions distinguish unset/empty and preserve `$$`.
Mappings merge, ordinary sequences append, resource sequences merge by their spec keys, and
command/entrypoint/health-test values replace. `!reset` and `!override` work on mapping values.
Block scalar blank lines, indentation, folding and chomping are preserved.
`ComposeImporter.Files` owns a per-import, bounded local file graph. Includes load independent
projects and reject resource conflicts instead of merging them under the main file. Long include
path lists explicitly merge override layers; no sibling overrides are auto-loaded for children.
Identical definitions are accepted idempotently, so shared diamond-include resources appear once.
Local/external `extends` resolves in its own service namespace with distinct inheritance merge
rules, cycle detection and source-file path ownership. It never imports external top-level
resources or reads the external file's sibling `.env`.
The first present sibling override is merged over the main base. Active `profiles:` come from
`COMPOSE_PROFILES`. The persisted `compose-projects.json` retains desired configuration and adds
backward-compatible per-service applied snapshots for lifecycle reconciliation.
See [the parser decision, publication audit and file-graph contracts](COMPOSE-PARSER.md).

`ComposeProjectSupervisor` applies shared `ComposeReconciliationPlanner` plans for whole-project
and targeted **up / down / restart / stop**. Up compares normalized configuration and image IDs,
keeps unchanged running instances, starts unchanged stopped instances, and selectively recreates
changed ones. It completes selected-graph preflight, necessary image work, file staging and resource
preparation before stopping any workload. Restart stop/starts existing instances without applying
edits, rebuilding images or removing resources. See [the reconciliation contract](COMPOSE-RECONCILIATION.md).

`RunContainerOptions.RestartPolicy` stores the native run/create value. Null preserves a saved
legacy project's app-owned policy and its original configuration fingerprint. New Compose imports
set an explicit policy, defaulting to `no`; native policy changes enter the fingerprint and
require reviewed recreation because WSLC 3.1 has no in-place policy-update command.

`PrepareReviewAsync` resolves the same planner under the lifecycle gate and produces an opaque,
single-use ten-minute `ComposeReviewToken`. `ComposePreviewProjection` exposes redacted,
display-only compatibility rows; `ComposePreviewViewModel` and `ComposePreviewDialog` are immutable.
The DI `IComposeReviewPresenter` marshals service/template/dev-container Up callers to
that dialog and fails closed without a UI. Assistant-generated YAML and Compose templates
instead capture the same token in a trusted resolver closure and require one explicit assistant
approval, overriding saved auto-approve preferences. They do not call `UpAsync` or show a second
dialog. Rejection/reset/cancellation retire the token; template catalog changes invalidate it.
Blocked or oversized previews cannot be approved. Only safe structured per-instance outcomes
and retained-resource candidates enter provider results/history; raw Compose YAML is withheld
from echoed tool arguments by the central sanitizer. `ApplyReviewedAsync` refreshes capability and inventory
evidence before authorizing the captured request. It rejects blockers, expiry and drift without
workload/settings mutations. Unsupported settings and unresolved-input diagnostics survive
project persistence. See [compatibility review and the #94 integration contract](COMPOSE-COMPATIBILITY.md).
New containers retain ownership labels (`com.wsldesktop.project` / `com.wsldesktop.service`) in `depends_on`
topological order. It **skips services excluded by the active `profiles:`** (a service with no
profile always starts; a profiled service starts only when one of its profiles is active). It gives
each container its **service name as a `--network-alias`** so siblings
resolve it by name (Compose-style DNS discovery), bind-mounts file-backed `secrets`/`configs`
read-only (there is no `wslc` secret store), gates `service_healthy` edges on a health probe and
`service_completed_successfully` edges on the dependency exiting 0, appends `extra_hosts:` entries to
each container's `/etc/hosts` via `exec` after start (there is no `--add-host` flag), enrolls
services that declare a `healthcheck` into `HealthWatchdog`, and seeds `restart:` policies for
legacy services without a native `Options.RestartPolicy` or positive health auto-heal into `RestartPolicyWatchdog` (which restarts an exited container
within a budget; `on-failure` inspects the exit code, and a user's manual stop suppresses
`unless-stopped`/`on-failure` restarts). Stops honor each service's `stop_grace_period` and
`stop_signal` (`wslc stop -t/-s`). Project-created volumes and networks are **namespaced with the
project name** at import (`myproj_data`, `myproj_appnet`, like `docker compose`), with service mount
sources and network references rewritten to match, so resources are isolated between projects;
external volumes/networks keep their exact declared name. `down` also removes project-created
networks (volumes are preserved, like `docker compose down`); **removing** a project (deleting its
definition) additionally deletes the volumes it created (like `docker compose down --volumes`), while
external volumes are always preserved. There is **no desktop background daemon**: health auto-heal,
legacy restart enforcement and app-owned probes require the app to run. Newly imported services use
native `--restart`, so exit restarts continue while the WSLC session runs even with the app closed.
Native health checks are also engine-owned. `ReconcileAsync` re-adopts
still-present projects on the next launch. The Compose page lists projects with up/restart/down/
remove; import is from that page.

**Config/secret staging (MSIX-safe).** File-backed `configs:`/`secrets:` are not bound from their
original location; each source file is first **materialized (copied) into a staging directory** and
that staged path is bound read-only. Staging exists to dodge two failure modes: (1) some Windows
directories don't enumerate reliably inside the `wslc` VM's 9P share, so an in-place file bind's
parent isn't found and runc falls back to `mkdir` on the read-only share; and (2) **MSIX AppData
redirection** — for the packaged app, writes to `%LOCALAPPDATA%` are transparently redirected into
`...\Packages\<PFN>\LocalCache\Local`, but `wslc` (an external process without the package's
redirection view) would be handed the *unredirected* path, find nothing there, and let runc
pre-create the bind source as a **directory** — so the container reads a directory where its
config/secret file should be (e.g. nginx: `pread() … Is a directory`). The staging root is therefore
the package's **real** `LocalCacheFolder` (`ApplicationData.Current.LocalCacheFolder.Path`, not
further redirected) when packaged, and `%LOCALAPPDATA%` when unpackaged — in both cases the path the
app writes equals the path `wslc` reads. As a defense-in-depth net against the same directory-race
under `wslc` session mount pressure (its bind-mount subsystem leaks a slot per distinct host path,
hard cap 15/session, released only by `wslc system session terminate`), each staged bind is
**verified from inside the VM** (a throwaway `busybox` container checks the source mounts as a file)
before the real container runs; on failure it re-stages at a fresh unique path (which busts `wslc`'s
per-path negative cache) and retries, and only surfaces a "restart the WSL session" recovery prompt
if every attempt still fails.

Inline `configs.content` uses the same read-only staging/verification pipeline. The imported
text is already interpolated; `ComposeConfigContent` validates source exclusivity and the
8,000,000-character aggregate inline limit for imported and saved definitions, and encodes
strict UTF-8 without a BOM or extra newline. Empty text differs from an absent source. Source
validation belongs to import and execution planning, not persistence: invalid pending definitions
must not prevent Stop, Down or Restart from checkpointing the already-applied configuration.
Whole-project inline validation is scoped to each plan/startup snapshot rather than repeated
for every replica or mount retry; standalone fingerprint calls still validate their input.
File and inline writers share staging-path allocation and containment checks but keep binary
copy and create-new inline-file behavior separate.
Resource names are hashed in a separate inline staging namespace, and fresh per-preparation paths keep existing containers'
files unchanged during replacement preflight. Reconciliation hashes the exact effective bytes;
existing file-backed hashes retain their prior representation. Saved project JSON contains the
resolved text in plaintext; previews/results project grant metadata, never payloads. Arbitrary
inline values are not global redaction tokens because they can also match public settings.
This is not an engine config/secret store or a guarantee of Docker POSIX ownership/mode parity.

Import is **file-based** (the user picks the `docker-compose.yml` from disk) rather than paste-based,
so the importer knows the file's folder: it seeds `${VAR}` interpolation defaults from a sibling
`.env` file and resolves relative `env_file`, `build.context`, and `secrets`/`configs` `file:` paths
against their owning project/source folder. Included projects have child `.env` defaults below
the parent's interpolation snapshot; an explicit include `project_directory` and include
`env_file` paths resolve against the parent project. During import the parser also **collects warnings** for any compose keys it does
not honor (e.g. `privileged`, `cap_add`, `logging`, unknown top-level keys) plus partially-supported
features (Swarm deployment settings); these are shown in a confirmation dialog
so the user can cancel or import anyway before the project is saved. `x-` extension keys and
recognized-but-cosmetic keys (`version`) are never flagged.
Interpolation precedence is explicit importer entries > process environment > sibling `.env`;
empty values override lower sources. Service `env_file` never seeds YAML interpolation; later
env files override earlier files, and inline environment overrides all of them. Dotenv parsing
remains a simple assignment reader. Invalid YAML/shapes and required/malformed interpolation throw
`ComposeConfigurationException` with value-free diagnostics, before any project persistence or
engine call. Template configuration is now saved only after import validation succeeds, and
parse failures no longer produce a misleading "launched" status. Framework browse/navigation work
uses `UiSafe.Run`.

**Multi-network lifecycle.** Multi-network services use native create -> connect -> start, so required attachments precede workload
startup. Network-scoped aliases and static IPv4 options survive parsing, persistence and cloning;
one IPv4 IPAM configuration is supported. Native attachment failure
cleans only the operation's new container/endpoints, not external or unverified-owner networks.
Re-adoption validates endpoint state: missing attachments can be repaired with disconnect rollback
support; mismatched aliases/IPs request recreation rather than silently disrupting a live endpoint.
Dependency readiness and watchdog enrollment include only successfully ready services.

#### Compose feature support

These are implementation capabilities, not full specification conformance claims. The
[versioned conformance corpus](COMPOSE-CONFORMANCE.md) distinguishes passing configuration subsets,
known differences, actionable warnings, and missing fail-closed diagnostics. All 21
spec-derived projections now have actual pinned CLI config captures. A separate opt-in real-WSLC
harness covers owned lifecycle scenarios; it has not been executed or runtime-certified. The
issue #82 layer updates the parser and its assertions; no supervisor or capability policy changes.

| Feature | Support |
|---|---|
| `image`, `container_name`, `command`, `entrypoint`, `user`, `working_dir`, `hostname`, `domainname`, `labels` | **Supported** — command argv preserves quoted/empty tokens; empty command/entrypoint clearing of image defaults at runtime is not certified |
| `build:` and image `pull_policy` | **Supported subset** — build when missing, build configuration changes or explicitly requested; local-first missing/always/never/build image decisions precede replacement. Build-context content edits require explicit rebuild; no registry interval policies |
| `ports` (short `"h:c"` and long `host_ip/target/published/protocol`) | **Supported subset** — normalized uniqueness, IPv6 host bindings and bounded ranges; other long-form fields warn |
| `volumes` (short `"s:t[:ro]"` and long `type/source/target/read_only`) | **Supported subset** — short strings stay `-v`; long form maps to native `--mount` for bind/volume/tmpfs. Unsupported mount types/modes reject, and unsupported nested options such as `bind.create_host_path`, `volume.nocopy` and `tmpfs.size` warn |
| `environment` (list and map), `env_file` (scalar, list, and long `path:`/`required:` form) | **Supported subset** — exact empty/null distinction and last-file/inline precedence for simple assignments; required inputs reject if missing/unreadable, `required: false` permits only absence. Full dotenv syntax and `format` are not implemented |
| Top-level `networks:` / `volumes:` **creation** (driver, `driver_opts`, labels; network `internal`; `external` skipped) | **Supported** — created on up via `wslc network/volume create`; network IPAM subnet/gateway/ip_range map to native flags, networks are removed on down |
| `networks` / `network_mode` per service, service-name DNS aliases | **Supported** — multi-network services always use native create/connect/start; aliases and static IPv4 attach through native endpoint flags. Special host/none/container/service modes remain distinct. |
| `secrets:` / `configs:` (file-backed) | **Supported (best-effort runtime)** — required source files validated for readability at import (binary allowed), then staged and bound read-only (`/run/secrets/<name>` or config target); references must be declared. No in-engine secret store |
| `configs.content` (inline text) | **Supported by importer and staging** — YAML-resolved/interpolated text, including empty content, saved in local plaintext JSON and staged as UTF-8 without BOM. Explicit grants and custom/default targets use the existing read-only mount path. File/content conflicts reject; changed content participates in reviewed replacement. No environment-backed source, external config-store lookup, inline secret source, or custom ownership/mode support |
| `tmpfs`, `ulimits`, `shm_size`, `stop_signal`, `stop_grace_period`, `dns`/`dns_search`/`dns_opt` | **Supported** — mapped to matching `wslc run/create` flags; `stop_grace_period` becomes create-time `--stop-timeout` and lifecycle `stop`/`restart -t` where applicable |
| `profiles:` | **Supported** — services with a profile start only when one of their profiles is in the project's active set (from `COMPOSE_PROFILES` in the environment / `.env`); unprofiled services always start |
| `extends:` (same-file and local cross-file `file:`/`service:`) | **Supported subset** — missing references/cycles reject; inherited paths belong to source files using the calling interpolation environment. Inheritance-specific sequence deduplication and target replacement differ from overrides; external top-level resources are not imported |
| `include:` (top-level) | **Supported local subset** — independent projects, conflicts reject without merging while identical duplicate definitions are idempotent; nested short paths and long path lists with `project_directory`/`env_file`; project-relative paths and child `.env` defaults below parent environment. No child sibling-override discovery; remote/unsupported forms reject |
| `extra_hosts:` | **Supported (best-effort)** — appended to the container's `/etc/hosts` via `exec` after start (no `--add-host` flag); `host-gateway` resolves to the container's default gateway |
| Sibling override merge rules | **Supported normalized subset** — recursive maps, appended sequences, target-key volumes/secrets/configs, tuple-key ports; command/entrypoint/healthcheck.test replace; mixed environment/labels/build args merge by key. Captured CLI differences remain for duplicate DNS and equivalent mixed-form ports |
| `!reset` / `!override` | **Supported** on mapping values; tags at document roots or on sequence items are explicitly rejected |
| `$VAR`, `${VAR}`, `-`/`:-`, `?`/`:?`, `+`/`:+`, nesting, `$$` | **Supported subset** — per-file/value-only, unset versus empty, explicit > process > `.env`; required/malformed errors are secret-safe; no shell substitution or pattern replacement. Lazy unused nested required evaluation differs from pinned CLI rejection |
| YAML quoting, flow/block collections, anchors/aliases, `<<`, `\|`/`>` folding/chomping | **Supported within bounded single-document Compose YAML** via maintained parser; invalid syntax/duplicates/cycles reject; no arbitrary tagged types or full Compose schema validation |
| `deploy.resources.limits.{cpus,memory}`, `cpus`, `mem_limit` | **Supported** |
| `deploy.resources.reservations.devices` requesting the `gpu` capability | **Supported** — mapped to all-GPU passthrough; `count`/`device_ids` narrower than all warn, since per-device selection is unavailable |
| `healthcheck` | **Supported subset** — native shell checks for baseline run/create flags; app backend for `CMD` argv, TCP probes and unsupported/unknown `start_interval`; unknown optional support is diagnosed |
| `depends_on` incl. conditions, `required`, `restart` | **Supported subset** — deterministic closure/order, required health/exit gates, optional dependencies and explicit dependency restart propagation; unchanged running peers are not disrupted by failed updates |
| `restart:` (`no`/`always`/`on-failure[:max-retries]`/`unless-stopped`) | **Supported** — new imports use native WSLC policies, including exact retry limits; saved legacy projects retain app-owned enforcement until explicit recreation |
| Project and targeted lifecycle, re-adoption | **Supported subset** — shared explainable plans, selective recreation, applied snapshots, preserved storage; restart is distinct from apply. See [intentional differences](COMPOSE-RECONCILIATION.md) |
| `cap_add`/`cap_drop`, arbitrary `devices`, `sysctls`, `privileged`, rootfs `read_only`, `init`, `pid`/`ipc`, `mac_address`, `logging` drivers | **Not supported** — not advertised in current CLI help; GPU and read-only mount support are separate |
| `scale` / `deploy.replicas` | **Local supported subset** — persisted operator overrides, stable per-instance ownership and shared reconciliation; unchanged instances retained. See [local scaling](COMPOSE-SCALING.md) for preflight, readiness and failure semantics |
| Swarm `deploy` | **Not implemented** — no scheduling, placement, replicated jobs, rolling updates or service VIP; only local `mode: replicated` accepted |
| Exit restarts after the app closes | **Supported** for native policies while the WSLC session runs; health auto-heal and saved legacy restart policies still require the app |

#### Native and app-owned health

`NativeHealthOptions` preserves Compose test argv, interval, timeout, start period, start interval,
retries and disable/NONE independently from restart budgets. WSLC `--health-cmd` is a shell check,
so `CMD` argv uses `ExecHealthAsync` without joining argv into shell source. Native selection uses
the baseline run/create health flags; unsupported or unknown `start_interval` selects the
whole app backend rather than dropping timing flags. Desired settings remain saved. App-owned
scheduling has 1-second resolution; sub-second interval limitations are diagnosed.

`StatusMonitor` owns `NativeHealthMonitor`: bounded fresh inspect (at most four concurrent,
3 seconds each / 8 seconds total), rotating work, explicit unknown failures and an absent/disabled
configuration cache keyed by container ID/generation. Port metadata caching is separate and never
supplies live health. Native starting/healthy/unhealthy/absent states do not change process state.
`HealthWatchdog` observes native results instead of issuing duplicate command probes; TCP checks,
auto-heal and legacy exit restart policies remain app-owned. New containers' exit restart policies
are engine-owned. Probe retries and restart budgets are independent.
`service_healthy` waits on the shared snapshots with verified startup ID, generation and freshness,
and blocks dependents on failure rather than optimistically starting them.

Native settings apply at creation, not live update. Existing incompatible/inherited checks remain
visible, while conflicting app command probes/auto-heal are suspended rather than duplicated.
The app never recreates an existing container solely to apply a health edit. Deferred create
enrollment is bounded and process-local, occurs only after successful start, and is cleared after
successful removal; Compose re-adoption restores saved desired configuration on a later app launch.

Controlled fixtures demonstrated starting -> healthy, unhealthy while running, explicit disable and
progressing native timestamps without app ownership. This was **not** an actual desktop close/reopen
trial or a packaged watchdog-lifecycle certification. Help fixtures are 3.0.1 recordings and do not
substitute for runtime validation on an installed engine.

### Diagnostics (`FileLoggerProvider`)

A dependency-free `ILoggerProvider` writes daily-rotated, size-capped logs (plus the debugger
output window in Debug builds). It resolves the **real** MSIX container path via
`ApplicationData.Current.LocalCacheFolder` so *Settings → Diagnostics → Open logs folder* points
at a path Explorer can actually open. Services log their previously-silent failures here.

---

## Notable design decisions

### The k3s status marker protocol

Each `wsl.exe` invocation pays cold-start/distro-attach overhead, so the status probes do the
install-check + service-state + resource-JSON in **one** shell script. The script emits sentinel
markers (`@@STATE=…`, including `starting` while systemd is still activating k3s, `@@NODES`,
`@@PODS`) that the C# side parses (`ParseState`). To keep the producer (shell script) and consumer
(C#) from drifting, both use the constants and helpers in **`K8sStatusProtocol`**; never hand-write
the marker strings.

### Installer trust (trust-on-first-use)

k3s is installed by the upstream `get.k3s.io` script running as root. Rather than piping
`curl | sh`, the app **downloads the script to a file, hashes it (SHA-256), and only runs it if
the hash matches a stored pin**. The first install records the pin (trust-on-first-use); later
installs/upgrades re-verify and only prompt the user if the remote script has *changed*. The k3s
**version** is a free parameter, so install and upgrade are unaffected. The pin lives in
`settings.json` as `K3sInstallerSha256`.

### async void handlers

Framework event signatures force some `async void` handlers. To stop a failing handler from
crashing the app, route the work through **`Helpers/UiSafe.Run`**, which awaits inside a
try/catch and logs failures. New `async void` handlers should follow this pattern.

### x:Bind in extracted UserControls

Section `UserControl`s (e.g. `K8sDashboardSection`) that need the page's view model expose it as a
**`DependencyProperty`** whose change callback calls `Bindings.Update()`, so compiled `x:Bind`
expressions re-evaluate once the host passes the view model in.

---

## Build, run, and package

- **Build:** `dotnet build -p:Platform=x64 -c Debug`
- **Run (dev):** `dotnet run -c Debug -p:Platform=x64` registers the debug MSIX identity and
  launches with package identity. A plain `dotnet build` leaves the registered loose-layout stale,
  so use `dotnet run` (or re-launch from the AppsFolder AUMID) after building.
- **Package:** publish profiles live in `Properties/PublishProfiles/`. The manifest publisher
  (`Package.appxmanifest`) must match the code-signing certificate used for a distributable MSIX.

### Testing against the installed engine

Unit tests run everywhere and never touch an engine. The opt-in `WslcRuntime` suite
(`tests/.../Runtime/Wslc301RuntimeTests.cs`) drives the real service code against the installed
WSL 3.1+ `wslc.exe`: native restart and restart policies, `--stop-timeout`, `--mount`, network create/connect/
disconnect, the `wslc events` stream (including reconnect without gaps or duplicates), native
copy on stopped containers, save/load and export/import, listing parity (`--digests`, `--all`,
`--size`, `system info`), log flags, the Compose importer→create path, settings-file editing on a
temporary copy, and the requirement service. Inline Compose configs are checked through the
real supervisor for exact UTF-8 bytes, read-only mounts, unchanged reuse, content-driven
replacement, persistence and restart behavior. General container checks use the preloaded
`nginx:alpine` image; the inline-config check uses preloaded
`mcr.microsoft.com/dotnet/sdk:10.0` (no pull). The suite names
every resource `wslcd-rt-<random>-*`, removes only what it created, and never pulls, pushes or
touches the real `settings.yaml`. It is skipped unless its own consent variable is set:

```powershell
$env:WCD_WSLC_RUNTIME = 'I-authorize-disposable-WSLC-resources'
dotnet test tests\WslContainerDesktop.Tests\WslContainerDesktop.Tests.csproj `
  -c Debug -p:Platform=x64 -f net10.0-windows10.0.26100.0 --filter Category=WslcRuntime
Remove-Item Env:\WCD_WSLC_RUNTIME
```

The separate Compose conformance harness has its own variable and prerequisites; see
[COMPOSE-CONFORMANCE.md](COMPOSE-CONFORMANCE.md). Enterprise-policy behavior (containers disabled,
registry allow list) needs `HKLM\Software\Policies\WSL` changes and must be checked manually from
an elevated prompt on a test machine; restore the original values afterwards.

---

## Conventions

- Nullable reference types and implicit usings are **on**; keep the build at **0 warnings**.
- File-scoped namespaces; one primary type per file.
- Prefer primary constructors for simple services; keep `_field` naming for classes that also hold
  non-injected state.
- All new external-process calls go through `ProcessExecutor` (or the `WslRootShell` helpers for
  k3s); never build a command line by string concatenation.
- Escape **every** value interpolated into a shell command; prefer `ArgumentList` where a shell
  isn't required.
- Log swallowed exceptions (at least at `Debug`) or leave a one-line comment justifying a silent
  catch.
