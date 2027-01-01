# FractalShark 0.546 — off-center camera-path probe (Round 2, Task A)

**Date:** Jan 1, 2027 (overnight session)
**Machine:** SCOTT-DESKTOP (RTX 4070, driver 621.47, Ryzen 9 9900X)
**Tool:** FractalSharkCli 0.546, installed OUTSIDE this repo at
`C:\Projects\FractalDive-tools\fractalshark-0.546`. Nothing from it is committed here.
**Work folder:** `...\fractalshark-0.546\work-camerapath` (batch file, logs, PNGs live there).

## Purpose

Round 1's smoke test was a fixed-center movie. This probe tests the actual
FractalDive workflow shape: a series of stills along an **off-center** zoom path
toward a clicked point, using the plan's center-the-click camera policy
(Astra review §5: `C(t) = C₁ + (C₀−C₁)·(S(t)−S₁)/(S₀−S₁)`, `S ∝ 1/zoom`).

## Camera path

- Start view C₀ = (−0.9, 0.28), zoom 20.
- Target point P (= final center C₁) = **(−0.743643887037151, 0.131825904205330)**,
  the well-known Seahorse Valley boundary location also used by the Round 1 smoke test.
- Final zoom 20,000. Seven stills, t = 0, 1/6, …, 1 (geometric in span).
- All stills: 1920×1080, iterations 768, antialiasing 1, algorithm `Gpu1x32`.

| # | center-x | center-y | zoom |
|---|---|---|---|
| 0 | −0.90000000000000002 | 0.28000000000000003 | 20 |
| 1 | −0.79298101235482388 | 0.17858124874879222 | 63.2455532 |
| 2 | −0.75913863697040629 | 0.14650982360840542 | 200 |
| 3 | −0.74843673820588874 | 0.13636794848328462 | 632.455532 |
| 4 | −0.74505250066744699 | 0.13316080596924595 | 2000 |
| 5 | −0.74398231079099519 | 0.13214661845673387 | 6324.55532 |
| 6 | −0.74364388703715101 | 0.13182590420533 | 20000 |

(Centers computed in double precision, printed G17. At zoom ≤ 2×10⁴ that is
more than sufficient; deep-zoom paths will need the high-precision camera math
specified in the plan.)

## Results

### Batch mode (one process, `FractalSharkCli --batch camerapath.batch`)

- **Total wall time: 1.362 s for all 7 stills.**
- Per-image internal times reported by the CLI (`cli_image_ms` / `overall_ms`):
  63/34, 135/28, 17/14, 133/28, 42/39, 194/88, 17/14 ms.
- Disk cost: 7 PNGs, **8,740,181 bytes total (≈ 8.34 MiB)**, sizes 0.53–2.46 MB.
- Batch format note: batch sections **require** an explicit `render-algorithm`
  (omitting it fails every image with "--render-algorithm is required"), unlike
  single renders which default to AutoSelect.

### Same stills as individual CLI invocations

- Wall time per still: 0.944, 1.064, 0.948, 1.068, 0.935, 1.054, 0.960 s —
  **total 6.973 s**. The render itself is tens of ms; ~0.9 s per invocation is
  process startup / GPU init.
- Output PNG sizes are **byte-size-identical** to the batch outputs, image by image.
- **Conclusion: batch mode is ~5.1× faster wall-clock than per-still processes,
  and the entire win is startup amortization.** For a movie-path workflow driven
  through this CLI, one batch (or the persistent `--server` mode) is mandatory;
  per-frame process spawns would waste ~0.9 s/frame.

### Reference-orbit reuse

- In the `Gpu1x32` batch, the CLI reports `ref_orbit_ms = 0` for every image
  (that algorithm is plain FP32; there is no reference orbit at these zooms).
- A second batch with a perturbation algorithm (`Gpu1x32PerturbedLAv2`,
  zooms 1e5 / 3e5 / 1e6 at the same center, iterations 4096) also reported
  `RefOrbit (ms) = 0`, `RefOrbit load/save (ms) = 0` for all three images
  (per-image `cli_image_ms` 74 / 68 / 289; batch wall 1.705 s).
- **Honest conclusion: no separate reference-orbit cost — and therefore no
  measurable cross-image reference reuse — is observable in batch mode at
  these settings.** The CLI does expose reference-orbit caching concepts
  (`--clear-reference-orbits`, the persistent server mode), but our batch
  evidence shows the observable batch advantage is startup amortization only.
  Any future export-engine evaluation should test the server mode at much
  deeper zooms before claiming reference reuse.

### Cancellation behaviour

Batch mode exposes no in-band cancel. Observed externally:

- Heavy renders on this machine finish fast (a `Cpu64PerturbedBLAV2HDR`
  render at zoom 1e8 / 16,384 iterations completed in < 8 s; an 8K
  `Cpu64` 100,000-iteration render completed in ~6 s), so several kill
  attempts found the process already done.
- A genuine mid-flight kill (8K Cpu64 job force-killed at ~3 s while
  running): **the in-flight PNG was simply absent — no partial or corrupt
  file — and all previously completed batch PNGs remained intact.**
- FractalShark writes output only on completion. Cancellation granularity
  through the CLI is therefore "lose the in-flight image only", which is
  acceptable for an export engine and unacceptable as an interactive
  renderer (no progressive feedback) — consistent with the plan's bias.

## Cameron-Smoke.mp4 frame sanity (numeric check)

Extracted frames 0, 74, 149 from the Round 1 `Cameron-Smoke.mp4` and compared
with FFmpeg SSIM and blend-difference luma means. **This is a numeric check,
not a human eyeball.**

| Pair | SSIM (All) | Mean abs. luma difference (YAVG of difference) |
|---|---|---|
| 0 ↔ 74 | 0.550 | 4.83 |
| 74 ↔ 149 | 0.474 | 17.21 |
| 0 ↔ 149 | 0.459 | 16.77 |

All pairs are clearly distinct (SSIM well below 1.0, non-trivial difference
energy) and the second half of the movie differs from the middle frame more
than the first half does — i.e. content keeps changing through the whole
clip, with no sign of frozen/duplicated segments at the sampled points.
Only 3 of 150 frames were sampled; this does not prove every frame is unique.

## Gaps

- Reference reuse at genuinely deep zooms (≥1e12) via the server mode was
  not measured; batch evidence at ≤1e6 shows none observable.
- Per-still timing inside batch mode relies on the CLI's own reported
  `cli_image_ms`; external wall time was measured for the batch as a whole.
- Nothing here measures Cameron's PC (RTX 2070-class, CC 7.5).
