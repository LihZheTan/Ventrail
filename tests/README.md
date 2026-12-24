# Ventrail tests

Each folder is a small console app that drives the real Ventrail code and prints one line per
check (`PASS` / `FAIL`) and a final `N passed, M failed.` line. They are grouped by the
development week that introduced the feature.

| Suite | Checks | What it covers |
|---|---|---|
| Week07 | 24 | Discard changes (Recycle Bin safety copy), line-by-line diff |
| Week08 | 22 | ML.NET heavy/light classifier: model loading, verdicts, speed, ViewModel badges |
| Week09 | 39 | AI suggestions: commit message, storage advice, leave-out, Accept / Edit Manually |
| Week10 | 60 | Firewall audit rules, the allow rules and the elevated helper mode, listening on TCP/UDP, permission flow (Fig 3.5); nothing on TCP is sent unencrypted |
| Week11 | 70 | Kademlia routing table, messages, discovery and DHT on 3 real nodes, provider records |
| Week12 | 51 | Version packages, block streaming, SHA-256 checks, resume/cancel, safe import, unpaired computers refused |
| Week13 | 45 | Adaptive timeouts + **end-to-end**: two real nodes through the real ViewModel, slow/frozen/busy peers, pairing through the real ViewModel |
| Redesign | 22 | Light/dark themes are complete, summary + description commits, inline diff, navigation and theme commands |
| Notebook | 40 | Jupyter notebooks (`.ipynb`): reading cells, tracking, cell-by-cell diff without outputs, restore |
| Pairing | 54 | Encryption (TLS) and pairing: certificates, trusted computers, the 6-digit code, decline/cancel on either side, forgotten or changed computers, a wire capture with nothing readable, the pairing dialogs |
| History | 25 | History page: what each saved version changed in a file, line by line (new, edited, deleted, renamed, binary, notebook files), and picking versions and files in the real ViewModel |
| Files | 89 | Files page: new folder, rename, move, delete (to the Recycle Bin), names Windows refuses, staying inside the repository and out of `.git`, files open elsewhere, and the context shown for each item; the Undo changes / Restore file / Remove button |
| Tour | 52 | Welcome tour (offered on first start, Skip / Esc, Next / Back / Done, restarted from Settings) and the Settings page (saved straight away, Reset, reopen last repository, notification time, "Ask before deleting") |
| Context | 77 | Context-aware help: the "What next?" card, unsaved count and window title, temporary files and `.gitignore`, the guide's one-time tips, one file's history, saving unsaved edits before a restore, picture and Word comparisons, right-click menus |
| Documents | 50 | Excel, CSV, PowerPoint and PDF comparisons: reading the files, changed cells, added rows, columns, sheets and slides, moved formulas, speaker notes, damaged files, both pages in a real repository |
| Progress | 41 | The progress card and the guide's cheers: levels, streaks, this week, badges, when the guide stays quiet, and turning it off in Settings |
| Insights | 62 | Help that knows what changed: suggested messages that name the edited section, when to remind about saving and when to stay quiet, warnings about emptied, shortened or deleted files, and turning them off in Settings |
| Regression | 38 | Bugs found in the bug check: names with `[ ]`, names sent by peers, nested Git folders, quick ticks, read-only files |

## Run

```
powershell -ExecutionPolicy Bypass -File tests\run-all.ps1              # everything (~3 min)
powershell -ExecutionPolicy Bypass -File tests\run-all.ps1 -Only 12,13  # some weeks
powershell -ExecutionPolicy Bypass -File tests\run-all.ps1 -Benchmark   # + classifier speed timings
```

Or run one suite on its own: `dotnet run --project tests\Ventrail.Tests.Week13`.

## Good to know

- **No admin rights and no firewall changes.** Network tests only use loopback (127.0.0.1) on
  ports 45100–48199, and the real Windows admin prompt is never triggered (the end-to-end suite
  replaces only the firewall check).
- **Temporary files** go to `%TEMP%` and are removed at the end.
- **Week07** tests "Discard" and **Files** tests "Delete", which by design move a few tiny test files to the **Recycle Bin**.
- **Timing checks:** some network checks measure time, for example "a frozen peer is noticed
  within 15 s". On a heavily loaded PC they can occasionally fail; run them again.
