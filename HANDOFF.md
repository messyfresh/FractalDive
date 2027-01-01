# FractalDive — Build Log (HANDOFF)

Running log of the build, round by round. Each entry records what was done, the evidence for it, and honest gaps. Newest entries at the bottom of each round section.

## Decisions (settled — do not relitigate)

- **Name:** FractalDive. Repo: `messyfresh/FractalDive` (public).
- **Platform:** Native Windows x64 app. C# / .NET 10, Avalonia UI. No web version, no wrapper.
- **License (our code):** MIT, Copyright 2027 Carlton Scott Nix. (Scott's decision, Jan 1, 2027.)
- **Engine:** Not yet committed. FractalShark 0.546 (GPLv3, upstream C++/CUDA) is benchmarked first as evidence; **no FractalShark code or binaries may enter this repo** unless a later engine gate explicitly accepts the GPL consequences. Custom-engine candidates: ComputeSharp vs. hand-written HLSL via Vortice/D3D12, decided by a Round 2 bake-off.
- **Equation Lab:** In the first release, but built in Round 6, after the core explore → movie workflow. Separate mode, separate camera/history, depth-capped, last-good view retained on failure.
- **Video:** Offline frame-by-frame rendering only in v1 (no live capture). 1080p30 H.264 MP4 default; FFmpeg + NVENC first, libx264 fallback.
- **Never-lose-your-place is v1, not polish:** continuous autosave (SQLite, coordinates as exact decimal TEXT), restore on launch, history filmstrip, undo/redo, Back/Forward mouse buttons mapped to Undo/Redo inside the app.
- **Reset View is a NORMAL, visible, one-click button** (Scott decision, Jan 1, 2027, 02:17 CST; Round 3 scope). Scott clarified Cameron is NOT accidentally clicking reset, and reset is genuinely useful when zoomed deep. It needs no hold-to-activate and no burying in menus, because reset is fully reversible via Undo/history and autosave. Only true deletion (e.g. deleting a saved spot) keeps a confirmation. **This supersedes any "defanged reset / hold-to-reset" language in the earlier brief and plan.**
- **Execution go-ahead:** On Jan 1, 2027 at 02:17 CST, Scott gave explicit plain-words approval ("Yes to both — proceed with the repo work and the FractalShark benchmark") for (1) processing this cloned repository on SCOTT-DESKTOP (git/dotnet inside it) and (2) downloading, extracting, and running the FractalShark 0.546 release binary for the Round 1 benchmark, after a prior build attempt was stopped by an execution-risk check.

## Round 0 — Repo & skeleton

**Date:** Jan 1, 2027 (overnight session)
**Machine:** SCOTT-DESKTOP (build/test bench)

### Done
- Public repo `messyfresh/FractalDive` created (initial commit `c4d0804`, README only) and cloned to `C:\Projects\FractalDive`.
- Added `LICENSE` (MIT), expanded sanitized `README.md`, `.gitignore` (standard Visual Studio/.NET), and this `HANDOFF.md`.
- Solution skeleton scaffolded: `FractalDive.sln` with `src/FractalDive.App` (Avalonia desktop), `src/FractalDive.Core` (class library), `tests/FractalDive.Tests` (xUnit). Target framework: net10.0.

### Evidence
- `dotnet build FractalDive.sln` on SCOTT-DESKTOP (.NET SDK 10.0.405): **Build succeeded, 0 Warning(s), 0 Error(s)**. All three projects produced output (App, Core, Tests).
- `dotnet test`: **Passed — 1/1** (template test).
- Commits: `39aaccf` "Add MIT license, README, gitignore, and build log" (4 files); `eb1a5fb` "Scaffold solution: Avalonia app, core library, test project" (16 files). On top of initial commit `c4d0804`.
- Push: **succeeded** — `c4d0804..eb1a5fb main -> main` on origin. Note: the first push attempt over HTTPS failed (no non-interactive credential: "could not read Username for 'https://github.com'"), so the remote was switched to SSH (`git@github.com:messyfresh/FractalDive.git`), which authenticated as messyfresh and pushed cleanly.

### Gaps
- The Avalonia MVVM template defaulted to net11.0 / Avalonia 12.2.2, which SDK 10 cannot build. The App project was recreated with `-f net10.0` (Avalonia 11.x line). Worth remembering for future template use on this machine.
- The app has not been launched interactively yet (skeleton only; GUI launch verification belongs to Round 3).
- HTTPS git credentials on this desktop remain unconfigured; SSH remote is the working path.

## Round 1 — FractalShark 0.546 benchmark (Phase 0a)

**Date:** Jan 1, 2027 (overnight session)
**Rule:** FractalShark is installed OUTSIDE this repo, at `C:\Projects\FractalDive-tools\fractalshark-0.546`. Nothing from it is committed here. Results are recorded in `docs/benchmarks/fractalshark-0.546-smoke.md`.

### Evidence and gaps
- Full write-up: `docs/benchmarks/fractalshark-0.546-smoke.md`. Headline numbers (SCOTT-DESKTOP bench: RTX 4070, driver 621.47, Ryzen 9 9900X):
  - Release asset `FractalShark-0.546.zip`, 470,411,790 bytes, downloaded and extracted outside the repo.
  - Movie render: exit 0, **150 frames in 18.7 s**, 108.2 MiB of PNGs on disk.
  - Backend: AutoSelect engages the CUDA GPU on this machine (still render with identical parameters logs `Using "Gpu1x32"`; `--no-gpu` logs `Using "Cpu64"`). The movie log itself does not print the chosen algorithm — see the benchmark doc for the exact evidence chain.
  - Encode: `h264_nvenc` (p5, cq 18), **150 frames in 1.69 s**; ffprobe validates the MP4 completely: h264, 1920×1080, yuv420p, 30/1 fps, 150 frames, 5.000 s, 13,600,514 bytes. First/middle/last frames are all distinct, and the deepest movie frame is byte-identical to an independently rendered GPU still of the same view.
  - One deviation from Astra's script: his `%020d.png` image2 pattern fails on this FFmpeg build ("no file … in the range 0-4"); a generated ffconcat list + `-fps_mode passthrough` was used instead, changing only the input method. Details and failed intermediate attempts are in the benchmark doc.
- Gaps: the off-center batch-of-stills camera-path probe was not run this round (carries to Round 2 gate work); the MP4 has not been eyeballed or KineMaster-tested yet (needs Cameron's editing device); nothing here measures Cameron's PC or deep (10¹⁰⁰-class) performance.

**G1 ratification (Scout, Jan 1, 2027):** Scout independently verified the Round 2 commits on GitHub (3b165d5 and ancestors) and RATIFIES Gate G1 as decided below: interactive engine = ComputeSharp, presentation = staged copy (readback -> WriteableBitmap), export engine = the same custom renderer, FractalShark NOT integrated. Round 3 proceeds on that basis.
## Round 2 â€” Phase 0b spikes and the engine gate

**Date:** Jan 1, 2027 (overnight session)
**Machine:** SCOTT-DESKTOP (build/test bench)

### Task A â€” FractalShark off-center camera-path probe (carried over from Round 1)

- Full write-up: `docs/benchmarks/fractalshark-camerapath.md`.
- 7 stills along an off-center path from (âˆ’0.9, 0.28) @ zoom 20 to the Seahorse Valley point (âˆ’0.743643887037151, 0.131825904205330) @ zoom 20000 (center-the-click interpolation), 1920Ã—1080, iter 768, Gpu1x32.
- Batch mode: **1.362 s wall for all 7** (per-image internal render 14â€“194 ms); disk 8,740,181 bytes. Same stills as individual processes: 6.973 s total (~0.9 s/process startup) with byte-size-identical outputs â€” **the batch win is startup amortization (~5.1Ã—), not reference reuse.**
- Reference reuse: `ref_orbit_ms = 0` for every image in both the Gpu1x32 batch and a Gpu1x32PerturbedLAv2 batch (zooms 1e5â€“1e6). No cross-image reference reuse was observable in batch mode at these settings; server-mode reuse at â‰¥1e12 remains unmeasured.
- Cancellation: no in-band cancel in batch mode. A mid-flight force-kill (~3 s into an 8K render) left **no partial/corrupt PNG**; previously completed outputs were intact. Output is written only on completion.
- Cameron-Smoke.mp4 numeric frame check (frames 0/74/149): SSIM 0.550 / 0.474 / 0.459 and mean abs. luma differences 4.83 / 17.21 / 16.77 â€” frames distinct and changing throughout; numeric check only, not a human eyeball, 3 of 150 frames sampled.

### Task B â€” Recovery spike: SQLite scene store (FractalDive.Core)

- Implemented `SceneStore` in `src/FractalDive.Core/SceneStore.cs`: SQLite via Microsoft.Data.Sqlite, `journal_mode=WAL`, `synchronous=FULL`. A scene is an immutable snapshot row (center X/Y and horizontal span as **decimal TEXT**, plus zoom, fractal id, palette id, iteration policy, scene version); the session pointer moves in the **same transaction** as the snapshot insert. Preferences (e.g. wheel factor) live in a separate `preferences` table, outside the scene/history chain.
- Crash helper: `tools/SceneStoreCrashWriter` (in the solution, not product code) commits scene A, then opens a raw transaction inserting scene B + pointer move and never commits; the test kills the process mid-transaction.
- **Tests: 5/5 pass** (`dotnet test`, ~0.4 s): (1) 10^100-class location (120-significant-digit center components, span â‰ˆ1.2Ã—10^-100) round-trips with exact string equality, and journal mode is WAL; (2) reopen preserves the committed scene; (3) process killed mid-transaction â†’ store returns A intact (genuine process kill, not a transaction-level simulation); (4) preferences persist independently and never create scene entries.
- Two bugs were found and fixed during the spike: SQLite rejects `INSERTâ€¦SELECTâ€¦ON CONFLICT` without a WHERE clause (writer now does a two-step id lookup + parameterized upsert), and the first crash test deadlocked on a synchronous stderr read of the still-running child (now event-based capture).
- Package note: Microsoft.Data.Sqlite is pinned at **11.0.1** on a net10.0 target. The 10.0.x line (10.0.0â€“10.0.2) transitively pulls SQLitePCLRaw.lib.e_sqlite3 2.1.11, which carries high-severity advisory GHSA-2m69-gcr7-jv3q (NU1903); 11.0.1 clears it and builds/tests clean. Round 3 should re-check for a patched 10.0.x and re-pin if one appears.
- Gate: **PASS** â€” all Task B tests green, `dotnet build` 0 errors.

### Task D â€” Avalonia presentation spike

- Spike: `spikes/PresentationSpike` (Avalonia 12.2.2, throwaway, separate from the main solution). Full write-up: `docs/benchmarks/avalonia-presentation.md`.
- **GPU interop is SUPPORTED on this machine**: `TryGetCompositionGpuInterop()` returned a live instance (DeviceLuid 0x185C4, IsLost=False). But it is **D3D11-flavoured**: D3D11 shared-handle textures import with KeyedMutex sync; Vulkan/D3D12 handle types report no synchronization support. A D3D12 renderer would need one extra GPU-side copy into a D3D11 shared texture to use it.
- **Fallback (staged copy) measured**: WriteableBitmap 1920Ã—1080 fill (lock + copy of an 8.29 MB frame) median **0.12 ms** over 30 frames â€” CPU cost negligible. GPU readback cost is inside the Task C frame times.
- **Round 3 presentation plan: staged copy (readback â†’ WriteableBitmap) for v1**; D3D11 shared-texture interop kept as a known-available optimization.

### Task C â€” Perturbation kernel bake-off (Codex implemented, coordinator verified)

- Codex implemented both spikes under `spikes/` (shared double-double reference-orbit + System.Decimal checker via linked files; separate `PerturbationSpike.sln`, net10.0-windows): ComputeSharp 3.2.0 and Vortice.Direct3D12 3.9.0 + hand-written HLSL. Evidence: `spikes/RESULTS.md`, `spikes/README.md`.
- Headline runs (coordinator independently reproduced after a fresh Release rebuild): correctness 600/600 samples matched for BOTH backends at the specified 1e12 view; latency incl. readback â€” ComputeSharp median 3127.4 ms, Vortice 3124.6 ms (0.09% apart).
- **Coverage caveat found in verification:** the specified view is all-interior (every pixel count=1500), so the headline run exercises no escapes. Coordinator supplementary runs (scratch copy outside the repo, repo constants untouched, checker instrumented for escaped-sample counts): span 3e-3 â†’ 600 escaped, 0 mismatches; 3e-6 â†’ 214 escaped, 1 mismatch identical in both backends (pixel (416,135): GPU 704 vs oracle 705 â€” escape-threshold graze, the pre-declared explained boundary case); 3e-9 â†’ 591 escaped, 0 mismatches. At 3e-9 the pixel pitch (â‰ˆ1.6e-12) is far below FP32 resolution, so exact matches prove genuine FP64 perturbation â€” including that ComputeSharp 3.2.0's FP64 support is real.
- FP64 cost reality: ~3.1 s per 1080p frame worst-case (all-interior, 1500 iterations, consumer FP64 1/64 rate). The FP64 kernel is the correctness baseline; the interactive path needs the FP32/rescaled fast path + progressive refinement (Astra Â§4) in later rounds.

### GATE G1 â€” Engine decision (recorded in docs/decisions/G1-engine.md)

- **Interactive engine: ComputeSharp.** Correctness gate passed by both; latency is a tie (0.09% << the pre-registered 25% band); tie-break on integration/maintainability goes to ComputeSharp (C#-native; Task D's presentation is a staged copy either way, so Vortice's low-level control buys nothing).
- **Presentation: staged copy (readback â†’ WriteableBitmap) for v1**; D3D11 shared-texture interop documented as available if ever needed.
- **Export engine: the same custom renderer.** FractalShark is NOT integrated; any future integration is **REQUIRES SCOTT â€” GPLv3 decision**.
