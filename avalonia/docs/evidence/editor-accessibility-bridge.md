# Local editor accessibility bridge

Pinned Avalonia 12.2.1 source and binary ABI were reviewed. The stock AT-SPI Text handler returned constant caret offset 0, selection count 0 and false for caret/selection mutation. Its public automation surface exposed IValueProvider, with no document text-selection or table provider contract. Semantic labels alone could not correct those native methods.

The local bridge builds only Avalonia.FreeDesktop.AtSpi and its pinned D-Bus source generator against unchanged NuGet Base/Controls 12.2.1. Source commits, per-file hashes, MIT licenses and the published signing key are retained in [vendor provenance](../../vendor/atspi/provenance.json). No installed SDK/package/global-cache file is patched; Rust is untouched.

Opt-in editor peers expose committed document and leaf text, actual caret/selection, revision-guarded edits through the structured editor model, preedit refusal and real layout bounds. Wire text positions count Unicode scalar values; EditableText.InsertText length counts UTF-8 bytes. TextChanged/TextCaretMoved/TextSelectionChanged use committed snapshots. Table/TableCell handlers expose counts, coordinates, merged spans and header relationships. Existing native per-leaf IME stays in place. Rebinding changes the leaf action token; controls with existing accessibility peers are not recycled across leaf identities. Full text is captured only on queries or registered AT-SPI event demand.

## Executed checks

- Six focused new tests pass: actual bridge handler methods plus headless editor peers (not a mocked replacement handler), including Unicode/range semantics, structured edits/Undo, stale/composition refusal, layout bounds, merged table metadata and rebound-token refusal. Log: `avalonia/.cache/editor-automation-tests-d.log`.
- Full Editor project: **54/54 passed**, 2.7570 s. Log: `avalonia/.cache/editor-bridge-final-tests.log`.
- Full App project: **36/36 passed**, 3.1695 s. Log: `avalonia/.cache/app-bridge-final-tests.log`.
- The tested Debug fork DLL hash `210fbe261ddf135cda739a44c33997cbd9ab21220ac7b2417dfb968a12b02e6c` matched vendor, App, EditorTests and AppTests outputs exactly. Tested Debug app hash: `96c2079434e619f3501bec6ed7f076d50642649fd714556d26fe928c9d7b26e1`.

A subsequent correction makes custom readonly state override inherited IValueProvider state, avoiding simultaneous Editable+ReadOnly flags on disabled rich leaves. Its focused test passed in the later **57 Editor / 36 App / 25 Core** combined Release run (`/tmp/avalonia-final-release-tests-mapped.log`). Both local bridge projects were explicitly mapped into the solution's Release configuration. The Debug hashes above identify the earlier artifacts, not these later builds.

## Native verification

The controller invoked `avalonia/benchmarks/native/private_editor_atspi.py` on the actual private AT-SPI bus. Document text/counts, caret mutation, selection, UTF-8-length Unicode insertion/deletion and merged-table dimensions/spans passed. The probe attests the private socket/bus/PID/profile and requires an exact synthetic text fixture for mutation; it starts no services or audio. [Earlier native receipts](native-editor-interop-2026-12-02/README.md) preserve the initial selection-state-only Orca result.

The later C6D/5749 Release candidate passes actual silent Orca 51.2 character/line narration: real private X11 Right/Right/Down/Up keys generate `l`, `p` and both fixture lines. [Exact native logs, binary hashes and backend diagnosis](feature-parity-completion/narration-evidence.md) retain the failed zero-key auto-backend run alongside the successful direct-X11 run. Human audible usability remains separate.

This follow-up also corrects false selection-change events on collapsed caret navigation, advertises wrapped leaves as multiline, retains the first key's text delta and uses shaped line boundaries at a leaf's end. Full-document line ranges include structural separators so readers can advance through empty and nonempty paragraphs. The combined Release Editor suite passes **67/67**, including eleven accessibility tests and table header/geometry assertions ([complete log](feature-parity-completion/editor-accessibility-motion-tests.log)). The initial Debug and earlier Release results above remain historical.

## Explicit limits

The low-level bridge retains unsupported clipboard operations, bounded-range enumeration and exact point-targeted substring scrolling. Sentence/attribute-run semantics retain limited fallback behavior. Wrapped-line lookup uses realized text layout; offscreen text has logical-line fallback until realized. Structural row/column selection is not an editor operation: queries report none and mutation calls return false. These are not reported as complete native/human accessibility acceptance.
