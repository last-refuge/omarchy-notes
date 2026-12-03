# Actual character and line narration

On 2026-12-02 the controller ran silent Orca 51.2 against the actual Avalonia
X11 application and local AT-SPI bridge. Real Right/Right/Down/Up key events
produced character and line utterances. This passes the automated character/line
narration check; speech, sound and braille transports stayed disabled. Human
audible usability and complete accessibility certification are separate.

## Exact artifacts

- App DLL SHA-256: `c6d67230f1062decb8bf0f8d0294f25e1b2ae531eba9c33518abe55b0f8d855b`.
- Release bridge DLL SHA-256: `574921a7de0ffa51c523026ec920607e8d7d5a593e0462586583b225349294d5`.
- [Owned app/profile and binary receipt](reader-app-pid.json).
- [Exact narration prefix](orca-character-line-prefix.jsonl) and
  [derived counts](orca-character-line-summary.json).
- [Full captured event/utterance log](orca-x11-narration.jsonl),
  [status](orca-x11-narration.status.json) and
  [copy hashes and scope](narration-preservation.json).

These hashes identify the tested C6D/5749 candidate. Later non-editor changes
must not silently inherit its binary identity. Root-controlled final combined
validation is recorded separately.

## Observed result

The exact leading sequence contains **14 owned object events**, **8 owned key
events** (four press/release pairs, all modifier masks zero) and these seven
processed utterances, in order:

```text
Alpha beta.
l
p
Alpha beta.
Second line.
Alpha beta.
Second line.
```

The keysyms are Right, Right, Down and Up. The log ties the real key events to
the owned, focused multiline paragraph and records caret events whose source
equals Orca's locus of focus. It also retains document-root events rather than
mistaking the unfocused document root for the focused leaf. The repeated line
utterances remain visible in the raw record; this check does not certify optimal
speech ordering or every editing operation.

The controller established initial focus/caret through the actual AT-SPI API,
then used the attested private X11 desktop input route for navigation. API-only
caret/selection actions are not counted as keyboard narration evidence. A stuck
modifier from the earlier private input route was cleared using the documented
private Super+Escape action; [the owned-window receipt](private-modifier-release.json)
retains that action. No host display/input, clipboard or audio transport was used.

The full log also retains later controller-owned IME work and shutdown. It was
refreshed after the controller confirmed the owned processes stopped. Its 28
owned key rows match the final status; 19 processed-utterance rows plus one
generated-object row match the status counter of 20 presentation records.
The prefix above has an explicit
cutoff and is the evidence for this narration result. [Owned-process cleanup](owned-process-cleanup.json)
records the listed app/service PIDs no longer alive.

## Why the earlier run was inconclusive

The retained [auto-backend log](orca-auto-no-keyboard.jsonl) and
[status](orca-auto-no-keyboard.status.json) show **zero keyboard events** despite
focused-leaf caret events. That run did not pass character/line narration.

The exact installed AT-SPI2 2.62.2 source selects its direct X11 device only when
`WAYLAND_DISPLAY` and both `ATSPI_USE_*_DEVICE` selectors are absent. Otherwise it
tries the accessibility-manager device and falls back to the legacy device if
that manager is unavailable. The private session retained `WAYLAND_DISPLAY`
although the test app uses X11. The old final status was captured after shutdown
and does not independently retain the live legacy/manager GType.

The explicit private `--keyboard-backend x11` option changes only Orca's child
environment after socket/bus/display/PID guards: it removes `WAYLAND_DISPLAY`
and the two selector variables, retaining the attested private `DISPLAY=:1`.
The successful status records actual **AtspiDeviceX11**, nonzero watcher IDs,
zero diagnostic errors and zero dropped diagnostic rows. It changes neither the
app/compositor environment nor Orca's navigation classification.

Source: GNOME's [AT-SPI2 2.62.2 release archive](https://download.gnome.org/sources/at-spi2-core/2.62/at-spi2-core-2.62.2.tar.xz),
`atspi/atspi-device.c`, `atspi_device_new_full`; archive SHA-256
`7ce81820ddf873b8d930177e0790f730f60d22d8e0acee9ba8f75d8202598de3`.
Installed Orca 51.2 `scripts/default.py` narrates recognized character/line
navigation causes and deliberately treats unknown-cause programmatic moves
differently. No fake cause, focus, utterance or protocol response was injected.

## Bridge regression evidence

The accompanying Release editor run passed **67/67** checks, including eleven
accessibility cases: actual handler scalar offsets/actions, preedit/stale-action
refusal, first-key text delta, focused-leaf navigation without false collapsed
selection events, multiline states, wrapped end-position line lookup,
document-line progress through empty/Unicode paragraphs, merged table headers
and actual positive/contained table-cell rectangles. These headless checks
support the implementation; the actual private Orca result above establishes
the native narration path. [The complete test log](editor-accessibility-motion-tests.log)
is preserved. The GTK fallback calibration control was prepared
but was not needed or executed.
