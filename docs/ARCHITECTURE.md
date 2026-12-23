# Ventrail architecture

This is the technical overview for developers and assessors. The week-by-week reasoning, the
problems found and the decisions made are in [DEVLOG.md](../DEVLOG.md).

## 1. Layers (MVVM)

```
Views (XAML)  ──binding──▶  MainDashboardViewModel  ──interfaces──▶  Services
 Pages, dialogs, toasts        (partial: core, .Feedback,           IRepositoryManager        → RepositoryManager (LibGit2Sharp)
                                .Network)                           IIntelligentStorageEngine → IntelligentStorageEngine (ML.NET)
                                                                    INetworkNodeCoordinator   → NetworkNodeCoordinator (sockets + DHT)
                                                                    ISpecializedFileHandler   → SpecializedFileHandler (optional, not built)
                                                                    IRecentRepositoryStore    → JsonRecentRepositoryStore
```

- **App.xaml.cs** is the only place where concrete classes are chosen. `--demo` swaps in
  `MockRepositoryManager`, `MockNetworkNodeCoordinator` and `InMemoryRecentRepositoryStore`, so
  the UI can be shown without touching real files, the firewall or the network.
- The ViewModel uses CommunityToolkit.Mvvm (`[ObservableProperty]`, `[RelayCommand]`). All slow
  work runs on background threads; errors become plain-language `VentrailException`s, shown as
  toasts and written to the activity log.
- **Views, in a game-launcher style:**
  - `MainWindow` holds the navigation sidebar, the pages and the overlays. The sidebar has the
    logo, the repository card with its drop-down, Home / Changes / History / Network with badges,
    and theme / help / about / exit at the bottom.
  - `RepositoryView` is the Changes and History pages: a page header (title, scan, show in
    Explorer), the list, and the detail pane (inline diff, version details).
  - `WelcomeView` (hero banner), `NetworkView` and `SummaryView` are the other pages.
- **Themes:**
  - `Themes/Colors.Dark.xaml` and `Colors.Light.xaml` define the same colour keys, and
    `Themes/Theme.xaml` holds every style.
  - Views only use colours through `{DynamicResource}`, so `ThemeManager` can swap the colour
    dictionary at runtime: Light, Dark, or Match Windows (it follows Windows while open).
    It also matches the title bar and saves the choice in `%AppData%\Ventrail\settings.json`.
  - The ViewModel only holds `CurrentTheme`; `App.xaml.cs` applies it.
  - Fonts: Segoe UI Variable (Text and Display) and Cascadia Mono, with Windows 10 fallbacks.
- `RepositoryManager` opens the Git repository for each operation and closes it afterwards
  (LibGit2Sharp objects aren't thread-safe), so the `.git` folder is never left locked.

## 2. Version control (Weeks 2-7)

| Feature | Where |
|---|---|
| Open/create a repository; refuse drives and system folders | `RepositoryManager.InitRepository`, `WhyFolderIsTooBroad` |
| Default `.gitignore` for Office lock files, `Thumbs.db`, build folders | `RepositoryManager.DefaultGitignore` |
| Scan, stage, commit, history | `ScanWorkingDirectory`, `Stage`, `Commit`, `GetCommitHistory` |
| Restore an old file (history is never rewritten) | `RestoreFileFromCommit` |
| Discard changes, with a safety copy in the Recycle Bin | `DiscardChanges`, `SafeDelete` |
| Exact file paths only (names like `report[1].docx` are never read as patterns) | `StageExact`, `WriteFromCommit` |
| Line-by-line diff | `GetFileDiff` |
| Jupyter notebooks compared cell by cell | `NotebookReader`, `NotebookDiff` |
| Word, Excel, CSV, PowerPoint and PDF files compared by their contents | `DocumentDiff` (picks the type), `WordDocumentDiff`, `SpreadsheetDiff`, `CsvDiff`, `PresentationDiff`, `PdfDiff` |

**Jupyter notebooks.** A `.ipynb` file is one JSON document that mixes the cells the user wrote
with their outputs (results, charts as embedded pictures), so a line-by-line diff is mostly noise.
- `NotebookReader` reads the cells (nbformat 4, and the older format 3): kind, source lines, and a
  SHA-256 of the outputs.
- `NotebookDiff` pairs the cells of both versions: identical cells first (longest common
  subsequence), then cells with the same id (nbformat 4.5+), then in order.
- It shows only cells whose source changed, each under a heading such as *Cell 3 · Code · changed*.
  Outputs are counted ("results changed in 2 cells") but never shown.
- Notebooks up to 25 MB are compared this way (plain text stops at 2 MB), because most of a
  notebook's size is outputs. A notebook that can't be parsed falls back to the text diff.
- Git still stores the whole file, outputs included, so restoring a version brings back exactly
  what was saved.

**Documents.** Each type is read into a list of plain items, and the two lists are lined up by
`SequenceAligner`, so something added in the middle doesn't make everything after it look changed.
- `OfficePackage` opens `.xlsx` and `.pptx` files (a zip of XML files) without any library.
- `TableDiff` compares Excel sheets and CSV files: sheets by name, columns by their headings, rows
  by their contents, then cell by cell. Formulas are compared relative to their cell, so a formula
  that only moved down isn't a change. Up to 500,000 cells.
- `PresentationDiff` compares slides in their order, then the paragraphs and notes on each one.
- `PdfDiff` reads the text with PdfPig and compares sentences, because one added word can move every
  line after it. Up to 500 pages.
- Files up to 25 MB are compared. One that can't be read (damaged or password-protected) gets a
  plain message instead.

## 3. AI storage advisor (Weeks 8-9)

- **Model:** ML.NET **FastTree** binary classifier, *heavy* vs *light*. A file is heavy if one
  saved version adds at least 1 MB to the history after Git's zlib compression.
  - Trained offline by `Ventrail.ModelTrainer` on 6,180 files (`data/training-data.csv`).
  - Shipped as `MLModels/ventrail_classifier.zip`.
- **Features** (`FileFeatures`): log of the size, entropy of the file's header bytes (close to 8 =
  already compressed), share of zero bytes, share of printable text, the format detected from
  the magic bytes, and the family of the extension (document, image, video...).
- **Results on the held-out test set:** 99.92 % accuracy, F1 (heavy) 0.990. The old "≥ 50 MB" rule
  only found 6 % of heavy files. Full report: `Ventrail.ModelTrainer/data/metrics.md`.
- **`SuggestionWriter`** (rule-based, offline) turns the verdicts into a commit message of at most
  72 characters, storage advice and "leave out" suggestions. Nothing leaves the computer.

## 4. Peer-to-peer (Weeks 10-13)

### Ports and firewall
- **TCP 4001** carries version transfers; **UDP 4002** handles discovery and the DHT.
- `FirewallAuditor` reads Windows Firewall rules through its COM API (no admin needed) and works
  out what Windows would do with each port: block rules win, then allow rules, then the network's
  default.
- Permission is two allow rules, limited to Ventrail's exe, its two ports and `LocalSubnet`.
  - After Ventrail explains why, it starts **a copy of itself** with the normal UAC prompt, in
    *helper mode* (`--firewall-allow` / `--firewall-remove`). So the prompt names Ventrail, not
    cmd.exe.
  - The helper adds or removes the rules through the Windows Firewall API and exits without
    opening a window.
  - It only accepts its exact expected arguments, and always uses its own exe path, so it can't be
    used to open the firewall for another program.
  - The prompt says "Publisher: Unknown" unless the exe is code-signed.

### Discovery: LAN broadcast + Kademlia DHT
- **Broadcast** `VENTRAIL?` to 255.255.255.255 and to each network's own broadcast address
  (like libp2p's mDNS). This finds the first peers.
- **Kademlia** (`KademliaRoutingTable`):
  - 48-bit ids (`vt-` + 12 hex for peers, `rp-` + 12 hex for repositories) and XOR distance;
  - 48 k-buckets with K = 8, and iterative lookup with α = 3;
  - this finds peers that missed the broadcast.
- **Provider records** (`ProviderStore`, like IPFS content routing): a computer announces "I have
  repository *rp-…*". The key is a SHA-256 of the repository's **first commit**, so every copy of
  a repository has the same key and the key reveals nothing about its contents.
- Only addresses on this computer's own subnets are accepted. This matches the firewall rule and
  protects against peers listing internet addresses.
- A repository name received from a peer is reduced to one plain folder name
  (`OfferedRepository.SafeFolderName`), so a peer can never choose where a copy is written.
- One-line text messages (`DiscoveryMessage`): `VENTRAIL?` / `VENTRAIL!`, `VENTRAIL-FIND` /
  `VENTRAIL-PEERS`, `VENTRAIL-PROVIDE`, `VENTRAIL-GETPROV` / `VENTRAIL-PROVIDERS`.

### Transfers: block streaming + hash verification
```
receiver                                  sender (TCP 4001)
   ── connect, TLS handshake (both show their certificate) ──
                                        ◀─ VENTRAIL/2 <peer id>        (id must match discovery)
   PAIR / NONCE / REVEAL / CONFIRM         (once per pair of computers, see below)
   LIST                                 ◀─ REPOS n, then key head branch name
                                           (or ERROR NOT-PAIRED for a computer it hasn't paired with)
   MANIFEST <repo key>                  ◀─ WAIT (every 2 s while packing) ...
                                        ◀─ MANIFEST sha256 size 1048576 blocks head branch name
                                           + one SHA-256 per 1 MB block
   BLOCK <sha256> <i>   (for each block) ◀─ DATA i length + bytes
   BYE
```
1. The sender builds a **version package**: a Git pack and its index (`PackBuilder`) in one file,
   named by its SHA-256 and cached until the repository changes (`VersionPackage`).
2. The receiver checks **every block** against the manifest, **the whole package** at the end,
   and then **Git checks every version** while importing (objects are named by their own hash).
3. Finished blocks stay on disk (`%LocalAppData%\Ventrail\inbox`), so a cancelled or broken
   download resumes.
4. **Import never overwrites work** (`ImportVersionPackage`):
   - a clean fast-forward updates the files;
   - unsaved changes, or two different saved versions, keep the received version aside under
     `refs/remotes/<computer>/<branch>`.
5. Versions only move when the **receiving** user asks (pull, never push).

### Encryption and pairing (`Security/`, `NetworkNodeCoordinator.Pairing.cs`)
- **Every TCP connection is encrypted with TLS** (`SslStream`, mutual: both computers show a
  certificate). Nothing on port 4001 is sent in the clear, not even the hello line.
- **Each computer has its own certificate** (`NodeIdentity`): a self-signed RSA-2048 certificate
  made on first use and saved in `%LocalAppData%\Ventrail\node-identity.bin`, encrypted for the
  current Windows user with DPAPI. Its SHA-256 is the computer's **fingerprint**.
- **Self-signed means Windows can't vouch for it**, so trust comes from **pairing** instead of a
  certificate company. Two computers pair once; each then saves the other's fingerprint in
  `trusted-peers.json` (`TrustedPeerStore`).
- **The pairing code** (`PairingCode`): both screens show the same 6 digits, made from both
  certificates and a random number from each side. Someone in the middle would have two different
  TLS connections and so two different codes. The asking computer sends a hash of its random
  number first and reveals the number only after it has the other's, so the codes can't be forced
  to match by trying many numbers.
  ```
  receiver → PAIR <hash of its number> <peer id> <name>
  sender   → NONCE <its number>
  receiver → REVEAL <its number>            (must match the hash; both now show the code)
  sender   → WAIT ... PAIRED                (after its user clicks Allow)
  receiver → CONFIRM                        (after its user clicks Codes match)
  sender   → OK                             (both save the other's fingerprint)
  ```
- **After pairing**, `LIST`, `MANIFEST` and `BLOCK` are only answered for a trusted fingerprint,
  and a receiver only talks to a peer id that shows the fingerprint it saved. A different
  certificate under a known peer id is refused with a warning (`NotPairedException.IdentityChanged`).
- **Not covered:** UDP discovery messages (computer names, peer ids, repository keys) are still
  sent in the clear on the local network; they contain no file names or contents.

### Adaptive timeouts (`AdaptiveTimeout.cs`)
- **Per-peer round-trip time**, estimated like TCP (Jacobson/Karels, RFC 6298):
  - wait = SRTT + 4·RTTVAR, between 0.25 and 8 s, starting at 0.8 s;
  - the wait doubles after a miss (back-off).
- **Per-peer speed:** a smoothed bytes-per-second figure.
  - Each block may take 3 × its expected time plus the round-trip wait (2–120 s).
  - A timeout immediately lowers the speed estimate (multiplicative decrease).
- A peer leaves the routing table after **3 lookups in a row** without an answer.

## 5. Testing

Headless console test suites live in [tests/](../tests). Run them all with
`powershell -ExecutionPolicy Bypass -File tests\run-all.ps1`: 465 checks, from Week 7's discard
and diff up to Week 13's end-to-end runs, plus the redesign, notebook, pairing and regression
suites (the pairing suite also captures a download on the wire to prove nothing is readable; the
redesign
suite also checks that both colour themes define every colour the views use).
- The **end-to-end suite** drives two real nodes, each through its own real ViewModel and Git
  repository on loopback.
- It covers slow links, a frozen peer, a busy sender, peer health and switching sharing off.
- Network conditions are simulated with `NetworkNodeCoordinator.TestConditions`; it has no
  effect unless a test sets it.

## 6. Known limits / future work

- **Combining two different versions (merge)** isn't supported. Ventrail keeps both, safely.
- **Each transfer sends the whole history.** A smaller "only what's new" pack is possible, since
  Git can exclude what the receiver already has.
- **Discovery is local-network only, on purpose.** Sharing over the internet would need NAT
  traversal and a public DHT, and that would expose the computer.
- **Discovery messages (UDP) aren't encrypted.** Transfers are (TLS, after pairing), but the
  "who is here" messages show computer names and repository keys to the local network.
- **A 6-digit code** is the usual trade-off between safety and ease (Bluetooth uses the same):
  an attacker in the middle has a one-in-a-million chance per attempt, and every attempt shows
  a pairing request on screen.
- **Specialised file previews** (`ISpecializedFileHandler`) were an optional feature and weren't
  built.
