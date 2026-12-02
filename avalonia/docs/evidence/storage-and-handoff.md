# C# storage, ownership and handoff checks

These checks use the Avalonia parity worktree and synthetic profiles under `avalonia/.cache`. No Rust source, target, installed app or user library was modified or built. Child processes were addressed by their exact returned PID. No real desktop input, clipboard access or audio was used.

## Passed

- Core: **25 tests passed**, 0.7095 s (`avalonia/.cache/core-storage-parity-tests.log`). Added descendant-folder deletion receipts, stale revision refusal without partial mutation, trigger-induced transaction rollback, real SQLite page-limit exhaustion, staged backup cancellation, late-publication completion and canonical owner aliases.
- Actual headless MainWindow acknowledgement/handoff: **3 passed** together with **4 transfer/IPC tests**, 1.6444 s (`avalonia/.cache/ack-transfer-final-tests.log`). New typing during an older save remains dirty until its own acknowledgement. Quick handoff preserves the actual editor object, selection and Undo history; subsequent editing/Undo/Redo saves through the destination owner and survives reopen. The visible checked deletion Undo restores the exact note.
- Owned process/storage faults: **16 checks passed**, recorded with binary/Core/source hashes and exact scratch location in [process-storage-faults.json](process-storage-faults.json). SIGKILL after acknowledged commits survives WAL recovery. SIGKILL before COMMIT leaves no partial note or derived indexes. Backup and restore interrupted before publication do not create completed destinations; interruption after publication leaves valid, inspectable completed output. Real permission denial preserves the source. Three simultaneous clients wait for definitive owner startup and receive one durable capture. A disconnected reply followed by read-only status/retry does not duplicate capture. An unverifiable endpoint receives zero payload bytes; cleanup preserves a replaced regular file.

## Failed, then corrected

The first process suite found that `.NET Socket.Dispose` unlinked its bound Unix pathname before the server's inode check could preserve a replacement file. [The failed report is retained](process-storage-faults-failed-cleanup.json). Linux server binding now uses a native descriptor wrapped by Socket, leaving pathname cleanup solely to the explicit inode/device/owner/mode comparison. The final 16-check run includes and passes the original replacement-file oracle.

The rapid-NewNote checkpoint initially failed: an older asynchronous OpenNoteCore completion could replace the newly installed draft while its first commit was blocked. The failing logs remain `avalonia/.cache/ack-new-note-{layout,state,clean}-tests.log`. The controller now invalidates stale open completions with navigation generations. The original active-ID, editor-identity, old-note preservation and new-text persistence assertions pass (`avalonia/.cache/ack-new-note-navigation-tests.log`, 1 test, 1.3486 s). No oracle was waived.

The full **App project passes 27/27**, 2.5264 s (`avalonia/.cache/app-parity-final-tests.log`), including all four acknowledgement/handoff/deletion/NewNote regressions. This supersedes the earlier focused App run. Tested Debug app SHA-256: `37c123b9d77a2153a9e713e895df7fc96ef28d13828e57be02109f6626f3afee`, written 2026-12-02 13:13:12.823 -0700. Process-fault binary hashes remain separately recorded for their earlier exact run; subsequent GUI fixes do not change that tested Core/IPC implementation.

## Limits

SQLite page exhaustion is genuine `SQLITE_FULL`, not proof of actual filesystem exhaustion. No full host filesystem was filled. Interrupted operations can leave unadvertised `.partial` scratch directories after SIGKILL; no completed output is published early. Power loss, filesystem-specific durability and native GUI launch/input checks remain separate checks. Native Main/Quick acknowledgements and IME are parent-owned. New tests require no broad Rust rerun.

## Reproduction

From the repository root, use `avalonia/scripts/dotnet` to test Core and the App filter `FullyQualifiedName~AckAndHandoffTests|FullyQualifiedName~TransferTests`. Build `tests/OmarchyNotes.FaultHost/OmarchyNotes.FaultHost.csproj` with the wrapper, then run `python3 avalonia/tests/check_process_storage.py`. Test-host loopback and private Unix sockets require local socket permission. The last host build had no C# errors; NuGet vulnerability metadata lookup was denied by sandbox networking (`NU1900`), so that run is not a vulnerability-audit success.
