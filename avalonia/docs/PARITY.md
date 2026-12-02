# Rust 1.1.0 / Avalonia implementation inventory

Reference: frozen Rust revision **248c22716dd0cf6fdf0940e8fc0b68b254821aa9**.
The C# tree is an isolated implementation with its own data/config/instance
identity. Existing Rust source, build output and live libraries are untouched.
“Implemented” below describes code; it does not certify native usability or
full product parity. Verification has to identify a source snapshot and backend.

## Backend differences that affect the comparison

Rust uses pinned GPUI, WGPU and native Wayland text input on the advertised
Hyprland platform. This Avalonia 11.3.23 application uses its Linux **X11**
backend (`UsePlatformDetect` / `X11PlatformOptions`), therefore **XWayland** in a
Wayland desktop. It must not be called a native Wayland equivalent. Composition,
activation, scaling, clipboard, file dialogs and accessibility traverse different
platform paths. Avalonia uses SkiaSharp 2.88.9 and HarfBuzzSharp 8.3.1.1; the
selected GPU/software backend still needs runtime evidence.

The Rust editor has bounded retained note editors and block/assembled geometry
caches. C# now retains the active editor plus at most four saved inactive editors;
dirty, saving, composing and errored sessions are protected. Its versioned view
state carries selection, typing and reading/scroll state across eviction, while
saved editor history and images are released. This is implemented policy, not a
long-session memory measurement. It still builds native TextBox controls for all
document leaves; equivalent 10k-note / long-note virtualization and latency
budgets are **not yet established**. A faster build is not evidence of
a faster editor, or a conclusion about either language.

## Shipped Rust controls and corresponding C# routes

| Workflow and Rust source | C# implementation | Verification / remaining gap |
|---|---|---|
| Main/Quick writing, save/retry/close barriers — `notes-ui/writing.rs`, `quick_note.rs` | MainWindow sessions, autosave, retry/export/discard close choices; composition barrier | Source wired; rapid edits during saves, two-window identity/handoff and crash durability need native/fault checks |
| Six marks, headings 1–3, body, lists/checks/quotes — `rich_editor.rs` | RichEditorModel + rich TextBox presenter; schema-2 quotation gating | Model and focused editor checks are separate from actual pointer/IME/AT-SPI acceptance |
| Cross-block selection, grapheme/word/document motion, find, undo/redo — `notes-editor`, `rich_editor.rs` | Model-owned selection/history/find, native TextBox caret/input bridges | Wrapped Home/End, mixed bidi, combining/ZWJ selections, focus traversal, IME preedit/resize and screen reader actions require native comparison |
| Basic tables, tab/cell navigation, row/column operations, existing merges — `editor_tables.rs`, `notes-editor/table.rs` | Table model/actions and cell controls; JSON spans/unknown properties preserved; eight corresponding structure tools | Focused merged-table/model tests exist; actual pointer selection and accessible table geometry remain acceptance work |
| Images, attachments, links and related-note chooser — `editor_media.rs`, `editor_links.rs`, `editor_related.rs` | Core SHA-256 identities, raw/Rust MIME clipboard bundle callbacks, media/link controls; bounded two-worker image decoding/cache | Cross-app opening, actual rich clipboard transfer and missing-media recovery need native evidence |
| Nested folders, pins, three sorts and FTS prefix snippets — `organization.rs`, `library_query.rs` | Core folder/query APIs + MainWindow organization/search | Core focused storage tests pass; large query paging/stale callback/list anchors and keyboard tree behavior need app tests |
| Duplicate, trash, immediate Undo, restore, delete/purge — `library_recovery.rs` | Core mutation transactions and recovery UI routes | Descendant delete/recovery receipt behavior, 30-day boundaries and large-batch interactions need comparison coverage |
| Settings palette/font/size/panes/focus + persistent library view — `settings.rs`, `notes-platform/library_view.rs` | Palette/preferences/platform classes + settings controls | Live system-theme change, font fallback, scale changes, damaged preferences and eviction/reading/typing-state equivalence remain unverified |
| Reviewed Markdown/text folder import — `portability.rs`, `notes-storage/file_import.rs` | PreviewImport snapshots body/assets/warnings; Import uses one RunAtomic batch, fresh note/folder identities, selected-note link remap | Source originals are never overwritten; warnings must be displayed before Import. Image limits align with Core. See preservation limits below |
| Markdown/HTML/PDF note + library Markdown/assets export — `portability.rs`, `notes-storage/portable.rs` | DocumentExchange, staged publication, in-process Skia/HarfBuzz PDF with Unicode/font fallback, media and table grids | Complex mixed-bidi PDF extraction, emoji colour, nested table media/typography and wide-table readability require visual/structural QA |
| Verified backup/inspect/restore/open + quotation upgrade — `portability.rs`, `writing_upgrade.rs` | Core backup/inspection/new-directory restore and schema upgrade, UI routes | Copied-library/format-1 focused tests exist; interruption, permissions/full-disk and cross-version native workflows remain unverified |
| Durable capture, request/status, single instance and launch forwarding — `omarchy-notes/main.rs`, platform instance protocol | Program/LaunchOptions/InstanceServer + Core receipt operations | Separate endpoint/profile; repeated/lost replies, owner exit, stdin and simultaneous launch need CLI/process tests |

Sources are under [`../../crates`](../../crates) and
[`../src`](../src). Current controls, rather than the older Qt README shortcut
table, define this reference. Rust-only or Qt-only unshipped features must not be
invented to fill the matrix.

## Keyboard and CLI contract to verify

Rust shell binds Ctrl+N new note, Ctrl+Alt+N new folder, Ctrl+Alt+M filing,
F2 rename folder, Ctrl+Shift+N Quick Note, Ctrl+Shift+O Quick-to-main,
Ctrl+S save, Ctrl+Shift+P PDF, Ctrl+K/Ctrl+Shift+F library search,
Ctrl+F in-note find, Ctrl+, settings, Ctrl+Backslash focus mode and Ctrl+Q close.
Editor formatting/motion/find shortcuts have their own focused context. In
particular Qt's Ctrl+Shift+N new-folder shortcut and Ctrl+D duplicate must not be
assumed to be Rust contracts. C# routing is wired where corresponding controls
exist; actual focused keyboard execution is still required.

Frozen Rust CLI accepts `--help`, `--version`, `--reference`, `--light`, `--demo`,
`--new`, `--note`, `--quick-note`, `--data-dir`, `--capture`, `--request-id`,
`--capture-status`, `--simulate-save-failure`, `--backup`, `--inspect-backup` and
`--restore`. Program/LaunchOptions implements these C# routes under
`omarchy-notes-avalonia`; its default library is `omarchy-notes-avalonia`, and
production Rust/Qt profiles are refused. Automatic Qt Hyprland setup is not part
of this contract.

## Exchange preservation and explicit limits

The editor has native per-leaf TextBox IME preedit separated from committed
JSON, cancellation restoration, one-step composition undo and grapheme-safe
deletion. Its history is bounded to 100 steps / 32 MiB. Focused tests cover model
and headless control behavior; actual candidate placement is unverified.
Automation exposes per-leaf text controls and semantic names, not one unified
document TextPattern; real AT-SPI/screen reader navigation remains a material gap.

Core document JSON retains unknown properties. Interchange is intentionally
not an exact library backup: Markdown/HTML/PDF reduce unsupported formatting and
cannot reproduce undo, revisions, trash or capture receipts. HTML parsing is
inert, strips active elements, sanitizes links and returns limitations through
`FromHtmlReviewed`. Its image addresses are represented by labels, never fetched.
Markdown uses BSD-licensed Markdig 1.6.0 CommonMark with pipe tables, task lists
and strikethrough enabled to match the frozen Rust extension set. Its generated
HTML passes through the same inert converter; file-resource mode retains
relative reference links/images for reviewed snapshot/identity remapping.
Focused cases cover reference links, escaped/balanced URLs, nested emphasis,
fenced code and literal punctuation. Arbitrary HTML/CSS retains explicit
conversion limitations. Pure ToHtml/ToMarkdown cannot resolve media without a Store;
ExportNote/ExportLibrary copy and rewrite actual stored files.

Prepared file/folder import accepts UTF-8 Markdown/text, at most 1000 notes,
20k entries, depth 64, 4096 resource references and 64 MiB of text/resource
snapshots; these are accounting limits, not a process RSS claim. Remote,
outside-root and symlink/reparse-point resources are refused with visible
warnings. Bytes are snapshotted before review, not reread at commit. Path checks
are repeated but the managed preparer does not yet offer a complete directory
handle-based defense against hostile concurrent ancestor replacement. Both the
preparer and final Core Linux asset read use no-follow/nonblocking flags.

Import SQL rolls back as one batch; already installed immutable unregistered
blob files may remain after rollback. Staged exports refuse existing output
paths. Note content plus a sibling assets directory cannot be published with a
single filesystem rename; failures remove only this operation's newly published
assets. Whole-library export publishes one newly staged directory and pages all
live notes, including a manifest with original JSON/metadata, not just 200 rows.

## Evidence and next checks

Targeted Exchange release/check builds pass without warnings. Seven exchange
workflows pass: Markdown semantic roundtrip; inert HTML/merged cells; frozen
folder/assets/internal-note-link import; whole-batch SQL rollback; paged library
export/collision preservation; in-process Unicode/media/table PDF generation;
and the additional CommonMark cases above.
The formerly failing HarfBuzz native shaping fixture now passes after the PDF
font blob was changed to an independently owned `MemoryMode.Duplicate` copy.
`ExportNote` accepts optional `paper="a4"`; a Letter fixture reports exactly
612×792 points. Existing four-argument callers keep their A4 default.

For the generated four-page A4 fixture, qpdf reports no syntax/stream errors,
fonts are embedded with Unicode mappings, and text extraction retains all 110
paragraph markers, Latin/CJK and table cells. Page one was rendered and inspected
for layout. These checks do **not** certify complex bidi extraction or PDF
accessibility: the PDF is untagged and extraction may return presentation forms
or ligature characters. No native editor acceptance is inferred from PDF QA.

Three benchmark-tool checks pass (plan-only default, failed-command resource/log
receipt, source exclusions and semantic edit). No full build/runtime stack
benchmark or native parity pass is claimed here.
[`../benchmarks`](../benchmarks) supplies a plan-first isolated benchmark with
explicit cold dependency caches, retained toolchain definitions, repeated raw
timings/RSS/output sizes and compiler/renderer versions.

Next: freeze both trees; run focused core/editor/exchange and copied-library
checks; exercise every main/Quick control with owned-window keyboard/pointer
input; compare screenshots at identical palette/font/size/scale; check IME,
clipboard, portals and AT-SPI on each actual backend; then measure a quiet,
repeated workload for first launch, typical/large editing, scrolling, 10k-note
query/switching, save boundaries and long-session retention. Preserve raw data
and report gaps independently of any language preference.

Final integration: [VALIDATION.md](VALIDATION.md) records 64 passing .NET tests,
16 CLI operations, eight exchange workflows and three benchmark-tool checks.
Data/PDF operations support cancellation, SQL rollback and staged-output cleanup
before publication. Completed outputs retain their receipt. These passes do not
replace the native and large-workload acceptance matrix.
