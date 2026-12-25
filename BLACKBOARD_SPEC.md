# BlackBoard — Local Developer Server & Site Control Center

> A sleek, fast, all-in-one Windows developer utility built with **C# (.NET 8/9 + WPF)** for installing servers, managing ports, running local websites with custom domains & `www` paths, and importing manual packages—without the usual config headaches.

---

## 1. Naming Note: "BlackBoard"

**BlackBoard** is a strong, memorable name (and fits your `BB` workspace well) with a clean "developer control board" vibe.

> **Heads-up for public release:** "Blackboard" is a trademarked name in education software (Blackboard Learn by Anthology).
> - For personal use or portfolio projects, **BlackBoard** is totally fine.
> - If you plan to publish commercially or on the Microsoft Store, consider a slight variation to avoid trademark issues: **BlackBoard Dev**, **BoardStack**, **LocalBoard**, or **DevBoard**.

---

## 2. Core Features (Solving Real Developer Headaches)

### A. Server & Runtime Manager (Auto + Manual Packages)
- **One-Click Catalog:** Download, extract, and run isolated versions of:
  - **Web Servers:** Nginx, Apache, Caddy
  - **Databases:** MySQL, MariaDB, PostgreSQL, Redis, MongoDB
  - **Runtimes:** PHP (multiple versions side-by-side), Node.js, Python, Go
  - **Dev Tools:** Mailpit (local email catcher), phpMyAdmin / Adminer
- **Zero Windows `PATH` Pollution:** Every package lives cleanly inside `BlackBoard/packages/<tool>/<version>/`.
- **Manual Package Import (Offline / Custom Builds):**
  - Drag-and-drop a `.zip` / `.7z` archive or browse to a local folder/executable.
  - Define executable path, start arguments, default port, and config template so you can manage *any* custom server or offline download.

### B. Live Running Servers & Port Control Center
- **Real-Time Port Monitor:** Displays all BlackBoard-managed servers **plus** external Windows processes currently listening on ports (e.g., another Node/Docker/IIS process).
- **One-Click Actions:**
  - **Start / Stop / Restart** individual services or an entire stack.
  - **Change Port Easily:** Edit a port right in the UI (e.g., `3306 → 3307` or `80 → 8080`); BlackBoard automatically updates the server's config file and restarts cleanly.
  - **Port Conflict Resolver:** Highlights conflicts in red, shows which process (PID + name) owns the port, and offers a one-click **Kill Process** or **Auto-Assign Free Port**.

### C. Local Websites, Custom Domains & Custom `www` Paths
- **Custom Local Domains:** Create sites like `myapp.test`, `api.shop.local`, or `portfolio.dev`.
- **Custom Document Root (`www` Path) per Domain:**
  - Map *each* domain to any folder on any drive (e.g., `D:\Projects\Shop\public`, `C:\Work\ClientA\dist`)—no forced single `htdocs` folder.
- **Per-Site Mode:**
  - **Static / PHP Site:** Serve directly via Nginx/Apache with a pinned PHP version.
  - **Reverse Proxy:** Point `api.myapp.test` → `http://127.0.0.1:3000` (great for Node, .NET, Vite, or Python apps).
- **Automatic `hosts` File Sync:** Safely adds/removes `127.0.0.1 myapp.test` inside `C:\Windows\System32\drivers\etc\hosts` inside a managed `# BEGIN BLACKBOARD` block.
- **One-Click Trusted Local HTTPS / SSL:**
  - Simple **`SSL / HTTPS` toggle** per local site (`https://myapp.test`) with zero browser warnings.
  - Creates a one-time **BlackBoard Local Root CA** trusted by Windows (using pure C# `CertificateRequest` or bundled `mkcert` for automatic Chrome, Edge, Opera, and Firefox trust).
  - Automatically generates per-domain `.crt` + `.key` (with SAN), configures Nginx/Apache on port `443`, and optionally redirects HTTP → HTTPS.

### D. Built-in SSH & Easy Deploy (FTP / FTPS / SFTP)
- **SSH Manager & Key Vault:**
  - Save remote server profiles (host, port, username, SSH key or password encrypted via Windows DPAPI / Credential Manager).
  - One-click **Generate `ed25519` SSH Key**, copy public key, and launch an SSH session directly for any project.
- **Easy Push / Deploy (FTP, FTPS, SFTP):**
  - Link any local site to remote targets (**Staging**, **Production**) with custom remote root paths (e.g., `/public_html`).
  - **Smart Sync & Push:** Uploads only modified files (diff-based) with live progress bars and speed/ETA.
  - **Ignore Rules:** Auto-skips `.git`, `node_modules`, `.env`, and custom `.bbignore` patterns.
  - **Optional Post-Deploy SSH Hook:** Run remote commands automatically after upload (e.g., clear cache, restart service, run migrations).

### E. BlackBoard Market (Addons & Extensions)
- **Built-in Addon Marketplace:** Browse, search, install, update, or disable official and community addons directly inside BlackBoard.
- **What Addons Can Provide:**
  - **Stack & Server Packs:** One-click presets (WordPress, Laravel, MERN, FastAPI, Docker Bridge).
  - **Developer Tools:** Local Mailpit viewer, AI Error/Log Explainer, Tunnel/Share Localhost URL, Database Quick Browser, Cron Simulator.
  - **UI Themes & Icon Packs:** Extra Day/Night themes and custom sidebar palettes.
- **Manual Addon Install:** Drag-and-drop a `.bbaddon` (`.zip`) package to install offline or custom team addons.
- **Clean Plugin Architecture:** Powered by an `addon.json` manifest + lightweight `IBlackBoardAddon` C# SDK loaded cleanly via `.NET AssemblyLoadContext`.

### F. Team Collaboration & Customer Live Preview (No Hosting Needed)
- **Share with Customer (Real-Time Live Preview):**
  - Click **"Share with Customer"** on any local site (`myapp.test`) to generate an instant public HTTPS URL—no real hosting or router port-forwarding required.
  - **Engine:** Uses **Cloudflare Quick Tunnels (`cloudflared`)** out of the box (free, zero account needed, instant HTTPS) with optional support for a custom branded relay domain later (e.g., `client-demo.blackboard.live`).
  - **Customer Controls:**
    - **One-click Copy Link + QR Code** (customers can scan and preview on mobile instantly).
    - **Optional Password / PIN Gate** (local proxy check before forwarding requests).
    - **Auto-Expire Timer** (30 min / 2 hrs / until stopped) + **Instant Kill Switch**.
    - **Live Request Feed:** See real-time hits as the customer browses (*"Customer opened `/pricing` — 200 OK"*), and any local code edits appear live on refresh.
- **Team Collaboration on the Same Project:**
  - **Shareable `blackboard.json` Blueprint (Git-friendly):** Commit required server versions, local domain, `www` path, ports, and SSL settings so teammates clone the repo and click **"Sync Project Stack"** to match your setup identically.
  - **LAN Auto-Discovery:** Share local sites across the same office Wi-Fi via mDNS for instant QA/designer testing.
  - **Optional Team Sync & Deploy Lock:** Encrypted `.env` / deploy target sharing + live lock indicator (*"Alex is deploying to Staging"*) so teammates don't overwrite each other's FTP/SFTP pushes.

### G. Built-in In-App Browser with Developer Tools (`WebView2`)
- **Open Any Local Project Inside BlackBoard:** Preview `https://myapp.test` or `http://localhost:3000` right inside a split pane or dedicated tab—no constant alt-tabbing to an external browser.
- **Full Chromium DevTools Built-In:** Powered by **Microsoft WebView2** (already pre-installed on Windows 10/11, ~0 MB extra bloat):
  - Press **`F12`** or click **Inspect** (`CoreWebView2.OpenDevToolsWindow()`) for full Elements, Console, Network, Application, and Performance DevTools.
  - **Responsive Viewport Switcher:** One-click toggle between **Desktop**, **Tablet**, and **Mobile** widths right inside BlackBoard.
  - **Live Auto-Reload:** Optional `FileSystemWatcher` on the site's `www` folder to refresh the preview automatically whenever you save code.
  - **Quick Controls:** URL bar, Back/Forward/Hard Refresh (clear cache), Screenshot capture, and "Open in External Browser".

### H. Developer Quality-of-Life Extras
- **Live Log Tail:** View real-time `stdout` / `stderr` and Nginx/Apache error logs inside the main panel.
- **Quick Launchers:** One click to open a site in the browser, open its folder in Explorer, open in **VS Code**, or open a terminal pre-loaded with that site's runtime `PATH`.

---

## 3. UI / UX Design (Matching Your Reference Style)

Your reference UI is an **ideal layout** for BlackBoard—minimal, dark-first, rounded, and super scannable:

```text
┌─────────────────────────────────────────────────────────────────────────┐
│                    [ 🔍 Search sites, ports, or Ctrl+K ]         ─  □  ×│
├──────────────────────────┬──────────────────────────────────────────────┤
│  [ + New Site / Server ] │  myapp.test                   [Start] [Stop] │
│                          │  D:\Projects\MyApp\public      [VS Code] [🌐]│
│  📁 Servers              │                                              │
│    ◌ Nginx      :80      │  ┌────────────────────────────────────────┐  │
│    ◌ MySQL      :3306    │  │  ✓  hosts entry mapped (127.0.0.1)     │  │
│                          │  │  ✓  Nginx vhost config valid           │  │
│  📁 Local Sites          │  │  ◌  Starting PHP 8.3 FastCGI...        │  │
│    ● myapp.test          │  └────────────────────────────────────────┘  │
│    ● api.local           │                                              │
│                          │  ┌────────────────────────────────────────┐  │
│  📁 Packages             │  │  ■ Port 80   (Nginx)   [ 80 ]  [ OK ]  │  │
│    ◌ PHP 8.3             │  │  ■ Port 3306 (MySQL)   [3306]  [BUSY]  │  │
│  🚀 Deploy (SSH / FTP)   │  └────────────────────────────────────────┘  │
│  🌐 Preview + DevTools   │                                              │
│  🧩 Market (Addons)      │  [ > Live logs / SSH / quick command...   ]  │
└──────────────────────────┴──────────────────────────────────────────────┘
```

### Layout Mapping
1. **Top Bar:** Borderless rounded window with a centered **Command Palette / Search Pill (`Ctrl + K`)** to jump to any site, port, or action.
2. **Left Sidebar:**
   - Top accent **`+ New`** button (uses the user's selected accent color).
   - Color-coded collapsible groups (**Servers**, **Local Sites**, **Packages**) plus quick-access **Deploy (SSH/FTP)** and **Market (Addons)** tabs, with live status dots/spinners and optional Git branch indicator per site.
3. **Right Workspace:**
   - Selected server or site overview with quick controls.
   - **Step-by-step Health Checklist** (green checkmarks for ready steps, animated spinner for in-progress actions).
   - **Compact Status & Port Cards** with green/red status pills.
   - **Bottom Live Log / Quick Action Bar**.

### Sleek Animated Loading (Splash) Screen
- Frameless, rounded splash window matching the active Day/Night theme + Accent color.
- Minimal geometric **BlackBoard** logo pulse + thin animated accent progress bar.
- Real startup status messages (*"Scanning active ports…"*, *"Loading local domains…"*, *"Initializing servers…"*).
- Smooth opacity fade-out into the main window (target load time: **< 1 second**).

### Day / Night Theme + Accent Color Selector
- **Theme Modes:** `Dark` (charcoal/obsidian like your reference), `Light` (clean soft gray/white), and `Follow Windows`.
- **Accent Color Selector:**
  - Curated presets: **Ocean Blue** (like your reference), **Emerald**, **Violet**, **Amber**, **Coral**, plus a **Custom Hex Color Picker**.
  - Powered by dynamic WPF `ResourceDictionary` brushes (`AccentBrush`, `AccentHoverBrush`, `SurfaceBrush`, `CardBrush`, `BorderBrush`) so switching themes or accents updates the entire UI **instantly without restarting**.

---

## 4. C# Technical Architecture (.NET 8/9 + WPF)

### System Flow

```mermaid
flowchart LR
    UI["BlackBoard.App (WPF + MVVM)"] --> Core["BlackBoard.Core"]
    Core --> Proc["ProcessManager (Start/Stop/Logs)"]
    Core --> Ports["PortScanner (Win32 TCP Table)"]
    Core --> Pkg["PackageManager (Catalog + Manual Zip)"]
    Core --> Sites["SiteManager (Vhosts + Local SSL)"]
    Core --> Deploy["DeployService (SSH / SFTP / FTP)"]
    Core --> Share["LiveShareService (Customer Tunnel + LAN)"]
    Core --> Market["AddonManager (Market + Plugins)"]
    Sites --> Hosts["Elevated HostsHelper (etc/hosts + Root CA)"]
    Core --> DB[("SQLite + Encrypted Vault")]
```

### Recommended NuGet Packages
| Package | Purpose |
| :--- | :--- |
| **`WPF-UI`** *(or custom clean styles)* | Modern Windows 11 rounded controls, Mica/Acrylic backdrop, icons |
| **`CommunityToolkit.Mvvm`** | Clean MVVM (`[ObservableProperty]`, `[RelayCommand]`) |
| **`Microsoft.Data.Sqlite`** | Fast local storage for sites, custom packages, deploy profiles, and addons |
| **`SharpCompress`** | Extracting `.zip`, `.7z`, `.tar.gz` for auto & manual packages |
| **`Hardcodet.NotifyIcon.Wpf`** | System tray icon to start/stop servers without opening the window |
| **`FluentFTP`** | Fast, reliable FTP / FTPS uploads with progress & diff sync |
| **`SSH.NET` (`Renci.SshNet`)** | Native C# SSH commands, key auth, and SFTP deployments |
| **`Microsoft.Web.WebView2`** | Built-in Chromium project browser + full `F12` Developer Tools |

### Solution Structure
```text
BlackBoard/
├── BlackBoard.sln
├── BlackBoard.App/                # WPF UI, SplashScreen, Themes (Dark/Light/Accents)
│   ├── Views/
│   ├── ViewModels/
│   ├── Themes/
│   │   ├── Dark.xaml
│   │   ├── Light.xaml
│   │   └── Accents.xaml
│   └── Controls/
├── BlackBoard.Core/               # Pure C# business logic (no UI dependency)
│   ├── Models/                    # ServerPackage, LocalSite, PortEntry, AppSettings
│   ├── Services/
│   │   ├── ProcessManager.cs      # Starts/stops servers, streams stdout/stderr
│   │   ├── PortScanner.cs         # Detects active ports & PIDs via Win32 IPHelper
│   │   ├── PackageDownloader.cs   # Downloads with progress + manual archive import
│   │   ├── SiteConfigGenerator.cs # Generates Nginx/Apache vhost configs
│   │   ├── LocalSslService.cs     # Local Root CA & per-domain SSL certs
│   │   ├── DeployService.cs       # FTP/FTPS (FluentFTP) & SSH/SFTP (SSH.NET)
│   │   ├── LiveShareService.cs    # Customer live preview tunnel (cloudflared) + PIN gate
│   │   ├── TeamSyncService.cs     # blackboard.json export/sync & LAN discovery
│   │   ├── AddonManager.cs        # Market catalog, .bbaddon installer & loader
│   │   └── HostsFileService.cs    # Safely updates Windows etc/hosts
│   └── Data/
├── BlackBoard.AddonSdk/           # Lightweight public SDK (IBlackBoardAddon)
└── BlackBoard.HostsHelper/        # Tiny CLI invoked with UAC for hosts & Root CA
```

### Handling Windows Permissions Cleanly
- Running the entire IDE/app as Administrator is bad practice (it breaks drag-and-drop and launches child apps elevated).
- Instead, keep **BlackBoard.App** running as a normal user, and only invoke a tiny **`BlackBoard.HostsHelper.exe`** with UAC elevation when adding/removing a domain in `C:\Windows\System32\drivers\etc\hosts`.

---

## 5. Phased MVP Roadmap

1. **Phase 1 — Shell, Theme & Live Port Monitor (Week 1)**
   - Frameless rounded WPF shell matching your reference layout.
   - Animated splash screen + Day/Night toggle + Accent color picker.
   - Real-time Port Scanner (see all active ports, process names, PIDs, and Kill button).
2. **Phase 2 — Server & Manual Package Manager (Week 2)**
   - Download & extract Nginx, PHP, and MySQL from a JSON catalog with live progress bars.
   - Manual `.zip`/folder package importer.
   - Start/Stop/Restart + Port editor + live log viewer.
3. **Phase 3 — Local Sites, Custom Domains, Local SSL & In-App Browser (Week 3)**
   - Add local sites with custom domain + custom `www` path (or reverse proxy port).
   - Auto-generate Nginx vhost configs + safe `hosts` file updates.
   - One-click **Local Trusted HTTPS/SSL** toggle per site.
   - **In-App `WebView2` Browser** with `F12` DevTools, responsive viewport switcher, and auto-reload on file save.
   - Open in External Browser / VS Code / Explorer buttons.
4. **Phase 4 — SSH, FTP/SFTP Deploy, Customer Live Share & Addon Market (Week 4–5)**
   - SSH server profiles, `ed25519` key generator, and one-click FTP/FTPS/SFTP push with ignore rules and progress UI.
   - **Share with Customer** one-click live HTTPS tunnel (`cloudflared`) with QR code, PIN gate, expiry timer, and kill switch.
   - `blackboard.json` team environment blueprint export/import.
   - **BlackBoard Market** UI + `addon.json` / `.bbaddon` plugin loader with 2–3 starter addons.
5. **Phase 5 — Polish & Power Features**
   - `Ctrl+K` Command Palette, system tray quick-controls, Git branch detection per site, and auto-updater.
