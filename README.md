# WSL Container Desktop

A native **WinUI 3 / .NET 10** desktop application for managing **WSL containers** — the Linux container engine built into the Windows Subsystem for Linux (`wslc.exe`, [generally available since WSL 3.0.1](https://blogs.windows.com/windowsdeveloper/2026/09/29/wsl-containers-now-generally-available/)). It looks and feels like Docker Desktop or Podman Desktop, with a Fluent design, live performance metrics, a built-in Kubernetes (k3s) manager, container-registry management (including one-click Azure Container Registry sign-in), **optional AI diagnostics and an in-app assistant**, and a system-tray presence.

<p>
  <img alt="WinUI 3" src="https://img.shields.io/badge/WinUI-3-0078D6?logo=windows&logoColor=white">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Windows 10 | 11" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white">
  <img alt="WSL 3.1+" src="https://img.shields.io/badge/WSL-3.1%2B-0078D6?logo=linux&logoColor=white">
  <img alt="License GPLv3" src="https://img.shields.io/badge/license-GPLv3-blue">
</p>

> [!NOTE]
> **WSL containers are generally available.** Microsoft announced general availability on
> September 29, 2026 — read [**WSL containers is now generally available**](https://blogs.windows.com/windowsdeveloper/2026/09/29/wsl-containers-now-generally-available/)
> on the Windows Developer Blog, and the [WSL containers architecture deep dive](https://devblogs.microsoft.com/commandline/wslc-architecture-deep-dive/).
> **This README describes `main`, including changes not yet in the signed release.**
> This source version requires **WSL 3.1 or later**. As of December 28, 2026,
> [WSL 3.1.0 is a pre-release](https://github.com/microsoft/WSL/releases/tag/3.1.0);
> the latest stable release is [3.0.5](https://github.com/microsoft/WSL/releases/tag/3.0.5).
> Until a compatible stable WSL release is available, running this source version requires
> opting into a WSL pre-release. To stay on stable WSL, use
> [WSL Container Desktop 2.5.0](https://github.com/mhackermsft/wslcontainerdesktop/releases/tag/v2.5.0).
> See the [changes since 2.5.0](https://github.com/mhackermsft/wslcontainerdesktop/compare/v2.5.0...main).

> [!IMPORTANT]
> **This is an independent, community project. It is not a Microsoft product**, and it is not affiliated with, endorsed by, or supported by Microsoft. See the [Disclaimer](#-disclaimer--no-warranty) below before you build or run it.

---

## Table of contents

- [Highlights](#highlights)
- [Screenshots](#screenshots)
- [Getting started](#getting-started)
- [Feature tour](#feature-tour)
- [Docker Compose compatibility](#docker-compose-compatibility)
- [Architecture](#architecture)
- [Releasing (maintainers)](#releasing-maintainers)
- [Notes on WSL containers](#notes-on-wsl-containers)
- [Disclaimer & no warranty](#-disclaimer--no-warranty)
- [License](#license)

---

## Highlights

- **Full container lifecycle** — run, start, stop, restart, kill, remove, prune, logs, exec terminal, attach, export, inspect, and live stats — built on the WSL 3.1 `wslc` command set, including native restart policies, `--mount`, `--stop-timeout`, and network connect/disconnect.
- **Docker Compose** — import a `docker-compose.yml` and bring a whole multi-service stack **up / down / restart as a unit**, with dependency ordering, health/exit gating, and auto-heal. The desktop app acts as the orchestration layer above `wslc` — see [Docker Compose compatibility](#docker-compose-compatibility) for exactly what is and isn't supported.
- **Images, volumes, networks** — pull or push all tags, build, tag, inspect, prune, save/load image archives, import filesystem tarballs, manage network driver options, and opt into IPv6 on custom networks when WSLC advertises support, all from a clean Fluent UI.
- **Templates gallery** — a catalog of curated stacks: databases, web tools, **Azure emulators** (Azurite, Cosmos DB, Azure SQL Database, Service Bus, Event Hubs), developer sandboxes, and multi-service Compose projects. **Launch** uses sensible defaults; Compose stacks show a compatibility review before deployment. A template can be launched more than once — each repeat gets its own name, ports and volumes — and Remove asks which deployment to remove. A per-card **Settings** button lets you configure first, and your choices are remembered for next time.
- **Image update badges** — **Check for updates** compares your local image digests against the registry and flags out-of-date images with an **↓ Update** badge; click it to pull the newer version.
- **Endpoints dashboard** — every published port across all running containers in one list, with HTTP/HTTPS browser actions for TCP endpoints and copyable host addresses and ports.
- **Combined resource lists** — Containers, Images, Volumes, Networks, and Endpoints show active
  WSLC sessions together, with a Session column and actions targeted to each row's session.
- **Bulk actions** — a **Select** mode on the Containers, Images, Volumes, and Networks lists lets you multi-select rows and start, stop, or remove many at once.
- **Activity feed** — a saved, searchable timeline of engine, container, network, volume, and image events. Live events also refresh the UI immediately instead of waiting for the next poll.
- **Built-in Kubernetes** — install a single-node **k3s** cluster into WSL and manage nodes, deployments, pods, services, and more, with port-forwarding and "Apply YAML".
- **WSL engine control** — restart the WSL session or shut it down, check for and install WSL updates (stable channel by default, with optional early-access builds), choose where container storage lives, and see your kernel, `.wslconfig` limits, and installed distributions.
- **Enterprise-policy aware** — honors the Intune / Group Policy controls for WSL containers: explains when your organization has turned WSL containers off, shows the approved-registry allow list, and stops pulls or pushes to registries outside it with a clear message.
- **AI assistant & diagnostics** *(optional, off by default)* — an in-app **Container AI Assistant** that manages containers, Compose, and k3s through approved, permissioned tools, plus one-click **Diagnose** on any container to explain failures and suggest fixes. Bring your own provider — **GitHub Copilot, Azure OpenAI, or any OpenAI-compatible endpoint** — or run **fully local via Ollama** (no account, no API key). Recognized sensitive fields and credential patterns are masked before evidence is shortened; detection is not perfect. Diagnosis suggestions are copy-only; assistant actions follow approval settings, and deleting anything is a capability that is off until you grant it.
- **Registry management** — add public and private registries, and add an **Azure Container Registry with one click** using your existing Azure sign-in (no admin keys, tokens refreshed automatically).
- **Live everywhere** — a background monitor drives per-container performance meters, the tray icon, and the status indicators without you lifting a finger.
- **Options explained in place** — options whose effect isn't obvious explain what the engine flag does and when to use it: checkboxes, switches and fields (for example **All tags**, **--rm**, **Stop timeout**, **Internal network**) have an (i) to hover or click, and buttons (for example **Restart**, **Kill**, **Export filesystem**) explain themselves on hover.
- **Lives in the tray** — minimize to a system-tray icon whose color reflects engine health, with a live running-container count and quick start/stop actions.
- **Toast notifications** — actionable Windows toasts for pull/build, container-stopped, and Default CLI session availability events; user-toggleable and globally mutable.
- **Disk-usage & cleanup center** — see what images, containers, and volumes consume, what's reclaimable, and prune it all with one click.

---

## Screenshots

<p align="center">
  <img src="docs/screenshots/dashboard.png" alt="Dashboard" width="960"><br>
  <sub><b>Dashboard</b> — summary cards, combined container CPU, and a live per-container performance table.</sub>
</p>

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/containers.png" alt="Containers"><br>
      <sub><b>Containers</b> — live, color-coded list with Compose grouping and inline actions; click any row for a full detail view.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/container-detail-changes.png" alt="Filesystem changes"><br>
      <sub><b>Filesystem changes</b> — a <code>docker diff</code>–style view of every file added, changed, or deleted versus the image.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/templates.png" alt="Templates"><br>
      <sub><b>Templates</b> — curated one-click stacks, grouped by category and configurable before launch.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/images.png" alt="Images"><br>
      <sub><b>Images</b> — pull, build, tag, push, inspect, and prune, with <b>update-available</b> badges.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/compose.png" alt="Docker Compose"><br>
      <sub><b>Docker Compose</b> — bring a whole multi-service stack up / down / restart as a unit, with dependency ordering and auto-heal.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/kubernetes-dashboard.png" alt="Kubernetes"><br>
      <sub><b>Kubernetes</b> — install and manage a single-node <b>k3s</b> cluster right inside the app, with a metrics dashboard and "Apply YAML".</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/assistant.png" alt="Container AI Assistant"><br>
      <sub><b>Container AI Assistant</b> <i>(optional)</i> — a permissioned, tool-calling chat that manages containers, Compose, and k3s; shown here answering a question via a fully local Ollama model.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/ai-settings.png" alt="AI settings"><br>
      <sub><b>AI settings</b> <i>(opt-in)</i> — choose GitHub Copilot, Ollama, Azure OpenAI, or any OpenAI-compatible endpoint; recognized secrets are masked, but review shared data for unrecognized sensitive content.</sub>
    </td>
  </tr>
</table>

<details>
<summary><b>📸 More screenshots</b> — container logs &amp; stats, endpoints, activity, registries, volumes, networks, Kubernetes deployments, disk usage, settings</summary>

<br>

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/container-detail-logs.png" alt="Container logs"><br>
      <sub><b>Container logs</b> — live streaming output in the order it was written, with search, filter, error highlighting, timestamps, wrap, and export.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/container-detail-stats.png" alt="Container stats"><br>
      <sub><b>Container stats</b> — live CPU and memory meters plus network I/O, block I/O, and PID count.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/endpoints.png" alt="Endpoints"><br>
      <sub><b>Endpoints</b> — every published port across all running containers, with clickable <code>localhost</code> links.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/activity.png" alt="Activity"><br>
      <sub><b>Activity</b> — a persisted, filterable timeline of engine, container, and image events.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/registries.png" alt="Registries"><br>
      <sub><b>Registries</b> — manage public and private registries with a live login-status indicator and one-click <b>Add from Azure</b>.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/kubernetes-deployments.png" alt="Kubernetes deployments"><br>
      <sub><b>Kubernetes deployments</b> — a Podman-style resource explorer across nodes, deployments, pods, and services.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/volumes.png" alt="Volumes"><br>
      <sub><b>Volumes</b> — named and anonymous volumes with the containers using each; create, inspect, remove, and prune.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/networks.png" alt="Networks"><br>
      <sub><b>Networks</b> — which containers use each network; list, create, inspect, remove, and prune alongside the built-in <code>bridge</code>, <code>host</code>, and <code>none</code> networks.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/disk-usage.png" alt="Disk usage"><br>
      <sub><b>Disk usage</b> — what images, containers, and volumes consume, what's reclaimable, and one-click <b>Reclaim all</b>.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/settings.png" alt="Settings"><br>
      <sub><b>Settings</b> — point at <code>wslc.exe</code>, tune tray/startup behavior, toggle notifications per category, and switch theme.</sub>
    </td>
  </tr>
</table>

</details>

---

## Getting started

> [!IMPORTANT]
> **The current source build requires WSL 3.1 or later** for native container restart policies.
> For a signed package, check the requirements in that release's notes.
> Check the installed version:
>
> ```powershell
> wsl --version
> ```
>
> WSL 3.1 is currently a **pre-release**, not a stable WSL update. If you choose to use a
> preview, first check [Microsoft's WSL releases](https://github.com/microsoft/WSL/releases)
> and verify that the version you will install was published at least seven days ago.
> The following command selects the latest pre-release, which may be newer than 3.1:
>
> ```powershell
> wsl --update --pre-release
> ```
>
> Installing an update can stop running WSL distributions and containers and requires
> administrator permission. Run `wsl --version` again to verify the installed version.
>
> When the app finds an older WSL, no `wslc.exe`, or WSL containers turned off by your
> organization's policy, it shows a **WSL 3.1 or later is required** screen with **Update WSL** and
> **Re-check** buttons instead of the container pages. Settings, the WSL engine page, About, and
> Kubernetes stay available. The gate's **Update WSL** button currently uses the stable channel,
> so it will not install WSL 3.1 while 3.1 remains a pre-release.

### Option A: Install a release (recommended for users)

Prebuilt, signed packages are published on the [**Releases**](https://github.com/mhackermsft/wslcontainerdesktop/releases) page.

**Installer helper (automatic downloads).** Download only
[**Install.ps1 from the latest stable release**](https://github.com/mhackermsft/wslcontainerdesktop/releases/latest/download/Install.ps1)
into a writable folder, open PowerShell there, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install.ps1
```

The helper downloads its release's missing `.cer` and `.msix`, verifies both against the hashes
embedded in the script, and shows the publisher certificate. Approve the administrator prompt
to trust that certificate; only certificate import is elevated, and the app installs in your
original Windows session. Launch **WSL Container Desktop**
from the Start menu. Internet access is needed only for missing files; for offline installation,
download that release's certificate and MSIX into the script's folder first.

A saved script installs its original release, **not** whatever is newest when you run it.
Download a fresh helper using the link above for the latest stable version. Scripts attached to
older releases still require both assets to be downloaded manually.

Downloaded scripts are flagged "from the internet" (Mark of the Web). The command above avoids the
default `RemoteSigned` block with a process-only execution-policy override; it does not change the
machine's policy. Alternatively, unblock only the helper and then right-click **Install.ps1** →
**Run with PowerShell**:

```powershell
Unblock-File -Path .\Install.ps1
```

**Manual installation (without a script).** Interactive commands are not subject to script-signing
policy:

1. Open the latest release and download these assets into the same folder:
   - `WSLContainerDesktop_<version>_x64.msix` — the app (self-contained; it bundles the .NET and Windows App SDK runtimes).
   - `WSLContainerDesktop-Signing.cer` — the publisher certificate.
2. Open that folder, then open an **elevated** PowerShell (Run as administrator) and `cd` into it.
3. Run (adjust the file names to the release you downloaded):

   ```powershell
   Import-Certificate -FilePath .\WSLContainerDesktop-Signing.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   Add-AppxPackage -Path .\WSLContainerDesktop_<version>_x64.msix -ForceUpdateFromAnyVersion
   ```

4. Launch **WSL Container Desktop** from the Start menu.

The first command trusts the app's self-signed publisher certificate (`CN=Michael Hacker`) so Windows
accepts the sideloaded package; the second installs (or updates) the app.

**Updating.** Once installed, the app checks GitHub for a newer release each time it starts. When one is
available it shows a bar at the top of the window and a Windows notification; choose **Update now** and
it downloads the release, closes, installs it and reopens. It only installs a package that is a newer
build of this app signed with the same certificate as the one you installed. Turn the check off, or
check by hand, under **Settings → About**. You can also still update manually by repeating the steps
above with a newer release — it updates in place.

> [!NOTE]
> The package is **self-signed**. The steps above trust the included certificate so Windows will accept it; you can inspect the `.cer` first (right-click → Open). The installer does not update WSL.

### Option B: Build from source

#### 1. Prerequisites

| Requirement | Notes |
|-------------|-------|
| **Windows 10 or Windows 11** | WSL containers run on both. The package targets Windows 10 version 1809 (build 17763) or later; development and testing happen mainly on Windows 11, so Windows 10 is less tested. |
| **WSL 3.1 or later** | Provides `wslc.exe` and native restart policies (default path: `C:\Program Files\WSL\wslc.exe`; the `container.exe` alias is also accepted). WSL 3.1 is currently a pre-release; see [Getting started](#getting-started) before opting into preview updates. WSL below 3.1 requires an older WSL Container Desktop release. |
| **.NET 10 or later SDK** | Needed to build and run from source. Use a compatible SDK published at least 7 days ago; there is no repository SDK version pin. Verify its publication date in [Microsoft's release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json). |
| **Windows App SDK** tooling | Installed with recent Visual Studio workloads. |
| **Azure CLI** *(optional)* | Only for the "Add from Azure" registry feature. |
| **AI provider** *(optional)* | Only for the AI assistant & diagnostics (off by default). Use **GitHub Copilot CLI** (signed in), an **Azure OpenAI** endpoint + API key, any **OpenAI-compatible** endpoint (configurable base URL; API key optional for local servers), or run locally with **Ollama** (**Set up Ollama** downloads the `ollama/ollama:latest` image if you don't have it). |
| **GPU** *(optional)* | Used automatically where it helps: Ollama setup and the Open WebUI template request GPU access (`--gpus all`). Requesting GPU access is not by itself proof of acceleration. |

After reviewing the pre-release information above, install or update WSL from an elevated
PowerShell prompt:

```powershell
wsl --update --pre-release
```

Confirm WSL is version `3.1` or later and the engine is present:

```powershell
wsl --version
& "C:\Program Files\WSL\wslc.exe" version
```

#### Windows proxy defaults

WSL 3.1 and later discover Windows proxy settings for new WSLC containers and sessions. WSL Container
Desktop does not copy host proxy variables automatically or replace the engine's discovered defaults.
Explicit container environment entries for `HTTP_PROXY`, `HTTPS_PROXY`, or `NO_PROXY` take precedence,
including an empty value such as `NO_PROXY=`. Proxy credentials may be present in Windows proxy data;
do not add them to issue reports or diagnostics.

#### 2. Get the code

```powershell
git clone <your-fork-or-repo-url> wslcontainerdesktop
cd wslcontainerdesktop
```

> [!CAUTION]
> Before you build or run this, **review the source code yourself** to confirm it is safe and appropriate for your environment. You run it entirely at your own risk — see the [Disclaimer](#-disclaimer--no-warranty).

#### 3. Build & run

From a developer PowerShell prompt:

```powershell
cd src\WslContainerDesktop
dotnet run -c Debug -p:Platform=x64
```

Or open `WslContainerDesktop.slnx` in Visual Studio 2022/2026, select the **x64** platform, and press **F5**.

> [!NOTE]
> **Why `dotnet run` and not just `dotnet build`?**
> This is a packaged (MSIX-identity) WinUI app. `dotnet run` performs the full pipeline — build, refresh the packaged loose-layout, re-register the package, and launch. A plain `dotnet build` updates the binaries but leaves the *registered* app pointing at a stale layout, so you would keep launching the previous version.

#### Fast dev loop

`tools\launcher\Build-And-Run.ps1` rebuilds, redeploys, and launches the app in one step. A desktop shortcut named **WSL Container Desktop** points at it, so you can double-click to run the latest code after making changes.

### First run

1. Launch the app — the **Dashboard** summarizes active sessions and their running containers.
2. Head to **Images → Pull image** to fetch something (e.g. `nginx:alpine`).
3. Go to **Containers → Run a container**, pick the image, map a port, and click **Run**.
4. *(Optional)* Open **Kubernetes** and click **Install** to spin up a local k3s cluster.
5. *(Optional)* Open **Registries** to add a private registry or an Azure Container Registry.
6. *(Optional)* Open **Settings → AI assistant & diagnostics** and click **Set up Ollama** to run AI entirely on your own machine. The first setup downloads the Ollama image (a few GB) and offers to download a model.

---

## Feature tour

### Dashboard
- Summary cards cover running / total containers, images, volumes, and the number of active sessions.
  The dashboard also
  reports active sessions, network and endpoint counts, inventory age, and incomplete reads.
- **Combined container CPU** is the sum of reported container percentages. It can exceed 100% and
  is not host CPU usage; incomplete statistics are shown as unavailable rather than zero.
- The **live performance table** identifies each container's session and shows CPU, memory, network
  I/O, and block I/O. It stays in table form while the navigation pane is expanded; narrow views
  use cards. Click a row to open that container in its owning session. The last valid reading and
  its update time remain visible during an inventory refresh when the container identities match.
- While the dashboard is visible, it refreshes the inventory and live statistics across active
  sessions. These reads may wake idle session VMs and keep them active; polling pauses when the
  window is hidden, minimized, or the display is off.
  Container inventories refresh about every 15 seconds; images, volumes and networks may be up to
  a minute old. Statistics wait two to five seconds between batches as session count increases.
  An empty dashboard waits 15 seconds. Use Refresh for a full current inventory.
- Status indicators for the **Default CLI session** and the Kubernetes cluster appear in the nav
  footer and bottom status bar; the session list on WSL engine shows the other active sessions.

### Containers
- Live list with color-coded state (green = running) and inline row actions.
- **Run a container** from a rich dialog: image, name, ports, environment variables, volumes, network, `--rm`, `-d`, `-i`, `--gpus all`, a **stop timeout** (`--stop-timeout`, `-1` = wait indefinitely), and a custom command. A **registry selector** qualifies bare image names. Long-form mounts imported from `docker run --mount …` are passed to the engine as native `--mount` options.
- **Restart policy at creation** — choose **None** (default), **On failure**, **Always**, or **Unless stopped** in the Run dialog. On failure optionally limits retries; blank or `0` is unlimited. WSLC owns exit restarts while its session runs, even with the desktop closed. Restart policies other than None cannot use **Remove when it exits (--rm)**. Saved profiles and pasted `docker run --restart` commands retain the choice.
- **Linux capabilities** — enter one name per line under **Linux capabilities to add** or **Linux capabilities to drop**. For example, drop `NET_RAW` if the workload doesn't need raw sockets. Leave both fields blank to keep the engine defaults. Saved profiles and pasted `docker run` commands preserve repeated `--cap-add` and `--cap-drop` options. Enterprise policy may reject additions.
- **CPU limit** — leave it blank for the engine default or enter a positive number such as `0.5` for half a CPU. Use a decimal point, not a comma, sign, or exponent. Run and Compose reject invalid limits before creating containers.
- **Starting after a stop** — if a stop is still in progress, the app waits for it before starting the container. The app limits how long it waits for lifecycle commands, even if the engine's stop timeout is `-1`. Repeating a forced removal succeeds when the app confirms the container is already gone.
- Start, Stop, Restart (native `wslc restart`, which also starts a stopped container), Kill, Remove, and Prune stopped. The terminal button opens a new shell in the container. Less common actions are in the **⋯** menu (on the container's page and on each row): **Export filesystem…** to a tar file, and — while the container is running — **Attach to main process…**, which connects a terminal to the container's main process instead of a new shell. Attach is confirmed first, because Ctrl+C there usually stops the container. Actions that can't work right now (for example **Kill** on a stopped container, or opening a port that isn't published) are hidden.
- A **Size** column shows each container's writable layer; hover it to see the virtual size, which also counts the image layers.
- **Health &amp; auto-heal** — observe native engine health, configure an app-owned command or host-side **TCP** probe, and choose an independent restart budget. Compose shell checks use native run/create health flags; exec-form `CMD` checks, TCP probes, and unsupported or unknown `start_interval` use app probes. Health-check failure does not trigger a native exit restart: health auto-heal remains app-owned. Health appears in badges and the tray; desired settings persist, and editing an existing container never silently recreates it.
- Click a container for a **full-page detail view** with tabs:
  - **Logs** — live streaming output with auto-scroll and wrap toggle, optional **timestamps** (the clock button), plus **search** (with match count and next/previous navigation), **filter to matching lines only**, **error/warning highlighting**, **export to a text file**, and clear.
  - **Summary** — id, state, image, ports, IP, network, start time, command, env vars, mounts, and writable/root-filesystem size.
  - **Summary → Networks** — the networks the container is attached to (with IP and aliases); **Connect to network…** with optional aliases and a static IPv4 address, and **Disconnect** (confirmed only when it would leave the container with no network).
  - **Stats** — live CPU and memory meters plus network I/O, block I/O, and process (PID) count.
  - **Inspect** — full raw JSON.
  - **Files** — browse the container filesystem, preview text files, upload/download via drag-and-drop, and create/rename/delete paths. Transfers use native `wslc container cp`, so they work without an in-container shell, including on stopped containers; downloading a symbolic link fetches the file it points to. Browsing, text preview, path editing and filesystem diff need a running container with suitable tools, so for a stopped container the tab explains that and offers **Download by path…** for a file or folder whose path you know (also in the file list's right-click menu).
  - **Changes** — a `docker diff` equivalent listing every file **added (A)**, **changed (C)**, or **deleted (D)** relative to the container's image, so you can see exactly what a running container has written. (Emulated by comparing the container's rootfs against a fresh walk of its image; needs a running container with a shell.)
- Open an interactive terminal (`exec -it`) or, when the container publishes a port, open it in the browser.

File downloads and background drag-out staging reject Windows-unsafe filenames, traversal, and
existing host symbolic links. Choose a destination below the drive or share root. Opened files
remain untrusted; read-only marking does not make their contents safe.

#### Changing an existing container's restart policy

WSLC 3.1 applies `--restart` only when a container is created; it has no command to update that
policy in place. Stopping and starting a container, or editing a saved profile, does not change
the existing container's policy.

For a **standalone container**, use **⋯ → Save as run profile** to capture its recoverable settings,
including the native policy and retry limit. Review all capture warnings. Back up important data
outside named volumes or bind mounts before removing the original: its writable layer is lost on
removal, and a profile is not a filesystem backup. Then stop/remove the original without deleting
its volumes, open **Run a container**, select the saved profile and choose the new **Restart policy**.
Review the image, command, ports, storage and other settings before running the replacement.
Names and published ports must be free; the app does not perform an atomic replace/rollback.
Unknown restart metadata is reported, not silently captured as None.

For a **Compose service**, edit `restart:` in the source file (for example `restart: on-failure:3`),
reimport using the **same project name**, and choose **Review and apply**. Confirm the reviewed
container recreation and writable-layer warning. **Import only** saves desired settings without
changing the running container; **Restart** keeps the existing applied configuration.
Existing projects using legacy app-owned policies are not silently migrated. See
[Compose policy changes](docs/COMPOSE-RECONCILIATION.md#changing-a-native-restart-policy).

### Docker Compose
- **Import a `docker-compose.yml`** (file picker) to create a **Compose project** — the app parses a large subset of the Compose spec into a service dependency graph.
- **Apply / Down / Restart**, for the whole stack or selected services from **Manage services**. Repeated **up** keeps unchanged running containers and selectively recreates changed configuration/images; **restart** only stop/starts existing containers and does not apply edits. Targeted apply includes required dependencies, with health/exit gating, project-scoped resources and service DNS aliases. Explicit rebuild is available for build-context edits.
- **Native restart policies** — new imports map `restart:` to WSLC's engine-owned policy and exact retry limit. To change an existing service, [reimport and review its recreation](#changing-an-existing-containers-restart-policy); restarting it alone does not apply the change.
- **Auto-heal while the app runs** — app-owned probes, health auto-heal and legacy Compose restart policies need the built-in watchdog. Native health checks are engine-owned and separately observed; health failure thresholds are not restart budgets.
- **Down** stops and removes the project's containers and networks but preserves volumes; **Remove** additionally deletes the volumes the project created (like `docker compose down --volumes`).
- Projects are **re-adopted on relaunch**, and the importer **warns about any unsupported keys** before you commit, so you always know what will and won't be honored.
- See [Docker Compose compatibility](#docker-compose-compatibility) for the full feature matrix.
- See [reconciliation semantics](docs/COMPOSE-RECONCILIATION.md) for plans, profiles, dependency restart conditions, image policies, preserved storage, and partial-failure behavior.
- **Compatibility review before apply** — inspect active services, replicas, dependencies, storage, ports, networks, limits, native or app-owned health checks, and native or legacy restart-policy ownership. Supported, approximated, ignored and blocked settings have explanations; blockers cannot be overridden. Cancel changes no workload or saved deployment settings. Confirmation rechecks fresh evidence and rejects stale or expired reviews. See the [review and reusable approval API](docs/COMPOSE-COMPATIBILITY.md).
- **Local scaling** — set `scale` / `deploy.replicas` or a saved per-service UI count. Reconciliation preserves unchanged instances and applies ownership-safe scale changes. See the [supported scaling subset](docs/COMPOSE-SCALING.md), including port/name conflicts and replicated dependency behavior.
- **Container grouping** — the Containers page groups verified service replicas and custom-named containers under their applied Compose project. Older projects without recorded ownership remain under Standalone until reapplied in their original session; names alone are not treated as proof of ownership.

### Dev containers

For a single-container workspace, use `capAdd` and `capDrop` in `devcontainer.json` or pass
`--cap-add` and `--cap-drop` in `runArgs`. Review the requested Linux capabilities before starting
or rebuilding the environment.

Starting or rebuilding a single-container dev environment with `initializeCommand` requires a
separate confirmation showing the workspace and exact commands. These commands run **on Windows
with your user permissions, not inside the container**. Approval applies only to that operation;
declining stops it before host commands or container changes. Importing a workspace is not approval
to execute its host commands. Compose-backed host initialization remains blocked.
The review visibly escapes backslashes and hidden control/format characters; it is not copy-ready
shell text. Execution uses the original reviewed commands.
Host initialization requires a conventional drive-letter workspace path shorter than 260 characters.
UNC, device and extended-length paths are rejected because CMD can silently use a different working
directory. Workspaces without host initialization commands are unaffected.

### Images
- List with repository, tag, ID, size, and age. **Copy digest** is in each row's **⋯** menu.
- **Pull** (optionally **all tags** of a repository), **Build**, **Tag**, **Push** (optionally **all tags**), **Inspect**, **Remove**, and **Prune**. For **Build**, select a Dockerfile and a build context folder. The app can't read a build context from standard input (`-`).
- **Save to file…** exports selected images to a `.tar` file, for example to move them to another PC or keep a backup. The **Import** menu brings images back in; each option describes what it does and which action makes its file, and after a save or export the status line says which option restores it:
  - **Restore saved images…** (`wslc load`) restores a file made with **Save to file…** (or `docker save`) exactly as it was — same names, tags, layers and start command.
  - **Create image from exported files…** (`wslc import`) makes a new image from a `.tar` of files, usually one made with a container's **Export filesystem…**. Only the files are kept: the new image has no start command, environment variables or ports, so give it a command when you run it. You can name the new image; without a name it is listed as `<none>`.
- **Check for updates** — compares each local image's digest against its registry and flags images that are behind with an **↓ Update** badge; click the badge (or use **Pull update** in the row's **⋯** menu) to pull the newer version. Containers already running from the old version keep using it until you recreate them.
- Run a new container directly from an image.
- **Saved run profiles** — save an image's ports/env/volumes/network/name/flags and restart policy as a reusable, named profile, prefill the Run dialog from one, and launch it in one click from the image's **⋯ → Run profile** menu. **Save as run profile** on an existing container also captures its native policy; incomplete inspect metadata produces a warning. Profiles persist across restarts and do not modify an existing container. (For full multi-service orchestration, use the [Docker Compose](#docker-compose) page instead.)
- **Push** — choose the registry to push to, then the image's name inside it; the registry you choose always decides where it goes. The dialog checks that you're signed in to that registry (Azure registries are refreshed automatically) and links to the Registries page if you aren't. It starts from the image's own name without the registry it came from, and for Docker Hub adds your username, which Docker Hub requires. Your image on this PC keeps its existing names.
- The Pull dialog includes a **registry selector** with a live "resolved reference" preview. **Build** keeps the image on this PC by default; if you have added registries, it can optionally name the image for one of them so it is ready to push.

### Volumes
- Create, Inspect, Remove, and Prune.
- Enriched columns: **Name** (shortened for anonymous volumes), **Type** (Named vs Anonymous), **Used by**, and **Created**.
- **Used by** includes named and anonymous volumes, stopped containers and shared users when inspect metadata permits. Exact, partial, unknown and estimated usage are distinguished; unknown does not mean unused.

### Networks
- List, Create, Inspect, Remove, and Prune, including the default `bridge` network.
- A **Used by** column lists the containers attached to each network, including stopped ones that rejoin it when they start. It shows **Not in use** only when every container could be checked, and **Unknown** otherwise.
- **Create network** supports **internal** (no external access) networks, and under **Advanced options** a subnet, gateway, and IP range, **driver options** (`-o key=value`), and labels. Networks use the `bridge` driver, the only one WSL provides.
- **Enable IPv6** is off by default and available only when `wslc network create --help` lists `--ipv6`. Turn it on before entering an IPv6 subnet, gateway, or IP range. This option doesn't assign a static IPv6 address to a container.
- In **Summary → Networks → Connect to network…**, select a network or enter its exact name, full ID, or a unique ID prefix. If several IDs match, enter the full ID or name. You can connect or disconnect a stopped container without starting it.

### Endpoints
- A unified, at-a-glance view of **every published port across all running containers** in one place, reachable from the **Endpoints** entry in the navigation pane.
- Each row shows the container, host port, container port/protocol, and host address. For TCP endpoints, **Open** uses HTTP and **Open HTTPS** uses HTTPS, including on nonstandard ports; choose the protocol the service actually supports.
- **Copy address** preserves the published host address and explicit port, including port 80 and bracketed IPv6 addresses.
- The Default CLI session updates from the same engine poll as the tray; other
  sessions are read when the page opens or you refresh it.

### Viewing active sessions
- The sidebar status dot and footer summarize all observed sessions. Hover for names, status,
  running-container counts and last-check times, or click the sidebar indicator to keep details
  open and navigate to the WSL engine page. Green means responding, not that every container is
  healthy; amber means attention, red means a failed observation, and gray means paused or not
  recently checked. Opening details does not issue engine commands or wake sessions.
- Containers, Images, Volumes, Networks, and Endpoints load all active sessions when opened or
  refreshed and show each resource's session in the existing list. Changing the engine path clears
  the snapshot. The dashboard refreshes its all-session totals while visible and shows the oldest
  read time and any incomplete results. Background automatic actions observe the
  sessions they need, independently of whether a resource page is open.
- Returning to a resource page can reuse a complete inventory up to 15 seconds old. Container sizes
  are scanned on Refresh, not on navigation or window activation. GPU/network details load for rows
  on screen with at most four active checks, and scrolling away cancels them. GPU display results
  are shared between pages for up to five minutes when the running-instance identity is known.
  Sessions needed only for startup history do not run health/restart watchdogs. Their scans have a
  five-second budget per sweep; slow or deferred sessions rotate into later sweeps.
- Use the filter button beside the actions on Containers, Images, Volumes, Networks, and Endpoints
  to search their displayed information. The button says **Filtered** while a search is active.
  Sort using column headings or the button's sort controls, including in compact layouts. Container
  sorting stays within each Compose or Standalone group. Bulk actions apply only to selected rows
  still visible after filtering.
- Container rows offer start, stop, restart, removal, inspection, logs, statistics, terminal access,
  file upload, and file or folder download. Image, volume, and network rows can be inspected or
  removed; built-in networks are protected, and volume removal confirms its current creation time
  before revalidating it. TCP endpoints with a valid host address can be opened in a browser after
  rechecking the running container and port. Each operation targets the row's session.
- Loading or acting on an active but idle session may wake its VM. Errors, unavailable sessions,
  unknown ports, and incomplete totals are shown instead of treating them as empty. A session or resource that
  changes while an action is prepared must be refreshed before retrying. Session revalidation is
  not an atomic transaction with a CLI command, and actions across sessions are not rolled back.
- New containers, image pulls/builds/imports, resource creation and cleanup, registry sign-in,
  local AI setup, new or unassigned Compose projects, and template launches use the only active
  session automatically or ask which session to use when more than one is active. If none are
  active, a new workload starts the Default CLI session. Cleanup, sign-out, and stopping existing
  work require a running session instead of starting one just for a confirmation. Saving a Compose
  import without applying it does not start a session. Existing resources and assigned projects use
  their owning session when known.
  Assistant actions also choose a session when needed; if the selected session is not running,
  start it separately before requesting the action again. If an action's chosen session disappears,
  the action stops instead of silently switching to another session. Rows require a fresh scan after changing the
  engine path or when their session changes. Kubernetes remains separate.
- Opening Settings checks active sessions for the app-managed local AI runtime; this one-time check
  can wake an idle session. Before removing that runtime, the app disconnects a selected AI provider
  using its local address and stops its active requests. Providers using other addresses stay selected.
  The saved endpoint and model remain available if you explicitly select the provider again.
- **Automatic actions need a session.** App-owned health and legacy restart rules, Compose projects, and
  automatic-start work pause normally when you stop their session, without an attention warning.
  Starting the session again resumes them and retries remembered starts automatically.
  The attention section appears only for issues that need help, not ordinary session stops.
  Older rules, projects, and automatic-start history without an owner stay paused until you assign them on the WSL Engine
  page. Choices are saved across restarts. App-owned health checks, legacy restart policies, and
  Compose recovery run in each available owning session. Native exit policies run inside WSLC,
  independently of desktop monitoring and policy-ownership assignment.
  When restart-on-launch is enabled, running containers are tracked across available sessions.
  Monitoring can wake idle session VMs and increase power and resource use. If a session cannot
  be observed or an observation becomes stale, its actions pause and the app reports the problem.
  Assigned automatic-start work waits for its own session and retries when it becomes available,
  without creating an unavailable named session. A remembered container is restarted only when
  its saved ID still matches; a same-named replacement or an entry without an ID is not started.
  Review the warning on WSL Engine and, if appropriate, forget that session's tracking and start
  the replacement yourself. The app shows a persistent warning and sends a
  Windows notification when attention is needed; if notifications are disabled, the warning
  remains in the app. A failed settings save is also shown instead of silently losing changes.
  If saved settings cannot be read, automatic actions pause and the original settings file is
  preserved until it is repaired and the app is restarted. For an unavailable session you no longer
  need, **Forget tracking** removes only that session's automatic-start history after confirmation;
  it does not delete container data or other settings. If the session becomes active again and
  automatic start is enabled, the app may begin tracking it again.
- **Manage sessions on WSL Engine.** Create, start, stop, and remove sessions made by the app;
  they start again when the app opens. Removing one shows progress and lets you delete its data or
  keep it on disk. Its automatic-start history is forgotten when its owner can be identified;
  a remaining warning can be reviewed and cleared explicitly if ownership is uncertain.
  Expected session-unavailable messages do not appear during removal; existing and unrelated
  problems remain visible, and interrupted removal is reported.
  Kept data is no longer reopened automatically, and the app's local data may be removed on uninstall.
  You can also stop sessions made by another app after a warning, without deleting their data.
  WSL does not support renaming sessions. Session names are visible to other users of the PC.

### Activity
- Open **Activity** to see engine, container, network, volume, and image events. Use **All** to see volume and other events without a dedicated filter. Activity records `exec` events without saving the commands.
- Recent events are read from all active sessions when
  the page is visible and refreshed approximately every 30 seconds; each event identifies its
  session when known. The first read covers up to one hour. Inactive sessions and older gaps may
  not appear. Partial failures are shown, and reads may wake idle sessions.
- The Default CLI session also has a background live event stream. Image pull/build outcomes and
  engine status changes are recorded independently of toast-notification settings.
- **Filter** by category (All / Engine / Container / Network / Image) or free text and **Pause** the
  live view. While paused, search and category changes filter the paused snapshot; new events appear
  when you resume. New engine events and stopped-container notifications remember their session;
  for older entries without one, choose the container from the list when opening logs. Each entry shows an icon,
  title, optional detail, a category chip, and an **absolute date &amp; time**.
- Events **persist to disk** (a rolling 500-event log) so the timeline survives restarts. **Clear** resets
  the desktop timeline across refreshes and restarts without deleting engine logs. If the clear marker
  cannot be saved, the app leaves the timeline intact and reports the failure.

### Bulk actions
- The **Containers**, **Images**, **Volumes**, and **Networks** lists have a **Select** toggle that turns on multi-select checkboxes and swaps the toolbar for a bulk-action bar showing the selected count.
- Select several rows and act on them together: **Start / Stop / Remove** on Containers, and **Remove** on Images, Volumes, and Networks (built-in networks are skipped). **Cancel** exits Select mode.

### Disk usage
- A holistic **disk-usage & cleanup center**, reachable from the **Disk usage** entry at the bottom of the navigation pane (next to Settings), that summarizes how much space **images**, **containers**, and **volumes** consume and how much is reclaimable.
- Lists the **largest images**, **dangling images**, and **confirmed-unused volumes** from the current inventory/inspect snapshot. Missing metadata and estimates are not counted as unused.
- Opening or refreshing the page scans all active sessions without asking for a destination.
  Lists identify their owning sessions, and incomplete scans are identified; these reads may wake idle sessions.
  Leaving the page cancels its scan. Missing image usage or container state is reported as unknown
  rather than counted as reclaimable. A container's image tag alone cannot prove usage, since tags
  can move; the app needs an image ID to determine which image is held.
- **One-click prune** for dangling images, stopped containers, and unused volumes — or **Reclaim all** at once. Choose a session when needed; the page scans that session before confirmation and reports before/after freed space.
- Space held by stopped containers uses the engine's writable-layer sizes when available; missing
  sizes are shown as unknown. The page also shows the default CLI session's storage location,
  with a link to change it on the WSL engine page.

### Registries
- Registry login-status checks, sign-in, and sign-out choose the session for the engine command.
  The shared registry list opens without choosing a session; status remains unknown until checked.
  Status is labeled with the last session checked. Credentials may be
  shared across sessions, depending on the configured credential store; signing out can affect
  other sessions as well.
- **Remove registry** removes only its shared list entry and leaves stored credentials unchanged.
  To remove credentials, sign out before removing the entry.
- A managed list of container registries used by the Run / Pull / Build / Push dialogs, with **Docker Hub** built in as the default.
- **Add registry** — register any public or private registry by host, with optional sign-in.
- **Add from Azure** — a guided wizard that verifies the Azure CLI, signs you in, lists your subscriptions and Azure Container Registries, and adds the one you pick. It authenticates using your **Azure identity** (a short-lived token via `az acr login --expose-token`), so **no admin username, password, or key is required**.
- **Live login status** per registry, with tokens for Azure registries **refreshed automatically** in the background and just-in-time before an app-initiated pull, run, or push.
- Credentials are handed to the container engine's own credential store — the app never persists your passwords.
- **Organization allow lists** — when an administrator restricts image sources with the *WSL containers registry allow list* policy, the page lists the approved registries, and pulls, pushes, runs, template launches, and Compose deployments that reference any other registry stop with an explanation before contacting it. WSL refuses image builds entirely while an allow list is in effect, so **Build** is disabled with the reason.

### Templates
- A gallery of curated **one-click stacks**, reachable from the **Templates** entry in the navigation pane, grouped into **Databases** (PostgreSQL, MySQL, MongoDB, Redis, SQL Server 2025), **Web &amp; tools** (Nginx, Adminer, MinIO, RabbitMQ), **Azure** emulators, **Developer** sandboxes, and multi-service **Stacks**.
- **Launch** uses sensible defaults. A repeat deployment takes a free name (`mysql-2`), free host ports, and its own named volumes, so it runs alongside the first. Single-container templates propose a new volume if the requested one is already attached, even to a stopped container with a different name. The review shows which named volumes will be created or reused; if their availability or attachment state cannot be verified before launch, nothing starts. Bind mounts are unchanged and may still be shared. The card shows how many deployments exist, and **Remove deployment** asks which one to remove.
- A per-card **⚙️ Settings** button lets you **configure before starting**: single-container templates open the full **Run a container** dialog prefilled; Compose stacks open an editable **project name + YAML** editor. Saving both **starts the template and remembers your configuration**, so the next Launch reuses it. Saved configs persist across restarts (`template-configs.json`).
- **Developer sandboxes** — keep-alive **Python, Node.js, .NET SDK, Java, Go, and Rust** environments (latest supported versions) with a persistent `/workspace` volume; open the container's **Terminal** action for a shell.
- **Azure emulators** — develop against Azure services locally: **Azurite** (blob/queue/table), the **Cosmos DB** emulator with its Data Explorer, the **Azure SQL Database** container (public preview; defaults to `localhost,14330`, published on loopback only), and the **Service Bus** and **Event Hubs** emulators. Saved settings or repeat deployments can change the Azure SQL port and credentials. The two messaging emulators need a SQL Server backend (Event Hubs also needs Azurite), so they deploy as Compose stacks that wait for SQL to pass a real health check before starting. Each comes up with a default namespace and entities, so there is no configuration file to write.
- **Compose stacks** — templates like **WordPress + MySQL** and **PostgreSQL + pgAdmin** resolve a multi-service project and show compatibility review before applying it. Saved template defaults change only after successful reviewed deployment.
- **Open WebUI + Ollama** — if an Ollama container already exists (for example the one behind the local AI assistant), the template deploys only the web UI and points it at that runtime by network alias; removing the template leaves that runtime alone. Otherwise it deploys its own Ollama, asks which model to download so the chat UI works immediately, and **requests GPU passthrough**.

### Kubernetes
- **Install / uninstall** a single-node **k3s** cluster inside a WSL 2 distribution with systemd, with streaming progress. This is the only feature that needs an installed WSL distribution — containers don't. k3s uses WSL's default distribution and remembers it after installing. If that distribution can't host k3s (none installed, WSL 1, or one owned by another tool such as Docker Desktop), the page explains why and offers no Install button.
- **Start / Stop** the cluster and **Upgrade** it to the latest stable or a specific version (with a version-skew guard that steps one minor version at a time).
- **How k3s runs** — k3s is the same systemd service a manual install creates, and it runs only while WSL keeps its distribution running. WSL stops an idle distribution after 15 seconds by default, even with services running in it. While the app is open it keeps the k3s distribution running with one idle WSL session, so pods keep working; **Stop** releases it, and the choice is remembered. After you quit the app, WSL stops the distribution once it's idle and k3s stops with it, as for any k3s install. To keep k3s running without the app, set `instanceIdleTimeout=-1` under `[general]` in `%UserProfile%\.wslconfig` (applies to every distribution). Background polling only probes a held distribution instead of repeatedly starting an idle one. If the WSL session ends, automatic checks pause; **Refresh** or **Start** on the Kubernetes page reconnects explicitly. The app does not change Windows power settings or request that the PC stay awake.
- A **metrics dashboard** and a Podman-style resource explorer for Nodes, Deployments, Pods, Services, Ingresses, PVCs, ConfigMaps, Secrets, Jobs, and CronJobs.
- **Row quick actions** (scale, restart, run-now, delete) and a **full detail view** per object with Summary / **Kube** (editable YAML you can apply back) / Describe / Logs tabs.
- **Apply YAML** manifests and **port-forward** services or pods to `localhost`.

### WSL engine
- A dedicated **WSL engine** page for the platform underneath the containers.
- **Session list** — see and manage active sessions. Actions choose a session when needed;
  resources stay with their owning session. The Default CLI status card describes only that session.
- **Stopping the default CLI session** keeps its data and pauses this app's operations and
  automatic actions for that session. Use **Start** or **Resume** in the session
  list to let the app use it again. Other apps can start it independently; reopening this app may
  also start it and containers configured for automatic start.
- **Restart WSL session** chooses an active session when needed and confirms which one will stop. **Shut down WSL** stops all WSL distributions.
- **WSL updates** — shows your installed version against the latest available, with **Update now**. Installing an update needs administrator permission; the app says so up front and, while the update runs, shows how to find the Windows prompt if it only appears as a flashing shield on the taskbar. Updates come from the stable channel, which carries WSL containers since 3.0.1; an **Include early-access (pre-release) WSL builds** toggle (off by default) opts into preview builds. If you had turned on pre-release updates for the container preview, the app switches you back to the stable channel once; turn it on again if you want it.
- **Container storage** — where the default session keeps images, containers, and volumes, and how large its disk is. **Change location…** points `session.storagePath` at an empty folder you choose (for example on a larger drive); **Reset to default** returns to `%LOCALAPPDATA%\wslc\sessions`. Existing images, containers, and volumes are **not moved** — they stay in the old location until you delete them — and the session restarts before the new location is used. Under **Container session settings**, the session's CPU, memory, maximum disk size, default port-binding address, and credential store are shown read-only; **Edit settings file** opens `settings.yaml` to change them.
- **Platform info** — WSL version and kernel, plus the memory and processor limits currently in effect from `.wslconfig`.
- **Distributions** — every installed distro with its state and version. Having none is fine: WSL containers run in their own VM and don't need a distribution.

### AI features *(optional — off by default)*
AI is entirely opt-in: nothing is enabled, and **no data leaves your machine**, until you turn it on in **Settings → AI assistant & diagnostics** and pick a provider.

#### Providers
- **Choose your provider** — **GitHub Copilot** (uses your Copilot CLI sign-in), **Azure OpenAI**, any **OpenAI-compatible** endpoint, or **Ollama** for fully local inference. API keys are stored in **Windows Credential Manager**, never in plain text. A saved key is sent only over HTTPS, or HTTP to a loopback address. Endpoint and model edits take effect when the field loses focus.
- **GitHub Copilot setup** — choose the recommended setup to install and select the compatible CLI for this app, then sign in. Alternatively, **Use an existing Copilot CLI** lists detected files for confirmation before checking them and selecting the first matching version. Only confirm files that meet your security policy. Eligible files must be on local fixed drives, without links or shell metacharacters in their paths. Inspect the selected CLI or choose a specific file under **Advanced**. When no CLI is selected, only the recommended app-managed CLI is used automatically; external CLIs must be confirmed again after restart before automatic checks.
- **Any OpenAI-compatible host, local or remote** — set the **base URL** yourself (default `https://api.openai.com/v1`) to point at LM Studio (`http://localhost:1234/v1`), llama.cpp / vLLM (`http://localhost:8000/v1`), Ollama's OpenAI API, or an internal gateway. `/chat/completions` is appended automatically, the **API key is optional** for servers that don't need one, and **Refresh** lists the models the endpoint actually serves.
- **Quick start: run AI locally** — **Set up Ollama** creates an app-managed container on `127.0.0.1:11434`, offers to download a model if you don't have one, selects it as your provider, and reports what the model actually supports. It manages only its own container and never adopts an unrelated Ollama just because the endpoint answers. If `ollama/ollama:latest` isn't on your machine yet, setup downloads it first (a few GB); an image you already have is used as is. **Remove Ollama** deletes the container, and optionally its model volume.

#### What it can do
- **Diagnose-and-fix** — a **Diagnose** button on any container's detail view gathers its logs, inspect JSON, filesystem-diff entries, and recent activity, **redacts and truncates** them into a preview you can review first, then asks the model what went wrong and how to fix it. Suggested fixes are **copy-only and never run automatically**.
- **Container AI Assistant** — a side-panel chat that can actually *do* things through a scoped, permissioned toolset: list/run/stop containers, deploy Compose templates, manage saved Compose projects, and take scoped k3s actions. **Read-only tools run automatically; anything that changes state prompts for approval** (per-tool auto-approve is configurable). **Deleting anything is a separate capability that is off by default** — until you turn it on, those tools are not offered to the model at all and are refused if called. The assistant button appears once the provider and model are confirmed available, without requiring tool proof. Sending remains disabled until chat **and** tool support are positively observed; the panel explains how to check or select a suitable model. If startup metadata cannot confirm a saved configuration is available, one bounded check may run and use provider quota.
- **Deployments never clear the way** — when the assistant runs a container or deploys a container template whose name, ports, or volumes are already taken, it steps aside onto free ones instead of stopping or removing what is already running.
- **Knows the current date and time** — every turn carries this PC's local and UTC clock and time zone, so the assistant can answer "today"/"now" and reason about container ages and uptimes instead of guessing a date from training data.
- **Reads live engine evidence** — the assistant can query current capability evidence, cached native/app health with freshness, and volume mount users (including stopped containers). Unknown, stale or estimated data is reported as such, never as proof of health or safe deletion.
- **Inline feedback** — every AI operation reports progress and failures in a banner next to the control you used, with a concise explanation (e.g. "Authentication required — save an API key in Settings") and optional **Technical details** + **Copy details**. API keys, tokens, and Authorization headers are stripped before anything is shown or copied.

#### Guardrails
- **Destruction is a capability, not a prompt** — *Allow the assistant to delete things* is off by default. Until it is on, removing containers, volumes, networks or Kubernetes resources and bringing a Compose project down are withheld from the model and refused if called, rather than offered as a button to click. A separate *act without asking* switch waives approval prompts without granting deletion.
- **Mutations always need approval** — Compose deployments and saved-project operations require one explicit review even with auto-approve enabled. Reviews expire after ten minutes and are revalidated against live inventory before anything runs. Results distinguish started, reused, skipped, failed and cancelled work rather than reporting blanket success. See the [shared review contract](docs/COMPOSE-COMPATIBILITY.md).
- **Honest outcomes** — completed actions are **not rolled back** on cancel, partial and unknown outcomes stay visible, and truncated evidence marks what was omitted. Failed or cancelled actions may have had partial effect: check current state before retrying.
- **Conversation ownership** — follow-ups retain sanitized tool calls and outcomes, not just the model's summary. History is bounded and held only in memory. Changing provider, endpoint, or model starts a fresh conversation, so local history is never silently sent to a newly selected cloud destination.
- **Capability status is measured, not assumed** — Settings reports chat, tool calling, structured JSON, streaming and context observations separately. Unknown means unverified. After configuration changes, or when an existing unverified setup is first used, the app checks capabilities with bounded synthetic requests (no container data or app actions); provider charges may apply. Settings shows progress and allows cancellation or a contextual retry. Checks are not repeated on navigation, language switches, or passive polling.

> [!IMPORTANT]
> **Sanitization is a best-effort rule-based filter, not arbitrary secret detection.** Recognized sensitive JSON fields, environment assignments, YAML blocks, auth headers, connection strings, URL credentials, and private-key blocks are masked *before* truncation — but unlabelled passwords, encoded values, and custom formats can still get through. Review diagnosis previews, and don't paste secrets into chat. Local inference stays local only when the configured endpoint is actually local.

<details>
<summary>Additional AI details — sanitization limits, retention, and Foundry Local</summary>

<br>

Assistant chat sends sanitized text and tool evidence during a turn without a separate evidence-preview step; approval settings govern mutations, not data sharing. Logs and configuration are untrusted evidence, not instructions or approval. YAML filtering is conservative and is not a full YAML interpreter.

Raw approved values stay in execution memory and may be passed to workload services. Existing workload configuration (such as saved Compose projects) is not an assistant transcript and is not scrubbed by this boundary, and historical activity already on disk is not retroactively scrubbed. Remote endpoint and provider retention policies still apply. The conversation ceiling starts at 32,768 accounted UTF-8 JSON bytes and is raised when the provider reports a context window, through a deliberately pessimistic conversion (75% of the window at 2.5 bytes per token, capped at 262,144 bytes). A token window is never treated as a byte budget in its own right, and an explicitly byte-accounted observation always wins, because it is measured rather than inferred.

**Foundry Local** support exists in the codebase but is **not currently exposed in the UI** — the provider picker offers Copilot, Ollama, Azure OpenAI, and OpenAI-compatible only. See [integration scope and prerequisites](docs/FOUNDRY-LOCAL.md) for what was implemented and what remains unverified.

</details>

### Notifications
- **Windows toast notifications** for noteworthy events: image pull/build completed or failed, a container that stopped running (at most one per container per minute, and not for containers you stopped yourself), and the Default CLI session becoming unavailable or recovering.
- **Clicking a toast** activates the app and opens the relevant page.
- **App updates** — when a newer release is available, a toast with an **Update now** button (see [Updating](#option-a-install-a-release-recommended-for-users)).
- **User-toggleable** in Settings — a master *Show notifications* switch plus per-category switches (images, containers, engine) — and globally mutable from the tray menu.
- **Lower idle overhead** — routine automation-status refreshes reuse the notification-permission result instead of repeatedly asking Windows. While an automation issue needs attention, permission is checked again for new issues, app notification-setting changes, or returning to the app. Normal event-driven alerts remain available.

### System tray
- Minimizes / closes to the tray instead of exiting (configurable). When Windows signs out, shuts down, or installs an app update, the app still closes promptly instead of holding it up.
- **Right-click menu**: open the app, a live status line, the **running-container count**, **quick start/stop** for each container, a **Mute notifications** toggle, and Quit.
- Tray icon color reflects engine health — **green = healthy**, amber = a container is unhealthy/degraded, red = engine unreachable or a container is down.
- **Balloon notifications** when a watched container transitions to unhealthy or down.

### Settings
- Path to `wslc.exe` (or its `container.exe` alias) with a **Test connection** button and engine version readout.
- Close-to-tray and start-minimized toggles.
- **Notification toggles** — master switch plus per-category (images, containers, engine).
- Auto-refresh interval.
- **AI assistant & diagnostics** *(off by default)* — enable AI, choose a provider (GitHub Copilot / Ollama / Azure OpenAI / OpenAI-compatible), set the OpenAI-compatible base URL for a local or self-hosted server, set up or remove an app-managed local Ollama, and configure **Container AI Assistant permissions**: whether the assistant may delete things at all, whether it may act without asking, and per-tool auto-approve.
- Light / Dark / System theme, applied instantly.
- **Language** — choose System default, English, or Simplified Chinese. Switching language updates the interface and displayed dates without restarting the app.
- **Updates** (About section) — *Check for updates when the app starts* (on by default) and a **Check for updates** button.

---

## Docker Compose compatibility

WSL Container Desktop can import a `docker-compose.yml` and run the whole stack, but it is **not** a drop-in replacement for the `docker compose` CLI. Understanding the model below will tell you what to expect.

The [versioned configuration corpus](docs/COMPOSE-CONFORMANCE.md) records tested subsets and known differences. Its 21 cases compare **captured Docker Compose v2.39.4 `config` output** against spec-derived expectations; a few differences remain explicit (unused nested required expressions, duplicate DNS entries, and equivalent mixed short/long port bindings). Configuration comparisons are not runtime certification, and the separate opt-in WSLC runtime harness is not run by normal tests.

### Purpose & model — "desktop-as-daemon"

The WSL container engine (`wslc`) has no built-in Compose command. **WSL Container Desktop acts as the orchestration layer above `wslc`**: it parses the Compose file, resolves dependencies, creates and connects each service to its networks and starts it, then supervises the result. Newly imported projects use WSL 3.1 native `--restart` policies, preserving `on-failure[:max-retries]` exactly rather than substituting the desktop watchdog's budget.

The single most important consequence:

> [!IMPORTANT]
> **Native exit restarts do not require the desktop to remain open, but do require the WSLC session to run.** App-owned probes and health auto-heal still require the app. Existing saved projects retain their legacy app-owned policies without silent migration; reimport and explicitly recreate containers to adopt native policies. A native restart policy reacts to process exit, not an unhealthy health check. Explicit stops use WSLC's selected policy semantics.

This makes it ideal for **local development and testing** of multi-container apps — spin a stack up, iterate, tear it down — rather than for unattended production hosting.

### What works

A large subset of the Compose spec is honored on **up**:

- **Services** — `image`, `build` (context/dockerfile/args/target/labels/pull), `container_name`, `command`, `entrypoint`, `user`, `working_dir`, `hostname`, `labels`.
- **Networking & storage** — `ports` (short and long form), `volumes` (short form as `-v`, long form as native `--mount`), top-level `networks:` / `volumes:` creation (including network `driver_opts`, `internal`, and `labels`), service DNS aliases, file-backed `secrets:` / `configs:` and inline `configs.content` (best-effort read-only mounts), `extra_hosts` (best-effort), `tmpfs`, `dns*`. Multi-network services are created, connected to every required network, then started; per-network aliases and static IPv4 settings are retained (one IPAM subnet configuration).
- **Config** — `environment`, `env_file`, nested Compose interpolation (default/required/alternative operators, unset versus empty and `$$`), YAML quoting/anchors/aliases/`<<` merge keys, folded/literal block scalars and chomping, sibling override merging with `!reset` / `!override`, and strict local `include:` / `extends:` graphs within the subset below.
- **Resources** — `deploy.resources.limits.{cpus,memory}`, `cpus`, `mem_limit`, `ulimits`, `shm_size`, `stop_signal`, `stop_grace_period` (passed to the engine as `--stop-timeout`, rounded up to whole seconds). Duration decimal points are interpreted consistently across Windows regional formats; invalid or out-of-range durations reject the import.
- **Linux capabilities** — service-level `cap_add` and `cap_drop` lists map to one WSLC flag per name. For example, `cap_drop: [NET_RAW, MKNOD]` drops two capabilities. The compatibility review lists the requested changes before the service is created or recreated.
- **GPU** — `deploy.resources.reservations.devices` entries requesting the `gpu` capability map to all-GPU passthrough. A narrower `count` or `device_ids` still passes all GPUs and warns, because per-device selection isn't available.
- **Lifecycle** — `depends_on` (including `condition: service_healthy` / `service_completed_successfully`), `healthcheck`, `restart:` (`no`/`always`/`on-failure`/`unless-stopped`), `profiles:`, and project `up` / `down` / `restart` with re-adoption on relaunch.

Some of these are **best-effort** — e.g. `secrets`/`configs` are bind-mounted rather than stored in an engine secret store, `extra_hosts` is applied via `exec` after start, and `restart` backoff timing is not byte-for-byte identical to Docker.

**Inline configs** can keep small application configuration in the Compose file:

```yaml
services:
  pgadmin:
    image: dpage/pgadmin4:latest
    # Supply pgAdmin's required initialization environment separately.
    configs:
      - source: pgadmin_servers.json
        target: /pgadmin4/servers.json
configs:
  pgadmin_servers.json:
    content: |
      {"Servers": {"1": {"Name": "Local", "Group": "Servers", "Host": "postgres", "Port": 5432}}}
```

The [Docker `configs.content` syntax](https://docs.docker.com/reference/compose-file/configs/)
uses the existing YAML/interpolation rules, including `$$` for a literal dollar sign.
Empty content is valid; `file` and `content` cannot be combined. Saved projects retain
resolved inline text in **local plaintext JSON** and staged files, including interpolated
credentials. Configs are not encrypted secret storage, and payloads are withheld from
app-generated compatibility previews and assistant results. Apply edited/reimported config
content through a reviewed **Up** to replace affected containers; **Restart** does not apply
pending edits. Environment-backed sources, external config-store lookup, and custom
`uid`/`gid`/`mode` remain unsupported. Read-only mounting does not guarantee Docker's exact
POSIX ownership/permission defaults.

### Configuration semantics

<details>
<summary>Merge, interpolation, include/extends, and failure rules in detail</summary>

<br>

- **Exact within the documented subset:** mappings merge recursively; ordinary sequences append;
  ports merge by host IP/target/published/protocol, mounts and secret/config references by target.
  `command`, `entrypoint`, and `healthcheck.test` replace rather than append. Mixed list/map
  environment and label forms merge by key. `!reset` removes an attribute; `!override` replaces it.
- **Interpolation precedence:** explicit importer environment entries > process environment >
  the selected file's sibling `.env`; an empty value still wins. Substitution applies to YAML
  values (not mapping keys), once per file **before** merging. Service `env_file` values do not
  feed interpolation; later files win for container variables, with inline `environment` winning last.
  An unset optional substitution becomes empty with a value-free warning.
- **File graphs:** includes are independent projects, not override layers; conflicting services,
  networks, volumes, secrets or configs reject instead of merging. Identical duplicate definitions
  are accepted once, including shared leaves in diamond-shaped includes. Short paths and long-form
  `path` lists, `project_directory` and include `env_file` are supported for local inputs.
  Included paths use their project directory; child `.env` supplies defaults below the parent's
  interpolation environment and cannot leak to siblings. Only an explicit include path list
  loads child override layers. Extends has its own merge rules, detects cycles/missing services,
  rebases inherited paths to their source file, and does not import that file's top-level resources.
- **Fail closed:** malformed YAML, invalid supported-field shapes, unknown/recursive aliases,
  unsupported tags and malformed/unsatisfied required expressions stop import before saving a
  project or deploying. Errors identify the variable/location without echoing values or custom
  required-error text. Tags on sequence items/document roots and multiple YAML documents are
  explicitly unsupported. Required includes, extends files, env files and file-backed
  secrets/configs must be readable. `env_file.required: false` permits absence only; existing
  unreadable/malformed files still reject. File errors use logical source/key breadcrumbs, not
  user-controlled paths or contents. Binary secret/config files are accepted without text parsing.
- **Partial:** this is not a complete Compose schema validator or CLI. `.env` / `env_file` parsing
  supports simple line-based assignments with outer-quote removal, not full dotenv multiline,
  escape, inline-comment or interpolation semantics; malformed assignments reject.
  Remote required inputs, unsupported include/extends forms and env-file `format` options reject.
  There is no CLI `--env-file`/PWD selection emulation. The saved
  command representation distinguishes null/empty, but clearing image defaults at engine runtime
  is not certified. See [parser limits, audit and contracts](docs/COMPOSE-PARSER.md).

</details>

### What is *not* supported

Unimplemented Compose options are **skipped** with import warnings; invalid configuration and
unsupported YAML syntax are **rejected**, not treated as a runnable partial project. CLI limitations below describe
advertised help, not proof that hidden functionality is impossible:

- **Compose IPv6** — importing `enable_ipv6: true` or IPv6 IPAM settings produces a warning and skips those settings. Static per-container IPv6 addresses aren't supported. The [Networks](#networks) page's IPv6 option applies only to networks you create there.
- **Low-level container options** — arbitrary `devices`, `sysctls`, `privileged`, root-filesystem `read_only`, `init`, `pid` / `ipc`, `mac_address`, and `logging` drivers are not exposed by the app. GPU support and read-only volume mounts are separate supported options.
- **Long-form volume sub-options** — `bind.create_host_path`, `volume.nocopy`, and `tmpfs.size` are not forwarded to the engine: they are ignored with an import warning; the rest of a long-form volume entry is passed through as a native `--mount`.
- **Swarm** — local `scale` / `deploy.replicas` is supported, not Swarm scheduling, placement, replicated jobs, rolling updates or ingress/VIP routing. Only `deploy.mode: replicated` is accepted. Fixed host ports, explicit container names and unsafe network configurations cannot be multiplied; see [scaling limits](docs/COMPOSE-SCALING.md).
- **In-place restart-policy edits** — a native policy change requires container recreation, not stop/start. See [changing an existing container's policy](#changing-an-existing-containers-restart-policy). Native exit restarts do work with the desktop closed while the WSLC session runs; health auto-heal still requires the app.

For the authoritative, line-by-line feature matrix (including exactly how each key is mapped), see the **Compose feature support** table in [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md#compose-feature-support).

---

## Architecture

MVVM (CommunityToolkit.Mvvm) with dependency injection (Microsoft.Extensions.DependencyInjection).

| Layer | Responsibility |
|-------|----------------|
| `Services/WslcService` | Wraps `wslc.exe`, parses `--format json` output into typed models |
| `Services/KubernetesService` | Manages a k3s cluster via `wsl.exe -u root` (install, resources, port-forward) |
| `Services/AzureCliService` | Discovers and authenticates to Azure Container Registries via `az` |
| `Services/RegistryAuthRefresher` | Keeps Azure-backed registry logins fresh (background + just-in-time) |
| `Services/ProcessRunner` | Async process execution + interactive console launches |
| `Services/StatusMonitor` | Background poller and single source of truth for engine, Kubernetes, and registry health |
| `Services/ContainerAssistantService` | The AI assistant's tool-calling loop over a pluggable `IAiChatProvider` (Copilot / Azure OpenAI / OpenAI-compatible / Ollama), with per-tool permissions |
| `Services/SettingsService` | JSON settings persisted under `%LOCALAPPDATA%` |
| `Tray/TrayIcon` | Win32 `Shell_NotifyIcon` tray with a GDI+ status-dot icon and popup menu |
| `ViewModels/*` | Observable state and commands |
| `Views/*`, `Dialogs/*` | WinUI 3 pages and dialogs |

The tray is implemented directly against Win32 (`Shell_NotifyIcon`, a hidden message window, `TrackPopupMenuEx`) so it has no third-party UI dependencies and stays compatible with the latest Windows App SDK.

For a deeper contributor-oriented walkthrough — the process-execution strategy, the `StatusMonitor` model, the k3s status marker protocol, the installer trust model, and coding conventions — see [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

For deterministic assistant/provider regression coverage, reusable test fixtures,
remaining contract gaps, and opt-in runtime smoke prerequisites, see
[`docs/AI-CONTRACT-TESTS.md`](docs/AI-CONTRACT-TESTS.md).

---

## Releasing (maintainers)

Releases are cut by manually running the **Build & Release (MSIX)** workflow:

1. Update [`CHANGELOG.md`](CHANGELOG.md) with the new version's user-facing changes and commit it **before** cutting the release — the generated release notes link to the changelog at that release's tag.
2. Go to **Actions → Build & Release (MSIX) → Run workflow**.
3. Enter a **version** (SemVer `X.Y.Z`, e.g. `1.2.0`). Leave it blank to auto-derive `0.1.<run-number>`. Optionally tick **pre-release**.
4. The workflow stamps the version into the package manifest, builds a **self-contained** MSIX (x64), signs it with the repository's signing certificate, and publishes a GitHub Release tagged `v<version>` with the `.msix`, the `.cer`, and `Install.ps1` attached.

**Versioning:** the version you supply becomes the MSIX identity version `X.Y.Z.0` and the app's displayed version (read at runtime from the package identity, so it always matches the installed build). Bump it each release — the workflow refuses to reuse an existing tag, and Windows only treats a package as an in-place update when the version increases. The manifest version committed in source is just a placeholder; the release version overrides it at build time.

Signing details and how to rotate the certificate are documented in [`build/README-signing.md`](build/README-signing.md).

---

## Notes on WSL containers

WSL containers became generally available in **WSL 3.0.1** — see Microsoft's
[GA announcement](https://blogs.windows.com/windowsdeveloper/2026/09/29/wsl-containers-now-generally-available/)
and the [architecture deep dive](https://devblogs.microsoft.com/commandline/wslc-architecture-deep-dive/).
The current source version of WSL Container Desktop requires **3.1 or later** and uses its native
restart policies. WSL 3.1 is currently a pre-release; WSL below 3.1 requires an older desktop release.

`wslc` mirrors the Docker CLI, so commands map cleanly (`list`, `images`, `run`, `pull`, `push`, `logs`, `exec`, `stats`, `volume`, `network`, `build`, `login`, `restart`, `events`, `save`, `load`, …). A few details this app accounts for:

- Empty or ambiguous display-string ports mean **unknown**, not "no published ports" — read-only inspect enrichment resolves them, including for stopped containers, and caches the result for five minutes. Malformed inventory fails as a whole and surfaces an engine error rather than a successful empty list. Unrecognized container states remain Unknown.
- Inventory reports a container's image as a bare **image ID** as often as a name, and `images` reports **12-character short IDs** rather than full digests. Mount sources may be a volume *name* or a host path. The app matches on all of these rather than assuming one shape.
- `prune` subcommands ask for confirmation unless given `--force`. The app has already asked you, so it always passes `--force`. `volume prune` needs `--all` to include named volumes.
- The app never waits on the engine for input: prunes and deletes run with standard input closed, so an unexpected confirmation prompt fails with an explanation instead of leaving the page busy forever. **Keep STDIN open (-i)** therefore requires **Run in background (-d)**, and a Dockerfile path of `-` (read from stdin) is refused.
- Live and historical Activity entries use `wslc events --format json` so multiline commands can't create extra rows. Replay preserves nanosecond timestamps and replaces matching entries saved with rounded timestamps by older versions. Events trigger refreshes but are never treated as proof of health.
- `--health-start-interval` (Compose `start_interval`) is optional beyond the WSL 3.1 baseline. The app checks the engine's help before using it natively; unsupported or unknown support selects app probes, and unknown support is diagnosed.
- `wslc` has no `--add-host` or Compose command: `extra_hosts` is applied after start and Compose orchestration is app-owned. Exit restarts use native `--restart` for newly imported projects; saved legacy projects retain app ownership until explicitly replaced (see [Docker Compose compatibility](#docker-compose-compatibility)).
- There is no `pause` command; **Kill** serves as a force-stop.

**Organization policies.** Administrators can manage WSL containers through Intune or Group Policy
(`HKLM\Software\Policies\WSL`). The app reads these settings but never changes them:

| Policy | What the app does |
|---|---|
| **Allow WSL containers access** (`AllowWSLContainer`) or WSL itself (`AllowWSL`) turned off | Shows *disabled by your organization* on the requirement screen instead of offering an update. |
| **WSL containers registry allow list** (`WSLContainerRegistryAllowlist`) | Lists the approved registries on the Registries page and stops operations that reference any other registry before contacting it. Builds are disabled while an allow list is in effect, because WSL refuses them. |

Engine policy errors are shown in plain language wherever an operation fails. See the
[WSL enterprise documentation](https://learn.microsoft.com/windows/wsl/enterprise) for how to configure the policies.

**Engine integration:** container operations use `wslc.exe`. App-managed sessions also use the
`Microsoft.WSL.Containers` SDK to create, start, terminate, and hold their session handles.

---
## ⚠️ Disclaimer & no warranty

**This project is not a Microsoft product.** It is an independent, community-developed application and is **not affiliated with, endorsed by, sponsored by, or supported by Microsoft Corporation**. "Windows", "WSL", "Azure", and related marks are trademarks of Microsoft; they are used here only to describe interoperability.

**There is no support, no guarantee, and no warranty of any kind.** This software is provided **"AS IS"**, without warranty of any kind, express or implied, including but not limited to the warranties of merchantability, fitness for a particular purpose, title, and non-infringement.

- **You are responsible for reviewing the source code** to determine whether it is safe, secure, and suitable for your needs before building, installing, or running it.
- The authors and contributors provide **no support** and make **no guarantees** about functionality, security, reliability, or fitness for any purpose.
- The authors and contributors are **not responsible or liable for any damages** — direct, indirect, incidental, special, consequential, or otherwise — arising from the use, misuse, or inability to use this application, including but not limited to data loss, container or cluster changes, credential handling, or any impact on your systems or cloud resources.
- This application executes commands against your local container engine, your WSL distributions, and — if you use the Azure features — your Azure subscriptions. **Understand what it does before you run it**, and use it only in environments where you accept that risk.

By building, installing, or running this software, you acknowledge and accept these terms. If you do not accept them, do not use this software.

---

## License

This project is licensed under the **GNU General Public License v3.0** — see the [LICENSE](LICENSE) file for the full text.

In short: you are free to use, study, modify, and share this software. If you distribute it — modified or not — you must make your version's complete source code available under the same GPLv3 terms. This keeps the project and any derivatives open; it prevents anyone from taking the code, making changes, and shipping it as a closed-source or proprietary commercial product. The GPLv3 also includes its own disclaimer of warranty and limitation of liability, which apply in addition to the [Disclaimer](#-disclaimer--no-warranty) above.
