# Rust 1.1.0 / Avalonia functional parity

Reference: frozen Rust revision **248c22716dd0cf6fdf0940e8fc0b68b254821aa9**.
The C# tree is an isolated implementation with its own data/config/instance
identity. Existing Rust source, build output and live libraries are untouched.
The inventory below covers the shipped Rust workflows and their C# routes, with
concrete regression and native evidence. Functional feature coverage is separate
from identical performance, backend behavior or human accessibility certification.
The completed audit passes **161 all-Release tests** (25 Core / 77 Editor /
59 App), plus scoped CLI, process/storage, Exchange and native checks. Actual
Shift-selection, private live-theme, IME, clipboard, portal and screen-reader
receipts identify their tested candidates. [VALIDATION.md](VALIDATION.md) retains
exact source/binary provenance, historical failures and independent limits.

The subsequent [current-source efficiency review](STACK-EFFICIENCY.html) adds an
important qualification: PDF publication has different crash-durability
guarantees. Rust explicitly syncs its temporary file and containing directory;
C# closes and renames without an explicit sync in that path. Functional export
coverage does not establish identical publication durability. The review leaves
both measured implementations unchanged and records this semantic difference.

## Backend differences that affect the comparison

Rust uses pinned GPUI/WGPU and defaults to native Wayland text input on the
advertised Hyprland platform. The successful isolated rich clipboard workflow
used both applications' supported X11 paths plus Rust's attested inherited
private Wayland clipboard FD; that workflow does not verify Wayland windows.
This Avalonia 12.2.1 application uses its Linux **X11**
backend (`UsePlatformDetect` / `X11PlatformOptions`), therefore **XWayland** in a
Wayland desktop. It must not be called a native Wayland equivalent. Composition,
activation, scaling, clipboard, file dialogs and accessibility traverse different
platform paths. Avalonia uses SkiaSharp 3.119.4 and HarfBuzzSharp 8.3.1.1; the
headless software-framebuffer timings and actual X11 checks are labelled separately;
neither establishes native GPU presentation latency.

The Rust editor has bounded retained note editors and geometry caches. C# retains
at most four saved inactive editors plus the active editor, protecting dirty,
saving, composing and errored sessions. Versioned view state preserves selection,
typing style and scroll across eviction. Top-level blocks now use Avalonia's
VirtualizingStackPanel; a table's cells are realized together with that table.
Safe paragraph controls now recycle across viewport bindings, while focused,
composing, open-menu and accessibility-peer-owned controls are protected; glyph
shaping is retained. The final 3,180-leaf fixture realizes 53 text controls
initially and 50 after scrolling. The optional disabled per-leaf ScrollViewer
was removed while retaining the native text presenter/IME path; actual caret
rectangle reveal and one-DIP padding keep long wrapped carets visible; current
wrapped CJK preedit bounds have headless coverage. Earlier Release native Ctrl+End reaches
the 17,577-character document end with the caret contained in the viewport. The
C6D matched-binary diagnostics-OFF run reaches its first viewport in 94.257 ms
and large-edit p95 29.184 ms meets 33 ms. Default RGBA full-frame scrolling p95
15.5099 ms still fails 8 ms. A BGRA byte-order diagnostic on the same binary
records 8.7360 ms, also above 8 ms; its first PNG is byte-identical. RGBA remains
the default. [RGBA](evidence/framebuffer-byte-order/rgba.json),
[BGRA](evidence/framebuffer-byte-order/bgra.json) and
[pixel/hash metadata](evidence/framebuffer-byte-order/pixel-equality.json)
are described in VALIDATION.md. Earlier failures and the instrumented attribution
run remain preserved in [runtime results](../benchmarks/RuntimeChecks/RESULTS.md).
These are measured performance limits, not missing editor commands.

## Shipped Rust controls and corresponding C# routes

| Workflow and Rust source | C# implementation | Concrete evidence / scope |
|---|---|---|
| Main/Quick writing, save/retry/close barriers — `notes-ui/writing.rs`, `quick_note.rs` | MainWindow sessions, autosave, retry/save-copy/export/discard choices; generation/composition barriers | `AckAndHandoffTests`, `NonEditorParityTests`: rapid save acknowledgements, exact moved editor/history/selection, redirected later saves, newer typing during Save copy; native Quick-to-main receipt |
| Six marks, headings 1–3, body, lists/checks/quotes — `rich_editor.rs` | RichEditorModel + rich TextBox presenter; explicit schema-2 quotation upgrade | `EditorTests`, Core copied-schema fixtures and lossless unknown-JSON roundtrips; real private Pinyin preedit/commit/one-Undo receipt |
| Cross-block selection, grapheme/word/document motion, find, undo/redo — `notes-editor`, `rich_editor.rs` | Model-owned history/find, native TextBox input and global selection | `EditorMotionParityTests`, `EditorPointerParityTests`: Rust Unicode word boundaries, cross-paragraph Ctrl/Shift motion, wrapped visual motion, actual hit-tested link/pointer behavior; native scalar text actions and Orca character/line narration |
| Tables, tab/cell navigation, row/column operations, nesting and merges — `editor_tables.rs`, `notes-editor/table.rs` | Physical merged-cell navigation and innermost table mutations, five supported nesting levels, unknown cell metadata retained | `EditorNestedTableParityTests`, `EditorMotionParityTests`, `EditorAutomationTests`: level-six insertion rollback, ambiguous selection refusal, vertical column preservation, exact merged spans/header roles/positive contained cell geometry; actual native 2×2 merged-table queries |
| Images, attachments, links and related notes — `editor_media.rs`, `editor_links.rs`, `editor_related.rs` | Bounded media decoding/cache, exact rich clipboard blobs, paged chooser, linked Return, missing-link repair and media-bearing recovery | `TransferTests`, `ClipboardLimitTests`, `LinkRemovalParityTests`, `NonEditorParityTests`: fresh attachment IDs/bytes, >200 chooser rows, title/folder substring search, return selection/draft save, exact link repair/Undo, recovery bundle; native C#↔Rust clipboard both directions |
| Nested folders, pins, three sorts and FTS prefix snippets — `organization.rs`, `library_query.rs` | Metadata-only bounded query pages, hit-context snippets, stale-generation guards, keyboard tree and persistent per-library view | `NonEditorParityTests`: live scopes, debounce race, paging past 200, chosen sort label, tree expand/collapse/navigation, pin-versus-Quick handoff; Core query/folder cases |
| Duplicate, trash, immediate Undo, restore, purge — `library_recovery.rs` | Revision-checked recovery receipts, save/mutation barrier across both owned windows and retained-draft recovery | `StorageParityTests`, App recovery checks: descendant-delete receipts, existing-trash preservation, stale all-or-nothing refusal, unfiled Undo recovery and visible action |
| Settings palette/font/size/panes/focus + persistent library view — `settings.rs`, `notes-platform/library_view.rs` | Both-window settings application, queued canonical-library preferences and preserved writing context | `NonEditorParityTests`: malformed/future/symlink files preserved, concurrent patch merge/latest queued values, foreign library view refusal, light palette/selection preservation, both-window Apply/persistence/focus; final live-theme smoke recorded separately |
| Reviewed Markdown/text folder import — `portability.rs`, `notes-storage/file_import.rs` | Immutable preview of body/assets/warnings; one atomic import with fresh identities and selected-note link remap | Exchange snapshot/atomic/cancellation cases; warnings precede commit and source originals remain untouched; limits below |
| Markdown/HTML/PDF note and whole-library/assets export — `portability.rs`, `notes-storage/portable.rs` | DocumentExchange staged publication, full library paging/manifest, Skia/HarfBuzz PDF and bidi/Unicode mapping | Exchange and `NonEditorParityTests`: exact stored assets, Unicode filename byte bounds, asset hash dedup, cancellation; A4/Letter table/media/bidi raster and extraction evidence in VALIDATION.md |
| Verified backup/inspect/restore/open + quotation upgrade — `portability.rs`, `writing_upgrade.rs` | Verified new-directory restore, immutable existing-library inspection including copied WAL, explicit schema upgrade | Core/process cases for copied fixtures, rollback, cancellation, interruption and permissions; `NonEditorParityTests` verifies missing paths are not created, assets checked, source sidecars absent; actual filesystem exhaustion/power loss are outside these checks |
| Durable capture, request/status, single instance and launch forwarding — `omarchy-notes/main.rs`, platform instance protocol | Program/LaunchOptions/InstanceServer + durable Core receipts | CLI and owned process tests cover repeated/lost replies, startup contention, permanent purge without request resurrection and read-only status; native opened-window receipts verify acknowledgement after opening |

Sources are under [`../../crates`](../../crates) and
[`../src`](../src). Current controls, rather than the older Qt README shortcut
table, define this reference. Rust-only or Qt-only unshipped features must not be
invented to fill the matrix.

## Keyboard and CLI contract

Rust shell binds Ctrl+N new note, Ctrl+Alt+N new folder, Ctrl+Alt+M filing,
F2 rename folder, Ctrl+Shift+N Quick Note, Ctrl+Shift+O Quick-to-main,
Ctrl+S save, Ctrl+Shift+P PDF, Ctrl+K/Ctrl+Shift+F library search,
Ctrl+F in-note find, Ctrl+, settings, Ctrl+Backslash focus mode and Ctrl+Q close.
Editor formatting/motion/find shortcuts have their own focused context. In
particular Qt's Ctrl+Shift+N new-folder shortcut and Ctrl+D duplicate must not be
assumed to be Rust contracts. C# routing is wired where corresponding controls
exist. Focused editor/App tests exercise routed keys; native controller evidence
covers the actual private X11 subset. This is not a claim that every desktop
backend has been exercised.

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
and headless control behavior. Native input-method results are recorded in VALIDATION.md.
The stock Avalonia 12.2.1 AT-SPI bridge registered real windows and per-leaf
text but returned constant caret offset/selection count and refused selection
actions. The app-local pinned bridge now exposes committed document/leaf text,
Unicode-scalar caret/selection, revision/composition-guarded edits, text events,
and Table/TableCell coordinates, merged spans and headers. Native private-bus
queries verified 124 scalar characters, caret movement, selection, a 22-byte
UTF-8 insertion/deletion roundtrip and a merged 2×2 table. This is an AT-SPI
contract, not a claim of a cross-platform Windows UIA TextPattern or complete
human screen-reader acceptance. Actual silent Orca 51.2 character and line
narration now passes with real private X11 Right/Right/Down/Up keys. The
[seven-utterance prefix, event/key logs and exact binary hashes](evidence/feature-parity-completion/narration-evidence.md)
preserve that result alongside the earlier zero-key auto-backend failure. The
private test selects the actual X11 keyboard watcher; no input cause or utterance
is fabricated and audio remains disabled.
See [bridge evidence](evidence/editor-accessibility-bridge.md),
[portable actual native evidence](evidence/native-editor-interop-2026-12-02/README.md)
and VALIDATION.md.
The local bridge leaves installed packages/SDK/global caches untouched.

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

## Acceptance evidence

See [VALIDATION.md](VALIDATION.md) for the current focused suite, separate-process
fault checks, native UI receipts, PDF QA and measured runtime limits. Native
checks run on an owned nested compositor/private D-Bus with disposable libraries;
user profiles and host input/clipboard are excluded. Final combined-suite and scoped CLI/process/Exchange/native receipts pass; each
keeps its own source/binary identity.
Human audible usability, other OS backends and native Wayland windows are not
claimed by these Linux functional checks.

[The benchmark protocol](../benchmarks/README.md) freezes both Git revisions,
uses independent dependency caches and source/output directories, and records
raw timing, CPU, maximum child-process RSS, artifact sizes and compiler versions.
The build comparison is historical at C# commit
`88547ba31282ea5ff257dd3771c5ddf814b42c71`; later model/recycling/bridge changes
were not rebenchmarked. Measured complete-stack builds do not establish a
language-only advantage, equal runtime packaging, or native GUI performance
equivalence.
