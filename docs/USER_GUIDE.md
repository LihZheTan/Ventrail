# Ventrail user guide

Ventrail keeps every version of your work, such as a thesis, design files or research data, so you
can always go back. It works **on your own computer**, needs **no account and no internet**, and
can share versions with other computers on the same network.

You don't need to know anything about Git. Ventrail uses it underneath.

---

## 1. Start

1. Unzip `Ventrail-1.0.0-win-x64.zip` anywhere (for example into *Documents*), or run the installer.
2. Double-click **Ventrail.exe**.
   - Windows may show *"Windows protected your PC"* the first time, because the app isn't from the
     Microsoft Store. Click **More info → Run anyway**.
3. To look around first with made-up files, use **Ventrail (demo data)** in the Start menu, or
   run `Ventrail.exe --demo`. Nothing on your PC is changed in demo mode.

![Welcome page](images/welcome.png)

### Finding your way around
Everything starts from the **sidebar** on the left:
- **Repository** shows the folder you're working on and its branch. Click it to switch to a
  recent folder, add a new one, or get one from another computer.
- **Home**, **Changes**, **History**, **Files** and **Network** take you to each page. The red
  number next to **Changes** is how many files you haven't saved yet (the window title shows it
  too); the badge next to **Network** shows how many computers were found.
- The **What next?** card on the Home page suggests the next step for the folder you have open:
  save your changes, save your first version, get a newer version from a paired computer, add
  files, or nothing at all when everything is saved.
- **Right-click** a file (on Changes, in a version on History, or on Files) for the things you can
  do with that file: open it, show it in File Explorer, tick or untick it, undo it, or see its
  history.
- At the bottom: **Settings**, **Light/Dark mode**, **Help** (this guide), **About** and **Exit**.

### The welcome tour
The first time Ventrail starts, it offers a one-minute tour: what Git is, and where Changes,
History, Files and Network are. Click **Show me around** to take it, or **Skip for now**. During the
tour, **Next** / **Back** (or the arrow keys) move between steps and **Skip tour** (or **Esc**) closes
it. You can take it again any time from **Settings → Start the tour**.

### Tips from the guide
After the tour, the guide pops up now and then with a short tip, the first time something
happens: your first saved version, your first restore, your first visit to History, Files or
Network, or the first time temporary files show up. Each tip shows only once. **Got it** closes it.
Turn tips off in **Settings → Tips from the guide**, or click **Show the tips again** to see them
all once more.

### Your progress
With a folder open, the Home page shows how its history is growing, with a word from the guide:
- a **level** that goes up as you save more versions, and a bar showing how far the next one is;
- your **streak** (days in a row with a saved version) and the days you saved this week;
- **badges**, such as *First step*, *Steady week* and *Storyteller*. Rest the mouse on a faded badge
  to see how to earn it.

When a save earns a badge, a new level or a longer streak, the guide pops up to cheer. Progress is
worked out from the folder's saved versions, including versions you received from other computers.
Turn it off in **Settings → Progress and badges**.

### Reminders and warnings
Ventrail speaks up when your work needs attention, and always says why:
- **Good moment to save?** The guide suggests saving when your changes have waited for an hour or
  more, or when you've changed a lot, and only once you stop for a few minutes. If Ventrail is behind
  another window, its taskbar button flashes. After a reminder she stays quiet for at least an hour.
- **A change that may be a mistake** is pointed out at the top of **Changes** and on Home: a file that
  is suddenly empty, a document that lost more than half of its contents, or five or more deleted
  files. **See what changed** shows the comparison, **Bring them back** restores deleted files, and
  **That's fine** closes the note if you meant it. You can always save, whatever the note says.

Turn both off in **Settings → Reminders and warnings**.

### Settings
**Settings** (bottom of the sidebar, or **Ctrl+,**) lets you choose how Ventrail behaves. Every
change is saved straight away, on this computer only.

| Setting | What it does |
|---|---|
| **Theme** | Match Windows, Light or Dark |
| **Show descriptions on hover** | The short notes that appear when the mouse rests on a button or file |
| **Tips from the guide** | One-time tips the first time you save, restore, or open a page |
| **Progress and badges** | The progress card on Home and the guide's cheers |
| **Reminders and warnings** | The guide's reminders to save, and notes about changes that may be mistakes |
| **Open my last repository at startup** | Skip the Home page and carry on where you left off |
| **Ask before deleting** | On the Files page, explain a delete and wait for a yes. Ventrail still asks for items that were never saved or have unsaved changes |
| **Notifications stay for** | How long messages stay in the corner: 3, 4 or 8 seconds |

**Reset to defaults** puts every setting back; your repositories and versions are not touched.

Each page has a header with its own buttons. For example, Changes has **Scan for changes** (look
for changed files again) and **Show in Explorer**.

The Changes list **updates by itself**: when you save, add or delete a file in the folder (in Word,
File Explorer or any other program), it appears within about a second. Under the page title, a
**green dot** with *Watching for changes* means this is on; the dot turns **blue** with *Checking for
changes...* while Ventrail looks at what changed. **Scan for changes** (F5) is still there if you
want to check yourself.

### Light or dark
Click **Light mode** / **Dark mode** at the bottom of the sidebar. Right-click it for **Match
Windows**, which follows your Windows setting. Ventrail remembers your choice.

## 2. Track a folder

- **Create a new repository** or **Add an existing repository** (on the Home page, or click the
  **Repository** card in the sidebar): pick the folder that holds your work. Ventrail starts
  keeping its history, and your files stay exactly where they are.
- Your recent folders are listed on the Home page and under the sidebar's **Repository** card.
- Ventrail refuses whole drives or system folders (like `C:\` or `Windows`), so you never track
  far more than you meant to.

## 3. Save a version

![Changes](images/staging.png)

1. The **Changes** tab lists every file that changed since the last version. The small square at
   the end of each row shows how it changed:
   - **+** added (new), **•** modified (changed), **−** deleted;
   - a **Heavy** badge marks a file that will make your history grow a lot (see 4).
2. Click a file to see **exactly which lines changed** on the right. **Expand** shows the
   comparison full-size; you can also double-click the file.
   - **Jupyter notebooks** (`.ipynb`) are compared **cell by cell**: you see *"Cell 3 · Code ·
     changed"* with the lines you edited, and new or removed cells.
   - Results and charts inside the notebook aren't shown. If you only ran the notebook again,
     Ventrail says that only the results changed.
   - **Pictures** (PNG, JPG, GIF, BMP, TIFF, WebP, icons) are shown **side by side**: the saved
     picture on the left and the new one on the right.
   - **Word documents** (`.docx`) are compared **paragraph by paragraph**, by their text. Changes
     to formatting, pictures or layout aren't shown; if only those changed, Ventrail says so.
   - **Excel workbooks** (`.xlsx`) and **CSV files** are compared **cell by cell**: *"C3 (Score): 70"*
     becomes *"C3 (Score): 75"*. A new row, column or sheet shows as one, not as everything after it
     changing. Formatting and charts aren't compared.
   - **PowerPoint presentations** (`.pptx`) are compared **slide by slide**: their text and speaker notes.
   - **PDFs** are compared **sentence by sentence**, by their text. Scanned pages have no text to
     compare, and Ventrail says so.
3. **Tick** the files you want in this version, or click **Tick all**.
4. At the bottom, write a short **Summary** (for example *"Finished chapter 3"*) and, if you like,
   a longer **Description**. Then click **Save version** (or press **Ctrl+Enter**).

The button above the comparison takes a file back to the last saved version. Its name says what
that means for the selected file:

| The file is... | Button | What happens |
|---|---|---|
| Changed | **Undo changes** | Your unsaved edits are thrown away. |
| Deleted | **Restore file** | The file comes back as it was in the last saved version. |
| New (never saved) | **Remove** | The file is removed from the folder. |
| Renamed | **Undo rename** | The file goes back to its old name. |

Ventrail always asks first, and any current copy goes to the **Recycle Bin**, so you can still get
it back.

### Temporary files
Some programs leave files behind that you never need to save: Word's `~$` lock files while a
document is open, Windows' `Thumbs.db` and `desktop.ini`, macOS' `.DS_Store`, Python's
`__pycache__` and Jupyter's checkpoints, `.tmp` files. When they show up in **Changes**, a note
at the top of the list offers **Ignore them**. Ventrail then writes their names into the folder's
`.gitignore` file so they stop showing up, now and later. The files themselves are not deleted.
**Not now** hides the note until you open the folder again. You can also right-click one of them
and choose **Ignore files like this**.

New folders already start with a `.gitignore` that skips most of these files.

## 4. The AI storage advisor

Ventrail includes a small AI model that runs entirely on your computer and never uploads anything.
- It marks **heavy** files: files whose every saved version adds a lot to your history (big
  images, videos, scans, archives).
- It explains each file's verdict above the comparison when you select the file.
- It suggests a **version message** for you, above the Summary box.
  - For an edited document, the message says **what you changed**, such as *"Update report.docx: edit
    3.2 Data collection"*. This works for Word and Markdown headings, slides, PDF pages, spreadsheet
    cells and notebook cells.
  - With several files, the message covers them all, and **Use suggestion** puts what changed in each
    one in the Description, unless you've already written there.
  - Click **Use suggestion** to use it, or **Write my own**.
  - **Why?** shows the storage advice behind the suggestion.
- For very large files it may suggest **leaving them out** of a version. Accepting unticks them;
  nothing is deleted.

## 5. Go back in time

![History](images/history.png)

- The **History** tab shows every saved version, newest first.
- Click a version to see its description (if one was written) and which files it contains.
- Select a file and click **Restore selected file** to bring that old copy back. History is
  never deleted: the restored file simply shows up as a new change that you can save.
- If that file has edits you **haven't saved yet**, Ventrail asks first:
  - **Save first, then restore** saves your current edits of that file as a version (only that
    file), then restores the old copy. You can always come back to your edits.
  - **Restore without saving** replaces your edits with the old copy.
  - **Cancel** changes nothing.
- To see only the versions that changed one file, right-click it and choose **See this file's
  history** (on Files: **See its history**, which also works for a folder). A bar at the top of
  History shows which file; **Show all** brings every version back.

## 6. Share with other computers (peer-to-peer)

Ventrail can send versions **directly** between computers on the **same network**, for example
home Wi-Fi or a phone hotspot. Nothing goes through the internet or the cloud.

### Allow sharing (once per computer)
1. Click **Network** in the sidebar (or press **Ctrl+3**).
2. Tick **Enable P2P Sharing**, or click **Share via P2P**.
3. Ventrail explains what it needs. Click **Allow**, then **Yes** on the Windows prompt.
   - This adds two Windows Firewall rules: only for Ventrail, only for its two ports, and only
     for devices on your local network.
   - You can undo it at any time with **Remove firewall permission**.

![Permission](images/permission.png)

> **Tip:** if the page says your network is **Public**, Windows treats it like café Wi-Fi.
> On a network you trust, set it to **Private** in *Windows Settings → Network & internet*.

### Send a repository
- With your folder open, click **Share via P2P**. Ventrail tells computers nearby that you have it.

### Pair with the other computer (once)
Before two computers can share, they **pair**. You only do this once for each computer.
1. In **Discovered Peers**, click **Pair** next to the other computer.
2. Both screens now show a **6-digit code**.
3. Check that the two codes are **the same**:
   - on your computer, click **Codes match**;
   - on the other computer, click **Allow**.
4. Done. The computers now recognise each other, and **every transfer between them is
   encrypted**, so nobody else on the network can read your files.

> **If the codes are different, click Cancel.** Another device may be pretending to be that
> computer. If Ventrail says a computer's *"security certificate changed"*, only pair again if you
> know Ventrail was reinstalled there.

### Get a copy or the latest version

![Peer-to-peer](images/network.png)

- **Discovered Peers** lists every computer running Ventrail with sharing on. Computers you have
  paired with also show the repositories they share.
- **Download a copy** creates a new folder with the whole history and opens it.
  - You don't need a folder open first: use *"Get a repository from another computer"* on the
    Welcome page.
- **Get latest** updates the repository you already have to the other computer's newest version.
- Every 1 MB piece (block) is checked by its fingerprint (hash) as it arrives, so damaged data is
  never used. If you **Cancel**, or the connection drops, trying again continues where it stopped.

**Your work is never overwritten.**
- If you have unsaved changes, the new version is kept aside until you save or discard them.
- If you and the other person both saved different versions, theirs is kept separately and
  yours stays as it is.

### A computer doesn't show up?
- Check that Ventrail is open on both computers with sharing on, and that both are on the same
  network.
- Type the other computer's IP address or name into **Add** at the bottom of the peer list.
  Its name and IP address are shown at the bottom of its own Peer-to-Peer page
  (*"This computer: LAB-PC-02 (192.168.1.24)"*).
- Campus and café Wi-Fi often block devices from seeing each other. Use home Wi-Fi or a phone
  hotspot instead.

## 7. Keyboard shortcuts

| Keys | Does |
|---|---|
| **Ctrl+N** / **Ctrl+O** | Create a new repository / add an existing one |
| **Ctrl+1** / **Ctrl+2** / **Ctrl+3** / **Ctrl+4** | Changes / History / Peer-to-peer / Files |
| **Ctrl+,** | Settings |
| **F5** | Scan for changes |
| **Ctrl+Enter** | Save version (in the Summary or Description box) |
| **Ctrl+Shift+F** | Show the repository in File Explorer |
| **F1** | Open this user guide |
| **Esc** | Close a dialog |

## 8. Good to know

- Ventrail's settings live in `%LocalAppData%\Ventrail`: your computer's peer id, its security
  certificate (encrypted for your Windows account), the computers you paired with, recent folders,
  and versions waiting to be sent or received.
- Your history is stored in a hidden `.git` folder inside your project. **Don't delete it**, or
  your saved versions are gone. The folder also works with any normal Git tool.
- A folder inside your project that has **its own Git history** (for example a project downloaded
  from GitHub) is left out: Ventrail doesn't list or save its files.
- To uninstall, remove the program (or delete the unzipped folder). Your projects and their
  history are never touched.
