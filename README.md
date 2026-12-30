# Leaf · PDF Reader

A local PDF library and reader for Windows, with an Edge / Chrome extension. Organize documents with tags, virtual shelves, and combined filters without moving the original files. The desktop app uses C# / WinUI, PDFium, and SQLite; the extension uses PDF.js. Both share the reading interface.

New desktop libraries share bookmarks, metadata, reading positions, and notes, with annotations saved to the library and written back to PDFs automatically. Connect the extension to the registered desktop service to use the same library, or keep using its standalone browser library. Leaf opens current-format libraries only. See the [desktop guide](native/README.md) for installation, connection, and recovery details.

Read and annotate locally without an account. Leaf supports continuous highlighting, underlining, mouse or pen drawing, text notes, undo and redo, and standard PDF annotation export. Manually opening a file requires no website permissions; automatic opening is an optional permission.

## Install the desktop app and extension

On Windows 10/11 x64, install Node.js 22.13 or newer and Git, then run:

```powershell
npm install -g --install-links github:vicancy/leaf
leaf
leaf extension
```

The installer downloads and verifies the desktop app and extension from the matching GitHub Release. The desktop app includes the .NET runtime, so no .NET SDK is required. It uses the Windows WebView2 Evergreen Runtime. Wait for the release packaging workflow to finish before installing a newly published version.

`leaf extension` shows the full paths and installation steps for your machine:

1. Open `edge://extensions` or `chrome://extensions` and enable **Developer mode**.
2. Choose **Load unpacked** and select `%LocalAppData%\Leaf\BrowserExtension`. The installer has already extracted the files; select the folder, not the ZIP.
3. Click the Leaf extension icon to open its library. To share the desktop library, open the desktop app once, run `leaf extension connect`, then choose **Connect to desktop library** in the extension's Settings and allow the connection.

The ZIP is saved to `%LocalAppData%\Leaf\Leaf-extension.zip`, and the instructions are saved to `%LocalAppData%\Leaf\EXTENSION.txt`. The extension is distributed through GitHub rather than browser stores. Managed browsers may restrict developer extensions.

Without Node.js, download `Leaf-win-x64.zip` from [GitHub Releases](https://github.com/vicancy/leaf/releases), extract the entire folder, and run `Leaf.exe`. For the extension, download `Leaf-extension.zip`, extract it to a permanent folder, and load it using the steps above.

## Update and uninstall

Save your reading and annotation work, close Leaf and its extension tabs, then rerun the installation command:

```powershell
npm install -g --install-links github:vicancy/leaf
leaf --version
```

The extension folder and ID stay the same. Click **Reload** on Leaf in the browser's extensions page, then reopen the reader. Do not remove and reinstall the extension, as that can delete its standalone browser library data. If you download the ZIP manually, update the files in the original folder and click Reload.

Before uninstalling the desktop app, run `leaf extension disconnect` to remove its browser connection, then run `npm uninstall -g @vicancy/leaf`. Uninstalling preserves PDFs, the desktop library, and extension files. Remove the extension from the browser's extensions page when you no longer need it.

## Reading

The highlighter and pen stay selected between annotations. Shortcuts: `H` highlight, `U` underline, `P` pen, `N` note, `V` / `Esc` select, and `F` focus mode. Use `Ctrl+S` to save, `Ctrl+Shift+S` to save a copy, `Ctrl+P` to print all pages, the current page, or a range, and `Ctrl+Z` to undo.

## Open PDFs automatically

Requires Edge / Chrome 128 or newer. Open Settings in the lower-left corner of the library to enable automatic opening of website or local PDFs.

- **Website PDFs:** enabling this requests website access so Leaf can open PDFs in their own tabs and show the document title. Browsers with PDF stream support keep the original address and use the response already received. Attachment downloads and embedded PDFs are not redirected.
- **Local PDFs:** also enable **Allow access to file URLs** in the extension's details. PDFs opened in the browser will open in Leaf; this does not change the Windows default app.
- **From the browser library:** with automatic opening enabled and PDF stream support, selecting a linked PDF opens its original address in a new tab. For an expired link or an earlier version, choose **Book actions → Open saved copy**. PDFs imported without an address open from the library.
- **Open in browser:** choose this from the reader's More menu for a PDF at its original address. The browser opens a new tab and leaves your reading session intact. Back to library also opens a separate tab so the PDF address always identifies the document.
- Older browsers and generic binary responses with a `.pdf` path use the extension address and a second request. If a one-time link fails, use **Open in browser** in the library sidebar or download the file and open it manually. Turning automatic opening off removes the corresponding rules and permissions.
- Local files opened from links do not include permission to overwrite the original file. Choose a destination on the first save. To save directly to a file in a folder such as OneDrive, select it using **Open PDF**.

## Use PDFs with BOOX

Use **Open PDF** to select a document in a local synchronized folder such as OneDrive. Save annotations, wait for synchronization to finish, then download or open the updated PDF on your BOOX device. Saved PDFs contain standard Highlight, Underline, Ink, and Text annotations and their appearances.

Leaf does not connect to a BOOX account or synchronize reading positions. Annotation display, editing, and saving back from BOOX need to be verified for each device and firmware version. Avoid editing the same file on two devices at once. If another app changes the local file, Leaf asks you to save a copy. Dragged-in files usually lack permission to overwrite the original; choose a destination when saving for the first time.

## Reading and annotations

The document title, page number, and zoom controls share one row. The annotation toolbar includes Hand, Clarity, highlight, underline, pen, Note, colors, undo, and redo, with horizontal, vertical, and compact layouts. The Notes sidebar opens when needed. Shared libraries do not add sample documents by default.

- **Fit width** fills the reading area; **Fit page** shows a whole page. **Continuous** scrolls through pages. **Single page** scrolls within a page and turns pages when you reach its edge. You can also use the page number, arrow keys, Page Up, and Page Down. Double-click the gap between pages to hide or show blank margins. The annotation sidebar starts collapsed.
- Pages render on demand. Zoom, focus mode, and local reading positions are supported.
- `Ctrl` + mouse wheel zooms around the pointer and leaves the fit mode. Manual zoom stays in effect until you select Fit width or Fit page, or open another document.
- Choose **Hand** (`G`) to drag the page with the left mouse button. Release to stop; `Esc` / `V` returns to text selection. The hand tool does not add annotations.
- **Clarity** defaults to **Auto · Dark & light**, enhancing dark and light strokes according to the local background. You can also select **Dark text** or **Light text**. **White point** controls which gray values become white (1–255); lower values brighten more gray pixels while preserving the remaining gray levels. **Stroke weight** adjusts thickness, and **Sharpness** adjusts sharpening. **Original** restores the unmodified image; **Reset** restores the defaults for the current PDF. Settings are remembered per document and affect only local display, not the PDF file.
- Highlighting requires selectable text. Scanned pages support pen annotations; OCR is not included.
- Open **Notes** (`I`) to filter by keyword or current page and sort by page or time. Selecting a note jumps to the passage and opens its comment nearby.
- Select text and choose **Add note**, or use **Note** (`N`) to drag an area on the page. Enter inserts a line break, `Ctrl+Enter` saves and closes, and `Esc` discards unsaved input. Area notes store a location, not a screenshot.
- Shared-library annotations are saved automatically to Leaf and written back to the PDF. Save status and retry controls appear in the reader. Standalone browser mode keeps local drafts and requires an explicit save to write annotations into the PDF. Leaf warns before leaving with unsaved input.
- Adding, editing, and deleting annotations support undo and redo. Conflicting shared-note edits preserve your input. Editing existing FreeText content and annotation shapes is not supported yet.
- Encrypted PDFs are read-only. Form filling, digital signing, and cloud synchronization are not included. The shared reader supports document outlines and full-text PDF search.
- Saving rewrites the PDF. Do not use this preview to modify documents whose digital signatures must remain valid.
- Dark mode changes the reader interface while keeping the PDF's original page colors.

## Development

Requires Node.js 22.13 or newer.

```sh
npm install
npm run build
npm test
npm run dev
```

Open the local address printed in the terminal to preview the app. A standalone extension installation does not require a local service. The build generates sample PDFs and copies all runtime dependencies into `dist`; it loads no remote scripts.

During development, load `dist` from the browser's extensions page. `npm run build -- --release-extension` creates release content with the fixed extension ID. Publishing a GitHub Release with a numeric version tag, such as `v0.3.10`, triggers Windows CI to run checks and attach the desktop ZIP, extension ZIP, local .NET tool source ZIP, and checksum file. The tag, npm package, extension, and C# project versions must match. Published assets are not overwritten.

Run `npm run test:library -- reader-tools.spec.mjs` for headless reading and annotation checks. Windows tests use the installed Edge browser; on other platforms, install Chromium with `npx playwright install chromium`. Tests use isolated browser sessions and synthetic PDFs.
