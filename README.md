# FractalDive

A GPU deep-zoom fractal explorer for Windows — perturbation-theory rendering, zoom videos, and a place you can never lose.

FractalDive is a native Windows desktop app for exploring the Mandelbrot set and its relatives far beyond the depth that ordinary floating-point rendering can reach, and for turning a dive into a clean zoom video. It is built for my son, who loves fractals and makes videos of his dives — and who was tired of slow websites that lose his place when he clicks the wrong thing.

## What it does

- **Explore on the GPU.** Drag to pan, scroll to zoom at the cursor, with an adjustable mouse-wheel zoom rate. Progressive rendering: an instant preview while you move, refined when you stop.
- **Go deep.** All five families use perturbation rendering with FP64 and double-double tiers: Mandelbrot, Tricorn, and Multibrot z^3 / z^4 are verified against a high-precision oracle to zoom 1e100 (span 3.5e-100). Burning Ship — whose abs() folds defeat naive perturbation — uses a fold-aware perturbation that tracks the folds' signs per step; it is verified *exact* against two independent oracles on fold-straddling scenes down to span 1e-50 (camera floor 1e-51), and it is displayed right side up, the way virtually all published Burning Ship images are oriented (pre-v1.2.0 saved Burning Ship places now show the same spot right side up, mirrored vertically). The renderer picks from direct FP32/FP64, a rescaled-FP32 preview, and FP64 or double-double perturbation finals. Bivariate linear approximation (BLA) is not implemented yet — it is a possible future speedup.
- **Never lose your place.** Your current view autosaves continuously to `%LocalAppData%\FractalDive\state.db` (SQLite, with coordinates stored as exact decimal text) and restores exactly on launch. Undo/redo, a recent-places filmstrip, and named saved spots are built in. The Back/Forward mouse buttons act as Undo/Redo. Reset View is a normal button and is reversible via Undo. An automatic portable backup is written to `%USERPROFILE%\Documents\FractalDive\state-backup.db`.
- **Color it your way.** Five palettes, switchable instantly (recoloring uses the finished picture data, never a re-render). An **Inside color** switch next to the palettes makes the inside of the set black (the classic look) or white; the choice applies everywhere — the explorer, the Equation Lab, saved-spot pictures, and recorded movies — and is remembered between visits without ever touching your saved places.
- **Make a movie.** FractalDive renders a zoom video offline, frame by frame, and encodes it with FFmpeg to an H.264 MP4 (1080p30 by default), using NVENC when available and falling back to libx264 software encoding. Progress is shown with a big Cancel button. Files land in `%USERPROFILE%\Videos\FractalDive\` with a per-movie `.log.txt` next to each movie. Two ways in: zoom from Home to where you are now, or pick a point.
- **Experiment in the Equation Lab.** Type your own equation — variables `z` and `c`, constants `i`, `pi`, `e`, `+ - * / ^` with integer powers, and `conj(...)` and `fold(...)` — and press Try It to apply it. Errors are explained in friendly plain language, and the last good picture stays on screen if an equation fails. The Lab keeps completely separate state from the main explorer.

## Status

First release complete. The deep-zoom ladder is verified (see [HANDOFF.md](HANDOFF.md) for the round-by-round build log with evidence for each round).

## Tech

- C# / .NET 10, Avalonia UI, Windows x64
- GPU compute rendering with ComputeSharp on Direct3D 12
- Homegrown arbitrary-precision math (`BigFloat`) in the Core library — no MPFR
- Scene/state persistence in SQLite with coordinates stored as exact decimal text
- Video encode via external FFmpeg (NVENC H.264, with libx264 software fallback)

## Run it / Build it

**Run the published build.** After publishing, run `dist\FractalDive\FractalDive.App.exe` in this repo. Or unzip the release zip anywhere and double-click `FractalDive.App.exe`. (On the family desktop there is also a "FractalDive" shortcut on the Desktop.)

**Publish command:**

```powershell
dotnet publish src/FractalDive.App -c Release -r win-x64 --self-contained -o dist\FractalDive
```

**Build from source.** Needs the .NET 10 SDK on Windows:

```powershell
dotnet build FractalDive.sln
dotnet test
dotnet run --project src/FractalDive.App
```

**Where things live:**

- Movies: `%USERPROFILE%\Videos\FractalDive\` (with a `.log.txt` beside each movie)
- State: `%LocalAppData%\FractalDive\state.db`
- Backup: `%USERPROFILE%\Documents\FractalDive\state-backup.db`

**FFmpeg** is external — it is not bundled and not in this repo, and it is needed only for movies. The app looks next to the app first, then `C:\FFMPEG\bin`, then the system PATH. If FFmpeg is missing, the app explains that in plain language, and exploring still works.

**Installing on another PC** (for example a kid's gaming PC): copy the published `dist\FractalDive` folder (or the zip) to that PC and double-click the exe — no installer, no Store, no admin rights. It needs a DirectX 12 GPU; an NVIDIA RTX 20-series or newer is recommended for deep-zoom speed (any DX12 GPU works). Movie encoding uses NVENC when an NVIDIA card is present and falls back to software encoding otherwise. Install FFmpeg on that PC only if movies are wanted there.

## Install / Update / Uninstall

- **Install:** Download `FractalDiveApp-win-Setup.exe` from the latest release at https://github.com/messyfresh/FractalDive/releases and run it. It installs just for your user (no admin password needed), and creates Desktop and Start Menu shortcuts. The installer is not code-signed yet, so Windows SmartScreen may warn the first time — choose "More info" then "Run anyway". A portable build (`FractalDiveApp-win-Portable.zip`) is on the same release page if you don't want to install.
- **Update:** Open FractalDive and click "Check for updates". If a newer version exists on GitHub, the app shows it and offers "Update Now" — one click downloads the update, installs it, and restarts FractalDive into the new version. Saved places, history, and settings are stored separately (in `%LocalAppData%\FractalDive`) and are always kept across updates.
- **Uninstall:** Windows Settings → Apps → find "FractalDive" → Uninstall. That removes the program and its shortcuts. Saved places and settings in `%LocalAppData%\FractalDive` are kept on purpose; delete that folder by hand if you want everything gone.
- **FFmpeg** is only needed for making movies; exploring fractals works without it (see the FFmpeg note above for how the app finds it).

## License

MIT — see [LICENSE](LICENSE).

Third-party tools used during development and evaluation (for example FFmpeg, and the FractalShark renderer used as a benchmark reference) are separate upstream projects with their own licenses; none of their code is included in this repository.
