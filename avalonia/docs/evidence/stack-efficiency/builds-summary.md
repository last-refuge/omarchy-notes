# Current-source stack build measurements

Status: **complete**. 132 successful command samples; four scheduler jobs.

Wall values are medians; ranges and n shown. Raw JSON retains exact CPU time, sampled tree RSS/PSS, individual-process peak RSS, commands and logs.

| Phase | Rust seconds (range; n) | C# seconds (range; n) | Rust/C# median |
|---|---:|---:|---:|
| dependency_restore_cold | 58.5796 (58.5796–58.5796; 1) | 5.8871 (5.8871–5.8871; 1) | 9.95× |
| release_clean_build | 237.0652 (231.0466–248.4020; 3) | 6.7764 (6.6773–6.7978; 3) | 34.98× |
| release_noop | 0.2606 (0.2535–0.3836; 5) | 0.9141 (0.8632–0.9256; 5) | 0.29× |
| release_app_edit | 1.1322 (0.9973–1.2277; 5) | 2.4466 (2.3490–2.6482; 5) | 0.46× |
| release_core_edit | 22.2147 (21.6371–23.1613; 5) | 2.0021 (1.9519–2.0131; 5) | 11.10× |
| dependency_restore_warm | — | 0.7303 (0.7197–0.7410; 2) | — |
| debug_restore | — | 0.7268 (0.7268–0.7268; 1) | — |
| debug_clean_build | 72.2930 (72.2930–72.2930; 1) | 6.7566 (6.7566–6.7566; 1) | 10.70× |
| debug_noop | 0.2399 (0.2325–0.2595; 5) | 0.9055 (0.8804–0.9428; 5) | 0.26× |
| debug_app_edit | 1.2612 (1.2343–1.3946; 5) | 2.4425 (2.3785–2.5825; 5) | 0.52× |
| debug_core_edit | 2.5347 (2.4869–2.5615; 5) | 1.9164 (1.8975–1.9589; 5) | 1.32× |
| test_restore | — | 1.1803 (1.1803–1.1803; 1) | — |
| test_first_compile_and_run | 4.8494 (4.8494–4.8494; 1) | 1.9889 (1.9889–1.9889; 1) | 2.44× |
| core_edit_test_loop | 0.4808 (0.4632–0.4846; 5) | 2.0869 (2.0208–2.1300; 5) | 0.23× |
| release_ui_setup | 0.2516 (0.2516–0.2516; 1) | 1.0248 (1.0248–1.0248; 1) | 0.25× |
| release_ui_edit | 9.6896 (9.2756–10.7493; 3) | 2.4710 (2.4358–2.5135; 3) | 3.92× |
| debug_ui_setup | 2.7234 (2.7234–2.7234; 1) | 0.9325 (0.9325–0.9325; 1) | 2.92× |
| debug_ui_edit | 2.2678 (2.2191–2.2981; 3) | 2.4916 (2.4310–2.5345; 3) | 0.91× |
| feedback_setup_build | 2.1435 (2.1435–2.1435; 1) | 2.7537 (2.7537–2.7537; 1) | 0.78× |
| compiler_error_feedback | 0.3149 (0.3099–0.3456; 5) | 2.1250 (2.0899–2.1779; 5) | 0.15× |
| cargo_check_initial_setup | 40.0242 (40.0242–40.0242; 1) | — | — |
| cargo_check_app_edit | 0.3133 (0.3014–0.3259; 5) | — | — |
| cargo_check_ui_edit | 0.6792 (0.6709–0.6943; 3) | — | — |
| roslyn_server_warmup | — | 2.4616 (2.4616–2.4616; 1) | — |
| roslyn_server_noop | — | 0.8839 (0.8731–0.9076; 5) | — |
| roslyn_server_app_edit | — | 2.0008 (1.7737–2.9482; 5) | — |
| roslyn_server_core_edit | — | 1.2201 (1.1653–1.2885; 5) | — |
| roslyn_server_ui_edit | — | 1.5722 (1.5426–1.6500; 3) | — |

Release clean builds use independent empty output directories, shared dependency caches after the first cold restore. Debug has one initial dependency-warm clean sample, followed by repeated edited/no-op loops. All code mutations occur in disposable copies. Installed SDK/compiler downloads, OS page cache clearing and security audits are excluded. NuGet contains precompiled framework packages; GPUI dependencies build from source. Default optimization/debug/incremental settings differ and are retained.

Memory: exact wait4 maximum individual process RSS is distinct from sampled aggregate descendant RSS/PSS. RSS double counts shared pages. Peaks are sampled lower bounds; short-lived peaks may be missed. Collector CPU overhead and sampling intervals are reported per phase. Cold Rust dependency restore used the original host-wide50ms collector; first Rust compilation used descendant RSS50ms/PSS500ms; subsequent commands use descendant RSS250ms/PSS1000ms to reduce observer overhead. The machine has spare cores beyond the four-job build bound, but no zero-impact observer claim is made.

Original Rust source/output/live-profile metadata unchanged: **True**.
