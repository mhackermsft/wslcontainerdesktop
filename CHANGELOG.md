# Changelog

Notable changes to WSL Container Desktop, newest first.

This file records what actually changed for someone using the app — new capabilities, fixed
behavior, and anything that alters defaults. Internal refactoring and test-only work are omitted
unless they change what you can do or what you should expect.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Each version links to its release,
where the signed MSIX and installation steps live.

## [3.0.0] — 2026-12-28

### Added

- **Simpler AI provider setup.** The selected provider's connection fields are visible together.
  GitHub Copilot offers a recommended app-managed setup, with manual CLI selection under Advanced.
- **Use an existing Copilot CLI.** Review and confirm detected external CLI files before the app checks
  their versions and selects the first match. Only local fixed-drive paths without links are eligible.
  Inspect detected paths or choose a specific file under Advanced.
  An empty selection now uses only the recommended app-managed CLI; select an existing external CLI
  explicitly if you previously relied on automatic discovery.
- **Assistant availability is easier to find.** The Assistant button appears when the provider and
  model are confirmed available. Capability checks run automatically when needed, with progress, cancellation
  and a contextual retry on failure; provider charges may apply. The panel explains when a different
  model is needed before sending. Availability is rechecked when returning to the app or saving settings
  after its previous observation expires.
- **AI credentials are protected on remote connections.** Saved API keys are sent only over HTTPS
  or to a loopback HTTP address. Endpoint and model edits take effect when the field loses focus.
- **Install compatible Copilot CLI** downloads the exact CLI version the app's Copilot SDK expects,
  verifies it against the release checksums, and keeps it in the app's own storage, where the CLI's
  self-update cannot replace it. Downloads require the release and its assets to be verified and at
  least seven days old.
  **Remove app-installed Copilot CLI** deletes it again.

- **Azure SQL Database template** in the **Azure** group. It runs Microsoft's Azure SQL Database
  container (public preview, `mcr.microsoft.com/mssql/azure-sql-db-server`) so you can develop
  against the Azure SQL Database engine locally. By default, connect to `localhost,14330` as `sa`;
  the port is published on loopback only because the default password is well known, and it does not
  collide with the SQL Server 2025 template on 1433. Saved settings and repeat launches can change
  the connection details.
- Run, create, saved-profile, Compose, Docker-run import, and dev-container workflows
  now support WSLC 3.1 Linux capability additions and removals through repeated
  `--cap-add` and `--cap-drop` arguments. Added names are preserved explicitly and
  never become defaults; invalid or policy-rejected requests are reported instead
  of being silently ignored.

- Custom network creation can opt into IPv6 when `wslc network create --help` advertises
  `--ipv6`. Older engines and the default IPv4 network behavior are unchanged; Compose IPv6
  `enable_ipv6`, subnet, and per-container address settings are not included; imports now warn
  when `enable_ipv6: true` is ignored.

### Changed

- **Windows proxy defaults are documented.** WSLC 3.1+ can discover Windows proxy settings for
  new containers and sessions. Explicit `HTTP_PROXY`, `HTTPS_PROXY`, or `NO_PROXY` environment
  entries still take precedence, including empty values used to clear an inherited setting.

- **WSL 3.1 or later is now required.** Update with `wsl --update` before using this
  version. If you need WSL below 3.1, install an older WSL Container Desktop release.
- Source builds no longer require a repository-pinned .NET SDK. Use a compatible .NET 10
  or later SDK published at least seven days ago; the release workflow checks publication
  dates before installing an SDK.
- New containers offer a simple **Restart policy** choice: None (default), On failure
  with an optional retry limit, Always, or Unless stopped. WSLC handles exit restarts
  even with the desktop closed, while its session runs. Policies are saved in run
  profiles and imported from `docker run --restart` and newly imported Compose projects.
  Remove-on-exit cannot be combined with a non-None policy. Existing Compose projects
  keep their legacy app-owned policy until explicitly reimported and recreated;
  health-check auto-heal remains separate and app-owned. Saving an existing container
  as a run profile captures its native policy and retry limit; incomplete restart
  metadata is reported for review. Changing an existing container's native policy
  requires recreation, not a stop/start.

### Fixed

- Compose import confirmation text no longer has ordinary words obscured when environment values
  happen to match parts of the message.
- **Copilot setup:** Newly installed external CLIs are detected when you choose to use an existing
  CLI, and an unavailable CLI no longer leaves Settings stuck in a busy state.
- Connecting a container to a network now resolves exact names, full IDs, and unique ID
  prefixes to the network's name. Ambiguous prefixes and already-connected networks are
  rejected with an explanation instead of passing an invalid or duplicate connection to WSLC.

- Copying an endpoint address now retains its explicit host port, including port 80.

- Switching the app language now updates activity and session freshness times and the title-bar navigation button's accessible name and tooltip; the Chinese notification help no longer contains untranslated wording.

- Compose shutdown durations with decimal points now import consistently across Windows
  regional formats. Invalid or out-of-range durations are reported instead of silently
  selecting a different timeout.

- Fractional Compose shutdown grace periods now round up to whole seconds, so containers
  receive at least the requested shutdown time.

- Container lifecycle actions are now bounded and cannot wait indefinitely or for hidden console
  input. Repeated forced removal is idempotent, and stop/start races wait safely in the app.

- Repeated template deployments choose unused named volumes instead of attaching to an existing
  volume with the generated name.

- Single-container templates propose independent storage when their requested named volume is
  already attached, and stop if approved storage changes before launch.

- Template and Compose deployments can keep the same host port for TCP and UDP while still
  detecting overlapping same-protocol bindings, including equivalent IPv6 addresses.

- Activity no longer labels image deletion, volume, exec, or unknown engine events as successful
  image pulls or engine startups. Activity retains exec events without recording their commands,
  supports actorless prune events, and preserves distinct nanosecond timestamps on replay. Live
  and historical events use WSLC JSON so multiline commands cannot become separate Activity rows.
  Replay replaces matching rows saved at rounded timestamps by older versions instead of duplicating them.
- Clearing Activity keeps cleared entries from returning after restart, including known entries with
  engine timestamps ahead of the Windows clock. If the app cannot save the clear marker, it leaves
  the timeline intact and displays an error. A damaged marker does not discard valid history.
- Compose containers with custom names now appear under their project when their applied
  identity and session are known. Older projects without recorded ownership remain standalone
  until reapplied to the original engine and session.
- The Containers page groups all verified replicas of an applied Compose service under
  their project, rather than showing extra replicas under Standalone.
- Image builds reject `-` as the build context with guidance to enter a folder path,
  rather than waiting for standard input that the app cannot provide.
- Routine status refreshes no longer repeatedly query Windows notification permissions,
  reducing notification-related background activity while preserving normal alerts.
- HTTPS-only services can now be opened directly from Endpoints, including on nonstandard ports;
  the existing Open action still uses HTTP.
- Invalid CPU limits from Run options and Compose imports are rejected before container creation
  with guidance in English and Simplified Chinese. Valid fractional limits are passed to WSLC
  unchanged, including values at its nanoCPU boundary.
- Activity search and category filters now respect the paused timeline; new events appear on resume.

## [2.5.0] — 2026-12-01

### Security

- Stopping, restarting, or removing the app-managed Ollama runtime disconnects a selected provider
  using its local address and drains active AI requests before releasing the port. This also applies
  when its session stops or WSL shuts down.

### Added

- **Resource pages show active sessions together.** Containers, Images, Volumes, Networks, and
  Endpoints include a Session column; opening or refreshing a page may wake an idle session.
  Row actions target their resource's owning session.
- **Manage app-created sessions** on the WSL Engine page, including stopping or restarting them
  and choosing whether to keep their data when removing them. App-created sessions reopen when
  the app starts. Sessions created elsewhere can be stopped without deleting their data.
- **Choose a session for new containers, images, volumes, networks, new or unassigned Compose projects, registry actions, local AI setup, and cleanup**
  when multiple sessions are active. A single active session is used automatically; a new workload
  starts Default CLI if none are active. Cleanup and sign-out require a running session, and saving
  a Compose import does not start one.
- **Dev Containers remember their owning session.** Existing unassigned workspaces choose a session
  before their first action; an existing container must be verified before it can be changed.
- **Assistant actions choose a session when needed.**
  Saved Compose projects continue to use their assigned session.
- **Filter and sort resource lists** on Containers, Images, Volumes, Networks, and Endpoints.
  The compact filter button opens search and sort options; sortable headings remain available in
  table views. An active filter is indicated on the button.
- **Automatic actions identify their owning session.** Older health and restart rules, Compose
  projects, and automatic-start history stay paused until assigned on the WSL Engine page.
  A persistent warning and Windows notification call attention to actions that need a choice
  or are waiting; the in-app warning remains if notifications are disabled.

### Changed

- **The shell status indicator now covers all observed sessions**, not just the Default CLI session.
  Hover for per-session status, container counts and check times, or click for a persistent details
  panel with a link to the WSL engine page. Paused and stale sessions are distinguished from failures.
  The indicator reuses existing observations without extra polling or waking sessions.
  Removing a session is shown as normal progress, not a new problem; completed removals update
  the indicator immediately instead of waiting for the next background scan.
- **Stopping a session pauses its automatic actions without an attention warning.**
  Starting it again retries remembered automatic-start work and resumes supervision without
  requiring a manual retry. Real failures and unassigned older actions still appear when needed.
  Attention-banner buttons now use the standard inline action layout.
  Normal restarts also wait for a fresh observation before reporting availability problems,
  avoiding a brief false warning and Windows notification while supervision reconnects.

- **Lower multi-session monitoring overhead.** Sessions tracked only for automatic startup use
  batched container lists without health inspections or idle health/restart watchdogs. Startup scans
  have a five-second budget and rotate deferred sessions, preventing a slow startup-only session
  from indefinitely delaying the next supervision sweep.
- **Dashboard refreshes do less work.** Container inventories still refresh about every 15 seconds,
  while image, volume and network inventories are reused for up to a minute. Statistics wait two
  to five seconds between batches depending on the number of reporting sessions; an empty dashboard
  waits 15 seconds. Refresh still requests a full current inventory.
- **Returning to resource pages reuses complete inventory up to 15 seconds old.** Container sizes
  are scanned only on Refresh, not when opening or showing the page. GPU/network checks load only
  for rows on screen, with at most four active checks; scrolling away cancels their work. Bounded,
  identity-qualified GPU results are shared between pages. Container detail and size checks cancel
  when hidden or when leaving the page.

- **Disk usage opens with all active sessions** instead of asking for a session. Partial scans are
  labeled; cleanup still chooses and confirms one session at a time.
- **Registries opens its shared list without a session prompt.** Choose a session when checking
  login status or performing a session-specific sign-in or sign-out.
- **There is no global management-session selector.** Choose a session when an action needs one;
  existing resources and projects keep their owner. Registry status checks and Compose session
  restarts also select their target at the point of use.
- **Activity includes recent events from active sessions** while the page is visible, identifies
  their session, and reports incomplete reads. Checking sessions can wake idle session VMs.
- **Default CLI status and availability notifications identify that session**, rather than implying
  that every active session has gone down.
- **The dashboard now summarizes all active sessions**, including session-qualified live
  performance. It identifies incomplete data and can wake idle sessions while visible.
- **Automatic actions follow their containers across available sessions.**
  Restart-on-launch tracks running containers across sessions when enabled.
  Background observation can wake idle sessions and use additional power and resources.
- **Containers remain in a table at narrower window widths**, with cards reserved for smaller layouts.
- **Compact image, volume, network, and endpoint views keep their row actions visible** instead of
  clipping the right side of the table.
- **Older activity events and stopped-container notifications without a recorded session no longer
  open logs automatically.** Choose the container from the combined list to avoid opening another
  session's logs. New engine events and stopped-container notifications remember their session.

### Fixed

- **Settings fit and remain accessible when switching languages.** Screen readers now identify
  Settings controls, sortable column headings, and actions across the app in the selected language.
  Endpoint links announce their addresses, and template launch buttons identify the template.
  The template editor's icon choices also have localized screen-reader names, and it explains
  which required field is missing instead of silently ignoring Save. Built-in category suggestions
  follow the selected language without changing saved category names.
  Kubernetes section names switch languages without changing the selected section. Chinese registry
  and endpoint labels use consistent terminology.
- Restarting a session now leaves its containers stopped as confirmed; failed stop, kill, or remove
  actions no longer erase automatic-start history, and slow session observations no longer starve
  the remaining sessions.
- Automatic-start warnings clear when their pending work is resolved, and a queued restart no longer
  uses a policy that has since changed.
- Combined session summaries use clear count labels for both singular and plural totals.
- Live container updates no longer attach a recreated session's containers to its previous
  session identity. Refresh the resource page to load the replacement session safely. Delayed
  discovery and inventory reads no longer overwrite newer session status or container lists, and
  live updates received during a refresh are retained.
- Dashboard inventory scans stop when leaving the dashboard or hiding the window, unless
  another page still needs the same scan.
- Dashboard statistics and GPU checks cancel active and queued reads when the window is hidden,
  minimized, or the display turns off, avoiding unnecessary session activity until it is visible again.

- **Automatic start no longer starts a different container with the same name.** A missing or
  unidentifiable saved container stays pending for review rather than transferring its restart intent.
- **Cleanup and sign-out offer only active sessions**, and actions reject sessions whose identity
  cannot be verified. Shared registry entries can be removed without starting a session; unlike
  before, removing an entry leaves credentials in place, so sign out first to remove them.
- **Disk usage no longer counts unknown image usage or unknown and paused container states as
  reclaimable.** Image tags that may have moved are treated as unknown, not as proof that an image
  is unused. Leaving Disk usage cancels its pending scan.
- **Navigation status messages no longer run off the sidebar.** The sidebar is narrower, and long
  status details wrap with the full message available on hover.
- **Local AI settings no longer claim Ollama is selected as the provider** merely because a
  same-named container exists; ownership is checked before the app manages that container.
- **The selected AI provider label updates when the display language changes**, without changing
  the provider selection.
- **Compose project status no longer reverts to an older result** when page refreshes overlap.
- **Local AI availability no longer reverts to an older scan** after another scan or setup/removal.
- **Stopping the default CLI session now shows progress and recovery guidance** instead of
  treating the intentional stop as an engine outage. Its data and automatic-start history are kept;
  while the app stays open, use Start or Resume in the session list to let it use that session again.
- **Dashboard performance stays in a table while navigation is expanded**, and stable readings no
  longer flash back to “Reading live statistics” on every inventory refresh.
- **Creating a container in a newly observed session no longer triggers a false automatic-action
  warning** while automatic-start tracking initializes. Real session and recovery failures still
  need attention.
- **Removing a session no longer raises misleading warnings while it is being removed.**
  Existing and unrelated problems remain visible, and interrupted removal still needs attention.
- **Session removal shows progress and clears its automatic-start tracking.** Removing a session
  clears its tracking when its owner can be identified. For sessions removed earlier, you can explicitly
  forget their tracking without deleting container data or other settings.
- **Uploading files to containers in named sessions works correctly.** The upload keeps its
  original session target while the archive is prepared.
- **Session changes no longer publish stale container status or reuse another session's event
  cursor.** A chosen session is rechecked before an action, rather than silently switching to
  Default CLI if it disappears.
- **Reclaim Space and template operations keep their original session throughout multi-step work.**
  Reclaim Space scans the chosen session before confirmation and refuses stale session data.
- **Volumes and Networks reject rows from an earlier session or engine** and keep multi-step
  operations targeted to their original selection.
- **Image and container operations reject stale rows after a session change.** Container log
  streams now follow the container's owning session, and staged file previews are kept separate by session.
- **Automatic-start history and manual-stop intent no longer leak between sessions.** Assigned
  automatic-start work waits for its session instead of creating a replacement, and failed settings
  saves are visible. Unreadable settings are preserved, with automatic actions paused and a warning
  explaining that the settings need repair.
- **GitHub Copilot works with Copilot CLI 1.0.113 and later.** These CLIs speak a newer SDK protocol,
  so the provider failed with "SDK protocol version mismatch: SDK supports versions 3-3, but server
  reports version 4." The app now uses Copilot SDK v2, which **requires Copilot CLI 1.0.113 or later**;
  an older CLI now shows "Copilot CLI not compatible" with a way to fix it.
- **The `auto` Copilot model is no longer reported as unavailable** when the Copilot CLI returns an
  empty model list, which also stopped assistant chats from starting.

## [2.4.0] — 2026-10-22

### Added

- **Compose imports inline `configs.content`**, including multiline JSON such as pgAdmin's
  `servers.json`, and mounts it read-only at the service's requested path. Saved projects
  retain resolved content locally in plaintext; reviewed updates replace only affected
  containers, and config payloads are withheld from compatibility previews and assistant results.

### Fixed

- **Compose recognizes local paths as bind mounts when long-form mounts omit `type`.**
  Resource discovery no longer depends on English engine error messages, so localized
  Windows installations can provision missing networks and volumes. Failed inventories
  block deployment, and resources appearing during a create race must have verified project ownership.
- **Docker Hub login corrects uppercase and full-width usernames** before sending them to
  the engine, including when adding a registry and logging in immediately. Other registries
  preserve username case and characters. Authorization-header errors show credential guidance.
- **Registry logout now confirms that stored credentials are gone.** An already absent login
  completes normally, while engine errors, remaining credentials, and unreadable credential
  metadata keep the registry entry and its login state intact. Docker Hub logout checks its
  independent engine keys without treating similar private-registry hostnames as Docker Hub.
- **Removing a registry whose logout cannot be confirmed now offers "Remove anyway"** instead of
  leaving the entry stuck in the list. Choosing it removes the entry and notes that its stored
  login may remain. An unexpected logout error is reported in a dialog instead of being lost.

## [2.3.0] — 2026-10-13

### Added

- **The About page includes the build's short commit hash after the app version**, making it
  easier to identify the exact build when reporting a problem. Builds without an embedded commit
  hash continue to display the version alone.

- **A UI language setting at the top of Settings** lets you choose **System default**,
  **English**, or **简体中文 (Simplified Chinese)** without restarting. Navigation, pages,
  dialogs, assistant controls, status messages and notifications follow that choice.
  Technical names such as WSL, Docker, Compose, Kubernetes, Ollama, API, JSON and YAML
  keep their established spelling.

- **Language changes refresh Settings, navigation and existing controls in place,**
  preserving unfinished input, selections and operation state.
- **System default resolves Windows' display language independently of a saved app
  language override.** The preference survives relaunch, and startup resolves it to a
  supported language tag before creating the UI.
- **Language and theme choices stay visible when their menus close.** Translated option
  labels update without clearing selection or changing the selected theme.

### Fixed
- **The release installer downloads its missing files automatically.** Download only `Install.ps1`;
  it fetches the certificate and MSIX for its own release, while matching local files still work
  offline. Saved scripts stay pinned to their original version; download a fresh helper from the
  latest stable release to install that version
  ([#132](https://github.com/mhackermsft/wslcontainerdesktop/issues/132)).
- **Installer validation happens before certificate trust.** The helper verifies the release
  assets and package identity, elevates only certificate import, and installs the app in the
  original user's session. Older maintenance releases no longer replace a newer stable release
  as the latest installer download.
- The unstamped repository installer refuses certificate trust; use a release's pinned helper
  for online or offline installation. Release publication is serialized to prevent competing
  releases from changing "latest" out of order.

## [2.2.1] — 2026-10-12

### Added
- **Switch container sessions** on the WSL Engine page to view and manage containers created by
  apps using the WSL Containers API, separately from the default CLI session.

### Fixed
- **Re-enabling animations no longer leaves selection bars beside every navigation item.**

## [2.2.0] — 2026-10-07

### Changed
- **Images, Networks and Volumes lists refresh without flicker.** Switching back to these pages
  keeps your scroll position and no longer shows "Loading…" over a list you already have. The
  Images page loads faster because it fetches images and container usage at the same time, and
  the Volumes page loads faster because it inspects several volumes at once instead of one by one.
  Images and Networks pages are also kept alive between visits, so returning to them is instant.

### Added
- **Option to turn off animations** (Settings → General). Switching sections no longer has to
  slide the page and its lists in, and the navigation highlight stops sliding between items; turn
  "Animations" off for instant, animation-free navigation
  ([#129](https://github.com/mhackermsft/wslcontainerdesktop/issues/129)). The default is
  unchanged (on). Progress indicators still animate, and dialogs and menus keep Windows' own
  open animation.
- **Container health changes appear in Activity on WSL 3.0.2.** WSL 3.0.2 reports when a
  container's health check turns healthy or unhealthy. These now show in the Activity timeline,
  with unhealthy marked as an error; before, they were silently dropped. WSL 3.0.1 is still
  supported; it doesn't report these changes.

### Fixed
- **Stopping a container showed a duplicate "stopped" entry in Activity on WSL 3.0.2.** WSL 3.0.2
  reports a stop as both "die" (with the exit code) and "stop"; Activity now shows it once.
  WSL 3.0.1 is unaffected.
- **The app could get slower the more often you opened the Containers page.** Each visit left a
  hidden copy of the page alive and updating in the background with every container change; old
  copies are now released when you leave the page.

## [2.1.0] — 2026-10-06

### Fixed
- **The display didn't turn off, and the PC didn't go to sleep, while the app was running**
  ([#126](https://github.com/mhackermsft/wslcontainerdesktop/issues/126)). If you have a WSL 2
  distribution set as WSL's default, the app's background Kubernetes status check started that
  distribution about every 16 seconds, even if k3s wasn't installed. In controlled testing,
  repeated starts reset Windows' display and sleep timers. They also cost CPU,
  and with k3s installed it restarted k3s each time. The background check no longer starts any WSL
  distribution during normal idle polling, and the app holds nothing that keeps the PC awake.
- **Kubernetes startup checks stop if their WSL session ends**, rather than restarting the
  distribution after `wsl --shutdown`. Refresh or Start reconnects explicitly. Quickly leaving
  and reopening the page no longer strands its startup watcher, and an older status response
  cannot undo a completed Stop.
- **Stop no longer waits indefinitely behind a stalled Kubernetes status check.** Lifecycle
  actions cancel the active check, and status commands also have a timeout. Failed or unrecognized
  status output no longer reports a running cluster or clears the remembered Stop choice.

### Changed
- **The background Kubernetes check only looks at the distribution where k3s was seen installed**,
  and only while the app is keeping that distribution running. If you have never installed k3s, the
  app no longer touches your WSL distributions in the background at all. If k3s was installed before
  2.0.1, or by hand, the footer status appears after you open the **Kubernetes** page once. When the
  running list confirms the distribution isn't running, the footer says **Kubernetes: not running
  (<distribution> is stopped)**. When the app has no session holding it (for example
  after `wsl --shutdown`), the footer says **Kubernetes: not kept running**; opening the
  **Kubernetes** page checks it and keeps it running again.
- **While the app is running, it keeps your k3s cluster's WSL distribution running**, so pods
  don't stop when WSL would otherwise shut an idle distribution down. It does this with one idle
  WSL session instead of starting the distribution over and over, so display sleep and standby
  still work. **When you quit the app, WSL stops the distribution once it's idle (after 15 seconds
  by default), and k3s and its pods stop with it**, just as when you install k3s yourself. To keep
  k3s running without the app, set `instanceIdleTimeout=-1` under `[general]` in
  `%UserProfile%\.wslconfig` (it applies to every distribution). The Kubernetes page's info button
  explains this.
- **Stop on the Kubernetes page is now remembered.** A cluster you stopped isn't started again the
  next time the app starts, or when you open the **Kubernetes** page, and the footer shows
  **Kubernetes: stopped**; click **Start**, or reinstall, to have it kept running again. Like any
  k3s install, k3s itself still starts whenever something else starts its distribution, such as a
  terminal; when the **Kubernetes** page then finds it running, the app keeps it running again.
- **Kubernetes now shows Starting** while k3s comes up after its distribution starts, for example
  when the app launches or when you open the Kubernetes page after WSL stopped the distribution.
  Previously the page could show **Stopped** with a **Start** button during those seconds. The page
  keeps checking while visible until k3s is up, however long that takes, provided its WSL session
  remains held.
- **Live stats and Kubernetes lists pause when you can't see the app.** The Dashboard and
  container stats and the Kubernetes page no longer poll while the window is hidden in the tray,
  minimized, or the display is off, and they refresh as soon as the window is visible again.
  Container health checks, restart policies, notifications and the tray icon keep working as
  before.
- **Uninstalling k3s from the app forgets the distribution it was installed in**, so a new install
  uses WSL's default distribution again.

## [2.0.1] — 2026-10-01

### Added
- **Settings → About** now has **View on GitHub** and **Report an issue** links.

### Changed
- **Updating WSL** (from the WSL 3.0.1 requirement screen or the **WSL engine** page) now tells you
  up front that Windows will ask for administrator permission. While the update runs, the app shows
  how to find the prompt — often only a flashing shield icon on the taskbar — and says when Windows
  is waiting for you to approve it, instead of showing only a spinner. If the update fails after
  that prompt appeared, the error explains how to try again.
- When no WSL distribution can host Kubernetes, the **Kubernetes** page explains why and how to
  fix it, and no longer offers **Install**. This covers:
  - no distribution installed;
  - no default distribution set;
  - a WSL 1 distribution (k3s needs WSL 2);
  - a default distribution that belongs to another tool, such as Docker Desktop's `docker-desktop`.
    Previously k3s could be installed into it.

  Containers aren't affected: WSL containers run in their own VM and never needed a distribution.
  The background Kubernetes check also stops launching `wsl.exe` in this state.
- Kubernetes now remembers which WSL distribution it was installed in, and shows that distribution
  by name. Previously, changing WSL's default distribution made an existing cluster look
  uninstalled and offered to install a second one. Existing clusters are remembered the next time
  you open the Kubernetes page. If that distribution is later removed, **Use the default
  distribution** switches back to WSL's default.
- Installing Kubernetes into a distribution without systemd now stops before downloading anything,
  and says how to turn systemd on, instead of failing partway through the k3s installer.

### Fixed
- With no WSL distribution installed, the **WSL engine** page listed the lines of wsl.exe's "no
  installed distributions" message as if they were distributions. It now says none are installed,
  and that containers don't need one (#124).
- On Windows in some display languages (for example French, Japanese, Russian, Chinese), the
  **WSL engine** page showed the kernel version as "Unknown". On Traditional Chinese it also couldn't
  read the installed WSL version, so the WSL update check failed. Both versions are now read
  correctly in every language WSL supports.

## [2.0.0] — 2026-09-30

Built for **WSL containers general availability**. WSL Container Desktop now requires **WSL 3.0.1 or
later** and uses the full `wslc` command set from that release. See Microsoft's
[GA announcement](https://blogs.windows.com/windowsdeveloper/2026/09/29/wsl-containers-now-generally-available/).

### Changed

- **WSL 3.0.1 or later is now required.** When WSL is older, `wslc.exe` is missing, or your
  organization has turned WSL containers off, the app shows a **WSL 3.0.1 or later is required**
  screen with **Update WSL** (runs `wsl --update`) and **Re-check** buttons instead of the container
  pages, and stops polling the engine until the requirement is met. Settings, the WSL engine page,
  About, and Kubernetes remain available. Update with plain `wsl --update`; `--pre-release` is no
  longer needed.
- **WSL updates default to the stable channel.** The toggle is now called **Include early-access
  (pre-release) WSL builds**. If you turned on pre-release updates to get the container preview, the
  app turns it off once after this update; turn it on again if you still want early-access builds.
- **Restart uses the engine's own restart**, which also starts a container that was stopped.
- **Files tab transfers always use native `wslc container cp`**, so uploads and downloads work on
  stopped containers and containers without a shell.
- **Compose services always join all their networks natively**, with per-network aliases and static
  IPv4 addresses.
- **Compose `stop_grace_period` is now passed to the engine** as `--stop-timeout`, so the engine
  honors it on every stop, including stops that don't go through the app.
- **Compose long-form volumes and `docker run --mount` imports run as native `--mount` options**
  instead of being converted to `-v`. `bind.create_host_path`, `volume.nocopy`, and `tmpfs.size`
  are ignored with an import warning because WSL 3.0.1 rejects them.
- **Container exit notifications arrive sooner**, because live engine events trigger an immediate
  refresh, and are limited to one per container per minute. Containers you stop or remove from the
  app still don't trigger one.
- **Windows 10 is supported** alongside Windows 11, as WSL containers are; it is less tested than
  Windows 11.
- **The ↓ Update badge on an image is now a button.** It looked clickable but did nothing; clicking
  it now pulls the newer version (the same as **Pull update** in the row's **⋯** menu).
- **Click a container in the Dashboard's live performance table** to open its detail page, the same
  as clicking it in the Containers list.
- **Push sends the image where you choose, and checks that you can.** Before, pushing an image
  pulled from another registry (for example `ghcr.io/…`) kept that registry in the name, so the
  **Registry** choice was silently ignored and the push went back to the original publisher. Now
  the chosen registry always decides the destination and you edit only the name inside it. The
  dialog shows whether you're signed in — and won't push to Docker Hub or a registry that says
  you're signed out, with a link to the Registries page — and for Docker Hub it adds your username,
  which Docker Hub requires.
- **Build no longer looks like it needs a registry.** The registry choice is now optional and
  defaults to keeping the image on this PC; it only appears when you have added a registry other
  than Docker Hub (choosing Docker Hub never changed anything). The dialog says that nothing is
  uploaded, and tells you which field is missing instead of doing nothing.
- **Actions only appear when they can work.** **Open in browser** is hidden unless the container is
  running with a published port (it used to do nothing), **Kill** and **Attach** are hidden for
  stopped containers, and a stopped container's Files tab explains why its files can't be listed
  instead of showing an empty list, and hides **New folder**.

### Added

- **Networks: a Used by column.** Each network now lists the containers attached to it, including
  stopped containers that rejoin it when they start, so you can see what a network is for before
  removing it.
- **Live engine events.** The app follows `wslc events`: the UI refreshes as soon as a container or
  network changes instead of waiting for the next poll, and polling slows down while the stream is
  connected. The **Activity** page shows container and network events live — with a **Network**
  filter, free-text search, **Pause**, a connection indicator, and the last hour of events when first
  opened — and clicking a container event opens that container.
- **Container environment details for diagnosis.** The `wslc` and session-manager versions and
  active sessions (from `wslc system info`) are included, with your user folder masked, in AI
  diagnostics and a read-only assistant tool.
- **Container storage location.** See where the default session keeps images, containers, and
  volumes and how big its disk is, **Change location…** to an empty folder, or **Reset to default**.
  Existing data is not moved; the session restarts before the new location is used. The session's
  CPU, memory, disk-size, binding-address and credential-store settings are shown under **Container
  session settings**, with **Edit settings file** for changes.
- **Organization policy support.** The requirement screen explains when WSL containers are
  disabled by policy. With a registry allow list in effect, the Registries page lists the approved
  registries, pulls/pushes/runs/template launches/Compose deployments that use any other registry
  stop with an explanation before contacting it, and **Build** is disabled because WSL refuses
  builds under an allow list. Engine policy errors are shown in plain language.
- **Networks** section on a container's **Summary** tab: see attached networks, **Connect to network…** with aliases
  and a static IPv4 address, and **Disconnect**.
- **Create network** options: **internal** networks and, under **Advanced options**, subnet,
  gateway and IP range (checked before the network is created), driver options (`-o key=value`)
  and labels. Compose network `driver_opts`, `internal`, and `labels` are applied too.
- **Stop timeout** (`--stop-timeout`, `-1` to wait indefinitely) in the Run dialog, saved run
  profiles, `docker run` imports, and profiles captured from existing containers.
- **Pull and push all tags** of a repository.
- **Images:** **Copy digest** in the row's **⋯** menu, **Save to file…**, and an **Import** menu
  with **Restore saved images…** (brings back a file made with **Save to file…**) and **Create image
  from exported files…** (makes a new image from a container's **Export filesystem…**; only the
  files are kept). Each option says which action makes its file, and after saving or exporting the
  status line tells you which option brings it back.
- **Containers:** a **Size** column (the writable layer; hover it for the virtual size too),
  writable and root-filesystem size on the detail page, and **Export filesystem…** and **Attach to
  main process…** in the **⋯** menus (on a container's page and in the list) — Attach connects a
  terminal to the container's main process and only appears while it is running.
- **Logs:** an optional **timestamp** on each line (the clock button), including for followed logs.
- **Files:** **Download by path…** fetches a file or folder you know the path of, even from a
  stopped container, whose files can't be listed. It is on the empty Files tab of a stopped
  container and in the file list's right-click menu. Downloads of a symbolic link fetch the file
  it points to.
- **Disk usage** reports the exact space held by stopped containers and shows the container storage
  location.
- The engine path in Settings accepts the `container.exe` alias as well as `wslc.exe`.
- **Engine options explained in place.** Checkboxes, switches and fields whose effect isn't obvious
  — such as **All tags**, **Remove when it exits (--rm)**, **Stop timeout** and **Internal
  network** — have an (i) next to them: hover for a quick explanation, or click it (or press Enter)
  for the details: what the flag does, when to use it, and any catch, such as **All tags** dropping
  the tag you typed. Buttons such as **Restart**, **Kill**, **Export filesystem** and **Change
  location…** show the same explanation when you hover over them.
- **Images: one Import menu.** The load and import actions are together under **Import**, whose
  tooltip explains which to use. The Images toolbar now wraps on narrow windows instead of cutting
  off **Prune** and **Select**.

### Fixed

- **Bringing up a Compose project that publishes a port works when it is already partly running.**
  The review counted the project's own running container as "another running instance" using the
  port, and blocked the apply with no way forward except bringing the project down first.
- **A failed Compose service now shows why it failed.** When a service's container couldn't be
  created, the app reported "Cannot inspect a partial Compose run: Object not found" instead of the
  engine's actual error, because it didn't recognize how WSL 3.0.1 reports a missing container.
- **Windows updates, sign-out and shutdown no longer wait on the app.** With **Minimize to system
  tray on close** on, the app ignored Windows' request to close, so installing an app update, signing
  out or shutting down waited about 40 seconds, reported the app as not responding, and then ended it
  without cleanup. It now closes promptly and cleanly when Windows asks.
- **Several ports, environment variables or volumes in the Run dialog.** Entering one per line in
  the **Run a container** dialog ran them together into a single invalid entry, because the dialog
  only recognized one kind of line break. Each line is now its own entry.
- **The GPU badge on a container's page is no longer cut off.** When the action buttons needed the
  room, the container name, state and **GPU** badge were clipped; now a long name is shortened with
  "…" (hover to see it) and the badges always stay visible.
- **Container logs are in the order they were written.** A container's normal output and its error
  output were replayed separately, so older lines could appear below newer ones — for example
  nginx's startup messages after requests made an hour later. The replayed log is now sorted by the
  engine's timestamps (still hidden unless you turn on **Show timestamps**).
- **The Activity timeline stays newest-first.** Events that arrived late, such as ones replayed
  after reconnecting to the engine, were added at the top regardless of when they happened.
- **Compose containers show their image name.** Containers started by a Compose project listed a bare
  image ID (such as `7c07d11b694d`) in the Containers list; they now show the name, such as `mysql:8`.
- **A Compose project's status is no longer cut off**, for example "Running (2/2 instances)".
- **Clicking the highlighted navigation item goes back to its list.** On a container's page,
  clicking **Containers** in the navigation did nothing; it now returns to the Containers list.
- **The dashboard's container count is labeled.** The total under the running count read as a bare
  number; it now says, for example, "of 7 total".
- **Screen readers announce list rows by name.** Rows on most pages — containers, images, volumes,
  networks, endpoints, activity, registries, Compose projects, templates, Kubernetes resources and
  the assistant's chat — were announced by Narrator as internal type names.
- **The assistant no longer says a tool "finished" when it was never run.** A tool call rejected
  before running (for example, with arguments the tool does not accept) is now labeled **Tool was
  not run — show why**, and one that failed part-way **Tool failed — show details**.

### Removed

- **Support for the WSL 2.9.x container preview**, together with the fallbacks that existed for it:
  the shell-based (exec/base64/tar) file-transfer path, first-network-only Compose deployments, and
  prunes without `--force`. Browsing, text preview, path editing, and filesystem diff in the Files
  and Changes tabs are unchanged and still need a running container with a shell.
## [1.9.1] — 2026-09-24

Fixes **Prune** hanging forever on WSLC 2.9.12 and later, and stops the app from waiting on input
it can never receive.

### Fixed

- **Prune no longer hangs on WSLC 2.9.12 and later.** These engines ask "Are you sure you want to
  continue? [y/N]" before pruning, on a console nobody could type into, so **Prune** on the
  Containers, Images, Volumes and Networks pages — and **Reclaim space → Prune all** — stayed busy
  forever and removed nothing. The app already asks you to confirm, so it now passes `--force` to
  engines that support it. Older engines, which don't prompt, run exactly as before. If the app
  can't tell which kind of engine it has, it prunes nothing and says why rather than guessing.
- **An unexpected engine prompt can no longer freeze the app.** Prunes and deletes now run without
  a console to wait on, so a confirmation prompt fails with an explanation instead of looking like a
  success that did nothing. They also give up after 10 minutes instead of waiting indefinitely.

### Changed

- **Keep STDIN open (-i) now requires Run in background (-d).** In the foreground, `-i` left the
  Run dialog's command waiting for terminal input until the container exited. The dialog now
  explains this and disables **Run** until `-d` is on; a saved profile with that combination is
  refused with the same explanation.
- **Importing `docker run -it …` runs the container in the background with STDIN kept open**, with
  a note saying so, instead of starting a foreground run that could never receive input. Open a
  terminal to the container to use its shell. Imports without `-i` are unchanged — a plain
  `docker run image cmd` still runs in the foreground.
- **A Dockerfile path of `-` is refused.** It means "read the Dockerfile from standard input",
  which the app cannot supply, so the build waited forever; enter a file path instead.
- **Exiting the app now stops the engine commands it started.** Previously a stuck or long-running
  `wslc` command (for example an image pull or build in progress) kept running hidden after the app
  closed. Containers themselves keep running, and terminal windows opened from the app are not
  affected.

## [1.9.0] — 2026-09-23

The app can now **update itself** from GitHub releases, and **Set up Ollama** is a true one-click
local AI setup. Install this release manually; from the next release on, the app offers updates
itself.

### Added

- **The app can update itself.** Each time it starts it checks GitHub for a newer release; when there
  is one, a bar at the top of the window and a Windows notification offer **Update now**, which
  downloads the release, closes the app, installs the update and reopens it. It refuses any package
  that is not a newer build of WSL Container Desktop signed with the same certificate as your
  installation. Running containers are not stopped; Kubernetes port-forwards are. The launch check is
  **on by default** — it contacts `api.github.com` once per launch (retrying a few times if the
  network isn't ready) — and can be turned off, or run by hand, under **Settings → About**. Copies
  installed from a local development build can see updates but not install them. Updates start
  working from the release after this one, since this release must be installed manually.

### Changed

- **Set up Ollama is now one click.** If the Ollama image isn't on your machine, setup downloads
  `ollama/ollama:latest` itself (a few GB), showing how many layers are downloaded, and carries on,
  instead of stopping with "The Ollama image is not on this machine yet… Setup does not download
  images on your behalf." An Ollama image you already have is used as is, never re-downloaded. If the
  download fails, setup says why and nothing is created.
- **Set up Ollama works on older WSL container engines.** Engines whose `create` command has no
  `--pull` option were refused with advice to "prepare the runtime manually with an age-audited
  image"; setup now runs on them too.

## [1.8.1] — 2026-09-15

### Security

- **Container file exports cannot use Linux filenames to escape the Windows destination folder.**
  Legacy downloads and automatic drag-out staging now share the native path's protections, reject
  Windows device/alternate-stream names and ambiguous filenames, and refuse existing host symbolic
  links in destination paths. Both backends require a folder below the drive or share root.
  Legacy directory archives are also checked before extraction so crafted member or link names
  cannot overwrite files beside the requested source folder.
- **Dev-container host commands now require explicit approval on every start or rebuild.**
  The confirmation identifies the Windows workspace and exact `initializeCommand` hooks instead
  of treating a generic import confirmation as permission to run host commands. Declining stops
  the operation before host commands or container changes. Host initialization now rejects
  UNC, device, extended-length and overly long workspace paths instead of letting CMD silently
  execute in a different directory.

### Fixed

- **Disk usage offered space it could not free.** Every untagged image counted as reclaimable, but
  an image a container still holds cannot be pruned — and pulling a newer tag leaves the previous
  image untagged, so an image is routinely dangling *and* in use at the same time. "Remove dangling
  images" then freed nothing and the row stayed put, which looks exactly like a page refusing to
  refresh. Those images are still listed, but no longer counted as reclaimable, and the card says how
  many are being held back.
- **Images now say which container is using them.** A dangling row read `<none>` in both the
  repository and tag columns, which says an image is untagged but not why it is still on disk or why
  removing it fails. Rows in the Images list and the disk-usage dangling list now show "In use by
  &lt;container&gt;".

## [1.8.0] — 2026-09-14

The largest set of changes so far. The **Container AI Assistant** grows from a
chat box into a permissioned tool-calling agent, **Docker Compose** support becomes substantially
more faithful to the spec, and the **Templates** gallery gains a set of Azure emulators.

### Added

- **Deployments no longer disturb what is already running.** Launching a template, and asking the
  assistant to run a container or deploy a container template, take a free container name
  (`sqlserver-2`), free host ports, and their own named volumes instead of colliding. A repeat launch
  of a Compose template becomes its own project, with its own network and any pinned
  `container_name` moved too. Previously a name clash was either an error the assistant resolved by
  stopping and removing the container in its way, or a prompt to "Replace" the running deployment.
  (Importing a Compose file by hand still asks you to name the project, and assistant-deployed
  Compose stacks show what they will create or reuse in the compatibility review.)
- **A template can be deployed more than once.** Launch stays available after the first deployment
  and confirms what the repeat will run before starting it. The card counts the deployments, and
  Remove asks which one — leaving the others running. Deleting a deployment's data volumes reads the
  mounts of the container actually being removed, so a repeat cannot destroy the first one's data.
- **Assistant permissions are now a capability, not just a prompt.** *Allow the assistant to delete
  things* is off by default: until it is on, removing containers, volumes, networks, Kubernetes
  resources, or bringing a Compose project down is refused outright, and those tools are not even
  offered to the model. A separate *act without asking* switch waives approval prompts without
  granting deletion.
- **Compose compatibility review before deployment.** Generated and template Compose stacks now show
  exactly what will be created, reused, approximated, or blocked — active instances, ports, mounts,
  networks, limits, and who owns health and restart behavior — before anything runs. Blockers can't
  be overridden, and a review expires after ten minutes and is revalidated against live inventory.
- **Local Compose service scaling** via `scale` / `deploy.replicas` or a saved per-service count.
  Reconciliation preserves unchanged instances rather than recreating the stack.
- **Targeted Compose lifecycle.** Apply, stop, or restart individual services from **Manage
  services**, with required dependencies pulled in automatically.
- **Multi-network Compose services.** Where the engine supports native network connect, a service is
  created, connected to every declared network, then started, keeping per-network aliases and static
  IPv4 addresses.
- **Compose GPU reservations.** `deploy.resources.reservations.devices` entries requesting the `gpu`
  capability now map to GPU passthrough. Previously Compose had no way to express GPU access at all,
  so GPU-dependent services silently ran on CPU.
- **Azure emulator templates** in a new **Azure** category: **Cosmos DB** (with Data Explorer),
  **Service Bus**, and **Event Hubs**, joining **Azurite**. The messaging emulators deploy with their
  required SQL Server backend and wait for it to pass a real health check before starting; each comes
  up with a default namespace, so there is no configuration file to write.
- **New templates** elsewhere: **SQL Server 2025** and **Open WebUI + Ollama**. Open WebUI reuses an
  Ollama container you already have (including the one behind the local AI assistant) and otherwise
  deploys its own, offering to download a model so the chat UI works immediately.
- **Assistant Compose and Kubernetes tools.** The assistant can deploy Compose stacks and templates,
  operate saved projects, and take scoped k3s actions — each through the same explicit review the UI
  uses, even when a tool is set to auto-approve.
- **Streaming assistant responses**, with loading, approval-waiting, execution, and actual tool
  outcomes shown separately from model narration.
- **Independent AI capability reporting.** Settings now reports chat, tool calling, structured JSON,
  streaming, and context observations separately from endpoint and authentication state. Unknown
  means unverified rather than supported, and **Test capabilities** runs bounded synthetic checks
  with a 90-second deadline.
- **The assistant knows the current date and time.** Every turn carries this PC's local and UTC
  clock and time zone, so it can answer "today"/"now" and reason about container ages instead of
  guessing from training data.
- **Native container copy** (`container cp`) where the engine advertises it, including transfers to
  and from stopped containers without an in-container shell.
- **Native engine health** is observed and surfaced in badges and the tray, separately from the
  app-owned watchdog that performs restarts.
- **Foundry Local** support for connecting to a locally installed Microsoft Foundry Local runtime.
  Implemented and exercised end to end, but **not currently exposed in the provider picker**; see
  [docs/FOUNDRY-LOCAL.md](docs/FOUNDRY-LOCAL.md).

### Changed

- **Tool activity is collapsed in the chat.** Tool requests, executions and results now appear as a
  single expandable line rather than raw container ids and JSON interrupting the conversation. The
  evidence is still there — it is what proves what happened — just one click away.
- **The context budget follows the model.** Rather than a fixed ceiling for every provider, a
  reported context window now raises it through a deliberately pessimistic conversion (a measured
  byte limit still wins). Combined with a smaller tool catalog, a conversation has roughly eight
  times the room it had before hitting "context budget exceeded".
- **Truncated history is summarized, not just announced.** When older turns no longer fit, they are
  replaced by a short factual digest of what was asked and which tools ran with what outcome.
- **Invalid tool calls explain themselves.** A rejected call now names the fields the tool actually
  accepts, so the assistant can correct itself instead of retrying the same shape, and it is
  reported as an assistant mistake rather than a configuration problem you need to fix.
- **Compose parsing is far closer to the spec** — interpolation operators, YAML anchors, aliases and
  merge keys, block scalars, sibling override merging with `!reset` / `!override`, and strict local
  `include:` / `extends:` graphs. Invalid configuration now fails the import instead of producing a
  partially honored project. A versioned conformance corpus compares 21 cases against captured
  output from Docker Compose v2.39.4.
- **Repeated `up` reconciles** rather than recreating: unchanged running containers are kept, and
  only changed configuration or images cause a recreate.
- **Assistant evidence is sanitized before truncation.** Sensitive JSON fields, environment
  assignments, YAML blocks, authentication headers, connection strings, URL credentials, and private
  key blocks are masked in everything sent to a provider or shown in approval details. Detection is
  rule-based and best-effort, not arbitrary secret detection.
- **Approved tool arguments are frozen and validated** before execution, so a container target
  cannot change between approval and the action.
- **Local AI setup is ownership-safe.** It creates or reuses only its own verified container on
  `127.0.0.1:11434` and never adopts an unrelated Ollama just because the endpoint answers.
- **Review dialogs lead with the plain-language outcome**, show warnings only when the operation
  actually does the thing being warned about, and keep full detail one click away. A clean run no
  longer interrupts with a summary dialog.
- **Java dev sandbox now publishes host port 8095** (container 8080). It previously published 8080,
  which collided with the Nginx template — whichever launched second failed to bind.
- **Saved run profiles preserve recoverable mounts**, including named volumes and Windows/UNC binds,
  warning before saving about mounts it cannot represent.

### Fixed

- **The dashboard's live performance table never reported anything.** Total CPU sat at 0% and the
  table read "No running containers" regardless of what was running: the stats poll was cross-checked
  against the container inventory by exact ID, but `wslc stats` reports the full 64-character ID
  while `wslc list` reports the 12-character short form, so every row was discarded.
- **Icon-only buttons now have accessible names.** Seventy-four buttons across eleven views carried
  only a tooltip, which a screen reader does not announce, so Stop, Restart, Remove and Kill were all
  read as an unnamed "button".
- **Container creation times are shown as dates**, not the raw Unix seconds the engine reports, in
  the assistant's approval prompt and the activity timeline.
- **The assistant crashed once you had opened the Activity page.** Recording an action wrote to a
  collection bound to that page from a background thread, which surfaced as an unexplained
  `COMException` that killed the turn — and because the write happened immediately before the
  approval prompt was raised, the prompt never appeared, leaving the assistant explaining that it
  needed authorization it had never asked for.
- **The Compose review dialog would not scroll.** An `Expander` nested inside the scroll region
  reported its collapsed size, so the scrollbar appeared but had nothing to scroll.
- **The assistant status dot could show caution while the assistant was working.** The dot reflects
  a cached capability observation that expires, and a chat turn refreshing that cache never told the
  badge — so the app could observe tool support, use it, and still show a caution dot for the rest
  of the session. Capability changes are now announced, and opening the panel re-reads provider
  metadata (metadata only: no generation, download, or model load is started).
- **The status dot now explains itself on hover**, naming the first unmet condition — endpoint
  unreachable, runtime not running, model missing, still loading, or a model that cannot call tools
  — instead of leaving you to guess which of those it meant.
- **The Compose review no longer masks the names it exists to show.** Secret masking worked by value
  match, so an environment value that equalled a project, service, network, or volume name blanked
  that name throughout the dialog — routine for a WordPress file that sets `MYSQL_DATABASE=wordpress`
  in a `wordpress` project. Because the summary counted distinct service names, two masked services
  also collapsed into one, so a two-service project announced "1 service" on the screen you approve
  from. Those identifiers are no longer masked; every other value still is.
- **Running out of tool iterations is no longer reported as "Configuration needed".** The limit is a
  safety stop working as designed, usually because the model kept retrying a call that failed the
  same way; nothing is misconfigured, and the message now says so and points at the recorded
  outcomes.
- **Container targets given with a leading slash were not found.** The engine reports names as
  `/sqlserver` in its own error messages, but matching required the bare form.
- **First-time Compose deployments were blocked** whenever the project declared a new network or
  volume. The engine reports a missing resource as plain text (`Network not found: '…'`), which was
  treated as an unreadable-inventory error rather than the normal "does not exist yet" case.
- **Compose teardown could leave resources behind.** A network still holding a foreign endpoint
  failed to remove, and that failure aborted the run before volumes were deleted — silently keeping
  data the user asked to remove. Foreign endpoints are now disconnected first and failures no longer
  stop the remaining cleanup.
- **Volume usage is resolved from container inspect mounts**, so "Used by" accounts for named and
  anonymous volumes and stopped containers instead of reporting unknown.
- **Container inventory failures no longer surface as an empty list.** A failed listing reports an
  engine error rather than appearing to be a machine with no containers.
- **App icons are present in dev builds**, which previously showed no taskbar or title-bar icon.

### Security

- **The 7-day dependency-age rule is now an explicit, documented policy** covering every dependency —
  transitive, build/test-only, Actions, tools, and images — with the supply-chain rationale stated.

## [1.7.0] — 2026-09-09

Engine-compatibility release: the app adapts to what the installed `wslc.exe` actually supports
rather than assuming one schema or flag set.

### Added

- **Shared optional-capability detection.** Optional engine commands and flags are probed
  independently, with `Supported` / `Unsupported` / `Unknown` kept distinct. Unknown surfaces a
  diagnostic instead of being treated as unsupported, and a failed native operation is never retried
  through a legacy path.
- **Native container copy** with seekable archive input.
- **Multi-network Compose** with an ownership-safe create → connect → start lifecycle.
- **Native engine health observation** with restart suppression, kept separate from app-owned
  auto-heal.

### Fixed

- **Legacy and WSLC 2.9.11 container schemas** are both normalized, including the newer text states
  (`exited`), so container lists populate correctly across engine versions.
- **Volume usage** resolves from container inspect mounts.
- **Saved run profiles** preserve recoverable mounts instead of dropping them.
- **Inventory failures are contained** in launch and prune paths rather than propagating as empty
  results.

## [1.6.0] — 2026-09-02

### Fixed

- **WSL 2.9.9 JSON compatibility.** Support the engine's object-stream output and its updated image
  metadata schema, and stop duplicate built-in networks from appearing. This release also documented
  the minimum required WSL preview version (**2.9.9.0**).

---

Older versions (1.0.0 – 1.5.3) predate this changelog. Their tags remain in the repository, and
their changes can be reviewed with `git log v1.5.2..v1.5.3` and similar.

[Unreleased]: https://github.com/mhackermsft/wslcontainerdesktop/compare/v3.0.0...main
[3.0.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v3.0.0
[2.5.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.5.0
[2.4.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.4.0
[2.3.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.3.0
[2.2.1]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.2.1
[2.2.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.2.0
[2.1.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.1.0
[2.0.1]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.0.1
[2.0.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.0.0
[1.9.1]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.9.1
[1.9.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.9.0
[1.8.1]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.8.1
[1.8.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.8.0
[1.7.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.7.0
[1.6.0]: https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v1.6.0
