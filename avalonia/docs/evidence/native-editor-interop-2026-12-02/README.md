# Native editor interoperability — 2 December 2026

These receipts come from actual applications on an owned nested compositor,
private D-Bus/accessibility buses and synthetic libraries. No host clipboard,
installed Rust application, user library or audio transport was used.

## Rich clipboard

[Avalonia → Rust](avalonia-to-rust.json) and
[Rust → Avalonia](rust-to-avalonia.json) both passed. The native offers and
complete synthetic packets are preserved alongside these receipts. The two
sources have different visible text, so the reverse check cannot succeed by
reusing the first source's offer. The verifier compares committed block/span
semantics, formatting, links, checklist state, merged cells and unknown fields;
it checks both media hashes and requires fresh attachment IDs.

Rust is the copied, frozen `248c22716dd0cf6fdf0940e8fc0b68b254821aa9`
reference; binary SHA-256 is
`7ccc40b5786e58689562870b842c5ae418f0d50e6a2ddc4f0e7b8f6efa6c2c0a`.
Both GUI applications used their supported X11 backends on private XWayland.
The Rust clipboard received an attested, inherited private Wayland socket FD
before GPUI selected X11. This checks actual clipboard interoperability, not
native Wayland window automation or GUI performance equivalence.

An initial DISPLAY-only Rust launch lacked its rich clipboard transport and
pasted plain text. That failed receipt remains in
`avalonia/artifacts/native-parity/large-editor-final/clipboard-860420-182161188775314/verification-failure.json`.
The corrected run uses a fresh empty destination. The documented
[guarded launcher](../../../benchmarks/native/private_rust_launch.py) makes
the FD route reproducible. A private Cua overlay also intercepted focus during
an initial reverse attempt, which left the destination unchanged; disabling
that owned overlay allowed actual foreground delivery. Neither failure is
counted as a product pass.

## Accessibility

[Actual AT-SPI methods](atspi-editor.json) passed document text/counts, caret
movement, selection, Unicode insertion using the wire's UTF-8 byte length,
deletion restoring the original text, and a merged table's dimensions/spans.
[The later candidate](atspi-final-editor.json) also exposed the pasted document
and its merged table. The candidate DLL hashes are recorded separately; the
later candidate includes the preedit-cache and recycled-palette corrections.
The local bridge is shipped with this application, without changing installed
framework packages or the Rust reference.

[Silent Orca](silent-orca.status.json) received 17 owned events and generated
one selection-state utterance during actual editor caret/selection keyboard
actions; its second recorded utterance is the screen-reader shutdown message.
The [utterances](silent-orca.jsonl) are preserved. This is narrower
than character/line narration or human screen-reader usability; those remain
unverified. Speech, sound and braille transports stayed disabled. An earlier
unfocused run generated no owned utterances and is not a pass.

## Portal export

[The actual portal exchange](portal-export.json) correlates the candidate's
SaveFile call, the owned GTK backend's matching request and Response code 0.
[Publication evidence](pdf-publication.json) records the resulting PDF's bytes,
SHA-256 and successful `qpdf --check`. This supersedes the earlier GTK-fallback
observation for this success path. Portal cancellation is not established by
the success receipt.

Raw window observations, screenshots, process receipts, synthetic libraries and
failed attempts remain under
`avalonia/artifacts/native-parity/large-editor-final/`. The private libraries
are snapshotted before the compositor scratch directory is removed. These
workflow receipts do not certify complete feature or accessibility parity.

## Final native large-paragraph check

The final Release candidate is identified by
[its application and bridge hashes](native-large-editor-candidate.json).
Its application SHA-256 is
`9f922db8cc5d78e734d36cecb49932fddbd6fcc36d7129b824c2f047d11555d7`.
After actual foreground Ctrl+End in a 17,577-character wrapped document,
[read-only native AT-SPI geometry](native-long-caret-bounds.json) reports the
caret at character 17,577 and fully inside the nearest outer document viewport:
caret `(832, 891, 1, 26)`, viewport `(634, 181, 782, 737)` in SCREEN coordinates.
The integer wire rounding allowance is labelled in the raw receipt. The final
native screenshot was also inspected. The control's offscreen center made the
first semantic click refuse without sending input; the controller then focused
its visible text from a fresh screenshot before issuing Ctrl+End.

This verifies the caret-reveal correction and the final Release bridge in the
real application. Wrapped typing and IME commit/caret visibility are separately
covered by the strict editor test. The [final consolidated Release log](final-release-tests.log)
records **119 passed, zero failed/skipped**: Core 25, Editor 58 and App 36.
