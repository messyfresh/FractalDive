# Codex brief — Round 2 Task C: perturbation kernel bake-off (SPIKES)

You are implementing two throwaway SPIKE renderers in this repo, under `spikes/`
only. They exist to produce correctness + latency evidence for an engine
decision. They are NOT product code. Do not modify anything outside `spikes/`.
Do not add the spike projects to `FractalDive.sln` — create a separate
`spikes/PerturbationSpike.sln`.

## The algorithm (identical in both spikes — this is the whole point)

FP64 perturbation rendering of z² + c (Heiland-Allen formulation):

- Reference orbit: computed on CPU in **double-double** arithmetic
  (two-sum / two-product with `Math.FusedMultiplyAdd`), complex, starting at 0,
  for the view center C. Iterate until |Z|² > 4 (escaped) or maxIter.
  Store the hi (double) part of each Z_n (re, im) in a flat double array.
  Document this precision choice in a comment/README: double-double gives
  ~31–32 significant digits, far beyond the ~18 digits this 1e12 test view
  needs; a production engine would swap in MPFR at deeper zooms.
- Per pixel (x, y) of a W×H frame:
  - `dc = ((x + 0.5)/W - 0.5) * spanX  +  i * (0.5 - (y + 0.5)/H) * spanY`
    computed in double.
  - δ = 0, pixel iteration count n = 0, reference index m = 0.
  - Loop while n < maxIter:
    - δ = 2·Z_m·δ + δ² + dc  (complex arithmetic in double)
    - n++; m++;
    - z = Z_m + δ  — careful with indexing: after advancing, the reference
      value paired with the new δ is Z at the new m. Keep one consistent
      convention and use it in BOTH spikes and in your own notes.
    - Rebasing: if |z| < |δ| then δ = z; m = 0; (and recompute z = Z_0 + δ = δ)
    - Escape: if |z|² > 4 → escaped at count n; smooth value
      `nu = n + 1 - log2( ln|z| / ln 2 )`; stop.
    - If m reaches the stored reference-orbit length (reference exhausted)
      and the pixel has not escaped: treat the pixel as non-escaped
      (count = maxIter) and stop. (Rebasing makes this rare.)
  - Output per pixel: escape count (int) and smooth value (float;
    -1 or maxIter for non-escaped — pick one and document it).

## Test view (exact constants, both spikes, and the checker)

- Center C = (−0.743643887037151, 0.131825904205330) — parse from these
  decimal strings into double-double for the reference orbit, and into
  System.Decimal for the checker.
- spanX = 3e-12 (zoom 1e12), W = 1920, H = 1080, spanY = spanX * H / W.
- maxIter = 1500, bailout |z|² > 4.

## Correctness checker (shared, CPU, arbitrary precision)

- Direct (non-perturbation) iteration in **System.Decimal** (28–29 digits —
  sufficient and documented as such for a 1e12 view) for a sample grid:
  x = 32 + 64·i (i = 0..29), y = 27 + 54·j (j = 0..19) → 600 samples.
  c for a sample = C + δc computed in decimal with the same formula as the
  kernel. Escape count semantics identical (count n at which |z|² > 4 first
  holds, z starting at 0, z = z² + c; maxIter = non-escaped).
- Each spike, in `correctness` mode, renders the frame (or at least the
  sampled pixels — but prefer rendering the full frame and sampling the
  readback, so the real path is tested), then prints one line per mismatch
  and a summary: `SAMPLES=600 MISMATCHES=<k>` plus for each mismatch the
  pixel, GPU count, and reference count.

## Latency mode

- `latency` mode: warm up with 1 frame, then time 5 full 1920×1080 frames
  **including readback** of the output buffer to CPU memory. Print each time
  in ms and the median: `FRAME_MS=<t1,t2,t3,t4,t5> MEDIAN_MS=<m>`.
- If a single warm frame takes over 120 s, use 3 timed frames instead and
  print a note saying so.

## The two spikes

1. `spikes/SpikeComputeSharp/` — console app, ComputeSharp from NuGet,
   FP64 perturbation kernel as specified. If ComputeSharp cannot express
   FP64 (double) compute on this version, STOP and document precisely what
   is unsupported in `spikes/RESULTS.md` (exact error/behavior), then
   implement the closest faithful variant you can (e.g. double emulation
   via float pairs) ONLY if it can still pass the same correctness test;
   otherwise leave the spike as a documented negative result.
2. `spikes/SpikeVortice/` — console app, Vortice.Direct3D12 + Vortice.DXGI
   from NuGet, hand-written HLSL compute shader (compiled at build or
   runtime via Dxc), same algorithm/inputs/outputs. Handle D3D12 resource
   states, upload/readback buffers, and fence synchronization properly.

Shared code (reference orbit, decimal checker, constants, sampling) must be
shared via linked Compile items from `spikes/Shared/*.cs` so both spikes run
literally the same CPU-side logic. Only the GPU dispatch differs.

## CLI contract (both exes)

`SpikeXxx correctness` → runs correctness, prints mismatch lines + summary.
`SpikeXxx latency` → runs latency, prints FRAME_MS/MEDIAN_MS lines.
Exit code 0 on success.

## Deliverables

- Both projects building with 0 errors under `spikes/PerturbationSpike.sln`.
- `spikes/README.md`: what each spike is, how to run, the algorithm notes,
  the precision documentation.
- Fill in `spikes/RESULTS.md` with the actual outputs you observed
  (mismatch summaries and frame times from THIS machine).
- Do not commit anything; leave the working tree for the coordinator to
  review, build, and re-run.
