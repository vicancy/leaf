# Leaf · Windows PDF Library

Current version: 0.3.9. WinUI 3 hosts the shared desktop and extension interface through WebView2. PDFium handles desktop rendering and annotations, and SQLite stores the library. GitHub Release / npm installation is supported alongside the local `dotnet tool` package. Existing library paths and original PDF locations stay unchanged.

New libraries enable shared Notes by default. The desktop app and registered extensions connect to the same local service to share bookmarks, tags, shelves, reading positions, and annotations. Annotations are saved to the library and written back to PDFs automatically. Existing libraries retain their previous mode until explicitly upgraded using the steps below. Standalone browser libraries remain available. WebView2 uses the Windows Evergreen Runtime.

## Get started

The recommended [GitHub / npm installation](../README.md#install-the-desktop-app-and-extension) does not require the .NET SDK. The following alternative uses the local .NET tool package and requires Windows 10/11 x64 and the .NET 10 SDK. Packages are currently supplied through a local NuGet source, not NuGet.org. From the repository root, run:

```powershell
dotnet tool install --global Leaf.Reader --version 0.3.9 --configfile ./release/tools/NuGet.Config
leaf
```

The configuration in `release/tools` uses only the packages in that directory. To install on another computer, share the entire directory and run the command there with `--configfile ./NuGet.Config`.

1. Run `leaf` to open the desktop window. If the command is not found after the first installation, reopen the terminal. You can also enter `leaf` in the Windows Run dialog. The tool manager handles the installation folder and dependencies; no MSI or manual DLL organization is needed. It does not add a Start menu shortcut or change the default PDF app.
2. Search file names, paths, or tags in **All documents**, then click a title to read. **Open PDF** selects a file, and the command line also accepts a PDF path.
3. Configure included and excluded folders in Settings. **Enable fast indexing** requests Windows permission; **Refresh index** refreshes the index manually. Without permission, existing library entries and directly opened PDFs remain available. Leaf does not fall back to directory scanning.
4. Add or remove tags below a title, assign books to one or more virtual shelves, and combine shelf, tag, and reading-state filters. Original files stay in place.
5. Reading controls share one row, with the outline and search under **More**. Shared Notes save automatically: **Saving…** means the change is being stored in Leaf, **Saving PDF…** means it is being written to the file, and **Saved** confirms that the current content is in the PDF. **Saved in Leaf** means some content remains only in the library; inspect the reason or use **Save copy**. Legacy mode retains explicit saving to the original file.
6. **Find duplicates** compares actual PDF content and proposes preferred locations and shorter file names in bulk. Adjust folder and naming rules together, or rename individual files and keep additional copies. Individual choices are preserved when bulk rules change. Copies containing notes, bookmarks, drafts, or reading data are retained; groups with reading data in multiple copies remain for review. Review all keep, rename, and recycle paths before choosing **Move to Recycle Bin**. Existing files are never overwritten. Cloud placeholders and linked files are skipped. Deleting a file from a synchronized folder also affects other devices; reading data is not merged into another copy.
7. In **Folders**, use a folder's context menu or “…” menu to choose **Ignore folder**. A book's menu offers **Ignore PDF**. Restore folders or individual books under **Ignored**; files, tags, and reading positions remain intact. Ignoring a folder applies to PDFs currently in the library under that folder and its descendants. Later additions still appear as **New**. The folder tree shows shared ancestors, branches, and folders containing PDFs, collapsing uninterrupted intermediate paths.
8. With fast indexing enabled, Leaf checks for new PDFs approximately every three seconds while running. The initial index and existing library entries are not marked New. Later additions are marked New until opened, or until **Mark all as seen** is selected on the New page. This does not mark documents as read.

Since 0.2.0, discovery uses MFT / USN metadata instead of directory scanning, Windows Search sweeps, or folder watchers. The reader runs with normal permissions. A separate indexing process reads filesystem metadata, exits with the reader, and neither installs a permanent service nor creates or modifies the USN journal. Each app session requires a Windows permission prompt; without permission, existing entries and directly opened PDFs still work.

Index metadata is stored in the library's `index` directory. When the USN journal remains continuous, Leaf reads only new records; if it resets or older records are overwritten, Leaf rereads the MFT. Non-NTFS disks and unavailable journals produce an explicit error, with no directory-scan fallback. Newly discovered files initially show “—” for their size until opened. Indexing does not download PDF contents. Changing the discovery scope does not remove previously indexed books.

## Desktop features

The desktop app and extension share the reading and library interface. Fast indexing and duplicate cleanup are provided by the Windows host and appear only in the desktop app. The extension has its own automatic PDF opening settings. The former WinUI library and reading pages have been removed; the WinUI window host and PDFium remain.

| Shortcut | Action |
|---|---|
| Ctrl+O | Open a PDF |
| Ctrl+K | Return to the library and focus search |
| Ctrl+B | Toggle the library sidebar |
| H / U / P / N | Highlight / underline / pen / note |
| V / Esc | Select text |
| Ctrl+C | Copy selected text |
| Ctrl+S / Ctrl+Shift+S | Save / save a copy (shared Notes save automatically) |
| Ctrl+Z / Ctrl+Shift+Z | Undo / redo |
| Ctrl+F | Search PDF text |

## Continue reading on BOOX

Place PDFs in a synchronized folder you already use, such as OneDrive. Save annotations on the computer and wait for synchronization to finish before opening the latest PDF in NeoReader. Before returning to the computer, ensure BOOX has saved and synchronized its embedded PDF annotations. Use NeoReader's embed-annotations or annotated-export option if needed.

Leaf writes standard PDF Highlight, Underline, Ink, and Text annotations. It does not connect to a BOOX account or synchronize NeoReader's private notes, library, or reading positions. PDFium and independent PDF parsers have been used to check saved annotations, but a physical BOOX device has not been verified. Avoid editing the same file on both devices at once; Leaf does not merge synchronization conflict copies.

## Current limits and data location

- Scanned PDFs support reading, pen annotations, and notes. Text highlighting requires a text layer; OCR is not included.
- Encrypted PDFs and digitally signed documents are opened read-only.
- The library, tags, shelves, and reading positions are stored in `%LocalAppData%\Leaf\Native`. PDF annotations are stored in the PDF itself. Close the app before backing up the entire library directory.
- Updating or uninstalling the tool preserves PDFs and library data. The current app is unsigned.
- There is no cloud service or permanent Windows service. After the window closes, the local background process finishes accepted work and exits after 30 seconds of inactivity. OneDrive handles its own downloads and synchronization.

## Update and uninstall

For npm installations, follow the [main instructions](../README.md#update-and-uninstall), then click Reload in the browser's extensions page. The commands below apply only to .NET tool installations. Close Leaf and update the local package directory before running:

```powershell
dotnet tool update --global Leaf.Reader --configfile ./release/tools/NuGet.Config
leaf --version
dotnet tool uninstall --global Leaf.Reader
```

Library maintenance commands have been available since 0.3.4. Replace `<directory>` with the library you intend to manage:

```powershell
leaf --library status --data-dir <directory>
leaf --library pause --data-dir <directory>
leaf --library resume --data-dir <directory>
leaf --library stop --data-dir <directory>
leaf --library backup --data-dir <directory>
```

Pausing preserves viewing and export access. Stopping waits for accepted work to finish. To restore, close the library and use `leaf --library restore --data-dir <directory> --restore <backup.db>`. Leaf first preserves a new backup of the current data. An older snapshot does not contain later edits; restoration is not a lossless rollback of an update.

### Shared Notes (0.3.7)

Enabled by default for new libraries. For an existing library, close all clients normally, then run `leaf --library upgrade-notes --data-dir <directory>` to back up, migrate to shared Notes, and enable automatic PDF writeback. For a staged upgrade, run `prepare-notes`, inspect `notes-migration.json` in the library directory, then run `activate-notes` and `enable-writeback`. Migrating older drafts does not trigger a rewrite of every PDF. Drafts whose positions cannot be verified remain available for review and export in Settings. Keep the original data; do not overwrite later accepted edits with an older backup.

In the extension's Settings, choose **Shared library** to connect to the registered local service. Older browser data is linked by verified PDF content and imported after a preview. Development IDs have been verified with Edge and Chrome for Testing. Developer-extension restrictions in installed Chrome and unconfigured store IDs are outside the verified distribution channels for this version.

Conflicting edits to a note preserve the current input so it can be retried or discarded. If an external app changes the PDF, older positions are marked **Needs review** until checked against the current pages; unverified annotations are not applied to the new pages. If the file is in use, read-only, hard-linked, or externally modified, library content remains available and can be exported with **Export copy**. **Retry PDF save** rechecks the original target and cannot overwrite an external version.

When replacing an original PDF on Windows, Leaf retains the verified source before publishing the result without overwriting an existing target. The original path may be briefly absent between those steps. The background process recovers interrupted work from persistent jobs. Files created by another process during that interval are not overwritten. Cross-filesystem transactions and uninterrupted atomic path availability are not guaranteed.

### Shared library (0.3.6 transitional mode)

Complete the Bookmarks transition below, close every client using that test library normally, then run:

```powershell
leaf --library prepare-library --data-dir <directory>
leaf --library activate-library --data-dir <directory>
```

Review `library-migration.json` before activating. Schema 7 uses `library-unified.db`, preserving document and bookmark IDs while separating metadata, file locations, tag and shelf membership, and reading positions. The app and registered development extensions share these entities. Foreground reading leases prevent background clients from overwriting reading progress. Tag names follow fixed Unicode 15.1 rules. **Library imports** in Settings shows migration conflicts and retains the original text. Browser imports require an explicit match to the same PDF content and a metadata preview; existing shared reading progress is preserved.

In this transitional mode, Notes and saving to original PDFs remain limited to one legacy app writer. The desktop app still manages file indexing and new PDF additions. Browser-local capture and tab features remain in standalone mode; a URL is not automatically treated as a shared document identity. Everyday libraries do not switch automatically. Maintenance commands apply to the current schema; `status` also inspects the frozen legacy branch, and restore validates the library ID and schema. In addition to SQLite backups, preserve source PDFs and `shared-content`. Automatic Notes storage and PDF writeback require the later shared Notes mode described above.

### Shared Bookmarks (0.3.5 onward, isolated libraries)

Close the app using the target library normally, then run `leaf --library prepare-bookmarks --data-dir <directory>`. This creates a consistent backup and a working copy of the new database while keeping the old library valid. Inspect `bookmark-migration.json`, then run `leaf --library activate-bookmarks --data-dir <directory>`. Activation rechecks the source database and PDF digests before switching the manifest to `library-shared.db`. This transition was verified only with isolated libraries; updating the app does not automatically migrate an everyday library.

The app and registered extensions can edit individual shared bookmarks. Tags, shelves, reading positions, and PDF annotations are still managed by the app in this mode. Explicitly connect the extension to the desktop library in Settings, choose the matching PDF under Shared library, then preview and import older browser bookmarks. Original import data is preserved. Conflicts on the same page can be compared before choosing a result; entries without a source or reliable anchor remain marked for review. Migrated browser bookmarks stop writing to the legacy store.

This profile supports PDFs up to 192 MiB, a total of 512 MiB of fixed content snapshots, and individual browser bookmark sources up to 4 MiB. Exceeding a limit produces an explanation and preserves the original data. `status` reports changes in the old source branch without merging them automatically. SQLite backups do not include PDF snapshots in `shared-content`; full recovery also requires that directory and the isolated PDFs. Restores must match the current schema. Restoring the pre-transition database cannot preserve later writes.

Uninstalling removes only the program. Settings, tags, shelves, and reading progress remain in `%LocalAppData%\Leaf\Native`, outside the tool installation directory. Reinstalling lets you continue using that data.

## Run from source

Requires Windows, the .NET 10 SDK, and Windows SDK 10.0.26100 or newer.

Start development mode from the repository root without packaging or installing:

```powershell
npm run dev:native
```

Development mode reads `src` directly. CSS updates immediately; JavaScript and HTML changes refresh the interface after saving annotation drafts, then restore the document, page, and library filters. An open editing dialog delays the refresh until it closes. In manual-save modes, local drafts still require Save before they are written to the PDF.

For C# changes, use `npm run dev:native:watch` to rebuild and restart with `dotnet watch`; frontend changes still refresh directly. The development app uses the installed app's `%LocalAppData%\Leaf\Native` library by default, sharing the index, tags, reading positions, and annotation drafts. Only one instance can own a library at a time. For isolated tests, use `npm run dev:native -- --data-dir <directory>`. The first launch builds the app; subsequent interface changes do not require a rebuild. Installed updates require a new tool package with an incremented version.

```powershell
dotnet run --project native/Leaf.App/Leaf.App.csproj
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj
```

Tests use synthetic PDFs supplied with the source and do not scan personal files. Run only the relevant feature groups for everyday changes; these checks do not need an app window:

```powershell
npx playwright test --config=playwright.library.config.mjs review-regressions.spec.mjs

dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature chinese
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature library
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature review-regressions
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature ntfs
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature cleanup
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature cleanup-folders
```

Design references include the keyboard reading flow of [Readwise Reader](https://readwise.io/read), the reading experience of [PDF Expert](https://pdfexpert.com/features/pdf-reader-mac), and the pinned annotation tools and optional sidebar in [Zotero](https://www.zotero.org/support/pdf_reader).

Package with `dotnet pack`. Packaging also requires the x64 CRT DLLs from the Visual Studio C++ tools. Alternatively, pass `-p:CrtDirectory=<path>` for a redistributable CRT directory:

```powershell
dotnet pack native/Leaf.Tool/Leaf.Tool.csproj -c Release
```

This creates `release/tools/Leaf.Reader.<version>.nupkg`, a SHA-256 checksum file, and the local installation-source configuration. Packaging builds and publishes the self-contained GUI, including PDFium, SQLite, WinUI, the runtime, and third-party licenses; a separate `dotnet build` is unnecessary. `native/Leaf.Tool` is the .NET 10 command entry point, and `leaf` launches the bundled `Leaf.exe`. An existing package with the same version is not overwritten.

Update the source version declarations together before packaging a later version. Use `-o <path>` to choose the package output directory. Local packaging does not create an MSI, require WiX, or upload packages. GitHub Release CI packages and uploads the desktop and extension downloads.

This directory contains the current native application, which shares its reading interface with the browser extension at the repository root.
