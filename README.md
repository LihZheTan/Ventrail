<p align="center"><img src="Ventrail/Assets/Ventrail.png" alt="Ventrail logo: two white rings on a red circle" width="96"></p>

<h1 align="center">Ventrail</h1>

<p align="center"><b>Your easy gateway to Git</b></p>

Save, compare and restore versions of your files, no Git knowledge needed. Keep every version of
your thesis, designs or research data, get offline AI advice on what to save, and share versions
directly with computers on the same network. No account, no cloud, no command line.

*Capstone Project 2, Sunway University, by Tan Lih Zhe.*
Windows desktop app: C# · .NET 8 · WPF (MVVM) · LibGit2Sharp · ML.NET · TCP/UDP sockets with a
Kademlia DHT.

| Dark | Light |
|---|---|
| ![Ventrail, dark theme](docs/images/staging.png) | ![Ventrail, light theme](docs/images/staging-light.png) |

## Features

- **Launcher-style layout.** A dark navigation sidebar holds:
  - the Ventrail logo, the current repository and branch;
  - *Home*, *Changes*, *History* and *Network*, with counts for changed files and peers found.

  Each page has a bold header with its own actions, and the Changes page shows the diff of the
  selected file beside the list.
  - **Light and dark themes**, or follow Windows. Uses Segoe UI Variable, with Cascadia Mono for code.

- **Save versions without Git knowledge.** Pick a folder, tick the changed files and describe
  the change.
  - Restore any old file at any time, without history ever being rewritten.
  - Discard changes, with a safety copy kept in the Recycle Bin.
  - Line-by-line diff view.
  - **Jupyter notebooks** (`.ipynb`) are compared cell by cell: only the code and text you
    changed, without the results and embedded charts.
  - **Word, Excel, PowerPoint, CSV and PDF files** are compared by their contents: paragraphs,
    cells, slides or sentences. Pictures are shown side by side.
- **Offline AI storage advisor.** An ML.NET model (99.9 % accuracy on held-out data) flags
  *heavy* files that would bloat the history.
  - It writes the commit message for you and suggests leaving out huge files.
  - It runs entirely on the PC.
- **Help that fits your work.**
  - Suggested messages name what you edited, such as *"Update report.docx: edit 3.2 Data collection"*.
  - Reminds you to save when work has waited a while, and points out changes that may be mistakes,
    such as a document that lost most of its text.
  - Levels, streaks and badges on the Home page reward saving often.
- **Peer-to-peer sharing on the local network.**
  - Finds other computers by LAN broadcast plus a Kademlia DHT.
  - Downloads a copy, or gets the latest version, in 1 MB blocks, each checked by SHA-256.
  - Resumes after interruptions, and never overwrites your work.
- **Encrypted, paired transfers.**
  - Every connection is encrypted with TLS; each computer has its own certificate.
  - Two computers pair once by comparing a 6-digit code on both screens. Only paired computers
    can see or download what you share.
- **Safe networking.**
  - A read-only firewall audit, then one clearly explained Windows prompt.
  - Rules are limited to Ventrail, its two ports and the local network.
  - Waiting times adapt to each peer's measured round-trip time and speed.

| History | Peer-to-peer |
|---|---|
| ![History](docs/images/history.png) | ![Peer-to-peer](docs/images/network.png) |

## Try it

**Users:** download and run `Ventrail-1.0.0-Setup.exe`, or for the portable version unzip
`Ventrail-1.0.0-win-x64.zip` anywhere and run `Ventrail.exe`. .NET does not
need to be installed. See the **[user guide](docs/USER_GUIDE.md)**.

**Developers** (Windows, the .NET 8 SDK or newer, and an up-to-date Visual Studio 2022, which
opens the `Ventrail.slnx` solution):

```
git clone https://github.com/LihZheTan/Ventrail.git
cd Ventrail
dotnet run --project Ventrail -- --demo
```

`--demo` shows made-up data and never touches real files, the firewall or the network. In Visual
Studio, choose the **Ventrail (Demo data)** launch profile in the ▼ next to the green ▶ button.

## Tests

```
powershell -ExecutionPolicy Bypass -File tests\run-all.ps1
```

This runs all the test suites, up to an end-to-end run of two real nodes on slow, frozen and
busy networks. See [tests/README.md](tests/README.md).

## Build a release

```
powershell -ExecutionPolicy Bypass -File build\package.ps1
```

This runs the tests, publishes a self-contained build and zips it into `artifacts\`. If
[Inno Setup 6](https://jrsoftware.org/isinfo.php) is installed, it also builds `Ventrail-1.0.0-Setup.exe`
from [installer/Ventrail.iss](installer/Ventrail.iss).

## Repository layout

| Path | Contents |
|---|---|
| `Ventrail/` | The app: `Views/` (XAML), `ViewModels/`, `Services/` (Git, AI, network), `Models/` |
| `Ventrail.ModelTrainer/` | Offline trainer for the ML.NET classifier, with its dataset and metrics report |
| `tests/` | Headless test suites and `run-all.ps1` |
| `build/`, `installer/` | Release packaging |
| `docs/` | [User guide](docs/USER_GUIDE.md), [architecture](docs/ARCHITECTURE.md), screenshots |
| `DEVLOG.md` | Week-by-week development log: what was built, tested, decided and found |

## Licence and credits

Built on [LibGit2Sharp](https://github.com/libgit2/libgit2sharp) (MIT),
[ML.NET](https://github.com/dotnet/machinelearning) (MIT),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT) and
[PdfPig](https://github.com/UglyToad/PdfPig) (Apache-2.0).
Academic project. All rights reserved by the author unless stated otherwise.
