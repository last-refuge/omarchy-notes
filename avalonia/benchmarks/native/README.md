# Private native interoperability checks

The main controller owns all GUI actions and service starts. These helpers do
not send input. Run them in the same host permission context as the owned
`native_session.py`; a sandbox-only `/proc` view cannot establish that a native
process has exited. No live profile or host bus/display is accepted.

## One private desktop, two automation routes

```sh
python3 avalonia/tests/native_session.py --dual-drivers --output NEW_ARTIFACT_DIRECTORY
```

The supervisor records and closes both drivers, with cursor overlays disabled
via `--no-overlay`. `native_call.py` defaults to
the private X11 driver for Avalonia/GTK; `--wayland` uses the private Wayland
driver for the copied frozen Rust binary. Every call checks the compositor and
driver socket peer PID/UID. Use fresh exact PID/window tokens through the Cua
Driver skill; the controller remains the only input source. Keep audio disabled.

## Actual Rust and Avalonia rich clipboard

Using the new `session.json` as `SESSION`, run:

```sh
python3 avalonia/benchmarks/native/private_clipboard.py --session-file SESSION prepare
```

This creates four synthetic libraries below the owned scratch root and prints
their paths/note IDs. Source notes contain bold/italic text, a link, a checked
item, a merged table, unknown attributes, an image and a PDF attachment. Targets
start with one blank note and no registered/copied blobs or attachments. The
checked-in compatibility fixture is read only.
Each source gets a different visible nonce and its own expected document, so a
missed copy cannot reuse the opposite app's previous offer and pass. For an old
prepared session where only Avalonia-source has been opened, the controller may
run `seed-rust-nonce` before opening Rust-source. That command refuses a changed
or WAL-open Rust source, updates only that unopened source, and leaves the
Avalonia library read only. It writes separate expected-source paths for both.

The controller launches the copied Rust binary and current Avalonia candidate
with explicit source/target `--data-dir` and `--note` values. In each direction:

1. Focus the source editor, select all and copy through the actual app.
2. While that exact source PID remains focused, run `snapshot --allowed-pid PID`.
   The helper reads only the attested private Wayland selection, including the
   XWayland bridge, and requires the actual
   `application/x-omarchy-notes-fragment+json` offer. It validates the exact
   selected fixture, bounded bundle and SHA-256 bytes; it never writes clipboard
   contents. The snapshot path is printed.
3. Focus the destination editor, paste through the actual app, then save/wait for
   its successful save boundary.
4. Run `verify --snapshot SNAPSHOT_JSON --library TARGET_LIBRARY --note TARGET_ID`.
   It polls the private committed SQLite body, compares all block/span/table
   semantics and unknown attributes while ignoring regenerated block IDs,
   verifies destination media bytes, and requires fresh attachment identities.

Repeat Rust-source → Avalonia-target and Avalonia-source → Rust-target. A schema
fixture/unit test or a MIME-list observation alone is not this end-to-end proof.
The verifier deliberately reports extra paragraph/format differences; it does
not silently reduce the result to plain text.

## Frozen Rust X11 UI with a private rich clipboard fd

The frozen Wayland client requires `WAYLAND_DISPLAY` or `WAYLAND_SOCKET`; it does
not default to `wayland-0`. A socket alias by itself cannot enable rich clipboard
when both variables are absent. That earlier alias-only/plain-text attempt stays
recorded as a failed interoperability run; no old receipt is reclassified.

When native Wayland window attestation is unavailable, the frozen executable's
existing X11 support can be exercised without modifying Rust. The helper defaults
to a plan and performs no connections or launch until the controller adds `--run`:

```sh
python3 avalonia/benchmarks/native/private_rust_launch.py \
  --session-file SESSION --library PREPARED_RUST_LIBRARY --note PREPARED_NOTE_UUID
# Only in the coordinated native slot:
python3 avalonia/benchmarks/native/private_rust_launch.py --run \
  --session-file SESSION --library PREPARED_RUST_LIBRARY --note PREPARED_NOTE_UUID
```

It requires the copied reference under Avalonia artifacts, exact revision
`248c22716dd0cf6fdf0940e8fc0b68b254821aa9` and frozen binary SHA-256
`7ccc40b5786e58689562870b842c5ae418f0d50e6a2ddc4f0e7b8f6efa6c2c0a`.
The prepared library/note, private session bus/compositor peers and current UID
are checked. It refuses a profile with an existing app owner, preventing an
instance-forwarding launch from being mistaken for a new owned process.

The helper connects to the attested compositor socket and passes only that fd
through `WAYLAND_SOCKET` using `pass_fds`, with `WAYLAND_DISPLAY` unset and the
private `DISPLAY` retained. Rust initializes/waits for its rich clipboard before
creating GPUI; the clipboard consumes the fd and removes `WAYLAND_SOCKET`, then
GPUI selects X11. A ready receipt requires an actual matching XWayland client,
records PID/starttime/hash/peer identity and states the mixed-backend route.
No source patch or host setting is involved.

Keep the foreground supervisor process handle. The controller owns all GUI input
and should save, then close the exact app normally. If the supervisor is stopped,
it terminates the owned app child's private process group, reaps that child and
writes a cleanup receipt; it
never signals by process name. Launch readiness is not a clipboard pass: use the
strict snapshot/paste verification above. The current controller proved the fd
route separately; this reproducibility helper was syntax/pure-tested without
launching another app.

## Actual FileChooser portal

The installed services are xdg-desktop-portal 1.22.1 and GTK backend 1.15.3. The
private desktop initially registers only its accessibility service. Direct GTK
fallback is distinct from a brokered portal request.

```sh
python3 avalonia/benchmarks/native/private_portal.py --session-file SESSION prepare
# Controller starts this foreground supervisor and retains its process handle:
python3 avalonia/benchmarks/native/private_portal.py --session-file SESSION run --seconds 600
```

Preparation writes only private `portals.conf`: `default=none` and
`org.freedesktop.impl.portal.FileChooser=gtk`. The supervisor starts and owns the
two foreground services, verifies their private-bus unique names/PIDs and the
FileChooser interface, and prints `ready.json`. It uses no replacement flag,
systemd activation or host configuration. All owned services close on timeout,
SIGTERM or a `STOP` file in the printed portal directory. Start the portal before
launching the apps or opening their first picker, to avoid cached fallback.

The controller then starts the observer before invoking the app's import/export
picker:

```sh
python3 avalonia/benchmarks/native/private_portal.py --session-file SESSION monitor \
  --portal-ready READY_JSON --allowed-pid APP_PID --seconds 180
```

It observes, without making a picker request, the owned app's real
`org.freedesktop.portal.FileChooser` call, the matching GTK portal backend call,
and the matching `Request.Response`. A success must return a local URI inside
the owned scratch/artifact roots. `--expect cancel` requires the actual cancel
response. The controller targets the GTK backend's exact PID/window and selects
only synthetic paths. Verify import/save/publication bytes separately; a portal
selection is not proof that the application published a file.
The D-Bus worker filter only copies/enqueues bounded messages. Caller identity
queries, request correlation and file logging run on the GLib main loop, so the
observer does not block the shared D-Bus I/O worker.

Backend selection follows the official [portal configuration contract](https://flatpak.github.io/xdg-desktop-portal/docs/portals.conf.html).
The observer checks the official [FileChooser request/response protocol](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.FileChooser.html).
These are workflow checks, not approval of an unrelated host permission prompt.
