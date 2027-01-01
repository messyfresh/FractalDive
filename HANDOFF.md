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
