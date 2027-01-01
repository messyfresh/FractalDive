# FractalDive

A GPU deep-zoom fractal explorer for Windows — perturbation-theory rendering, zoom videos, and a place you can never lose.

FractalDive is a native Windows desktop app for exploring the Mandelbrot set (and, in time, its relatives) far beyond the depth that ordinary floating-point rendering can reach, and for turning a dive into a clean zoom video. It is built for my son, who loves fractals and makes videos of his dives — and who was tired of slow websites that lose his place when he clicks the wrong thing.

## What it will do

- **Explore on the GPU.** Drag to pan, scroll to zoom at the cursor, with an adjustable mouse-wheel zoom rate. Progressive rendering: an instant preview while you move, refined when you stop.
- **Go deep.** Perturbation-theory rendering with a high-precision reference orbit, targeting verified zooms from 1× past 10¹⁰⁰, with rebasing and (later) bivariate linear approximation for speed.
- **Never lose your place.** Your current view is saved automatically and continuously — close the app, crash it, reboot: you come back to exactly where you left off. Undo/redo, a recent-places strip, and named saved spots are built in from the start, not bolted on.
- **Make a movie.** Pick a point, choose a duration, and FractalDive renders a smooth exponential-zoom video frame by frame and encodes it to an H.264 MP4 (1080p30 by default) ready to edit anywhere.
- **Experiment.** A separate Equation Lab mode (arriving in the first release) lets you type your own iteration formulas with its own camera and history, and keeps your last good picture on screen if a formula doesn't work out.

## Status

In active development. The build is proceeding in rounds — see [HANDOFF.md](HANDOFF.md) for the running build log with evidence for each round, and `docs/benchmarks/` for measured results that drive the engine decisions.

Current state: solution skeleton builds; renderer engine selection is being benchmarked before the numerical core is committed.

## Tech

- C# / .NET 10, Avalonia UI, Windows x64
- GPU compute rendering (Direct3D 12 / HLSL; ComputeSharp vs. hand-written HLSL is being decided by benchmark)
- High-precision reference orbits (MPFR via a narrow native interface)
- Scene/state persistence in SQLite with coordinates stored as exact decimal text
- Video encode via FFmpeg (NVENC H.264, with a software fallback)

## Build

Requires the .NET 10 SDK on Windows.

```powershell
dotnet build FractalDive.sln
dotnet run --project src/FractalDive.App
dotnet test
```

## License

MIT — see [LICENSE](LICENSE).

Third-party tools used during development and evaluation (for example FFmpeg, and the FractalShark renderer used as a benchmark reference) are separate upstream projects with their own licenses; none of their code is included in this repository.
