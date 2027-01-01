# Perturbation spike results

Observed on this machine on 2027-01-01 with .NET SDK 10.0.405. The Release rebuild of `PerturbationSpike.sln` succeeded with 0 warnings and 0 errors. All four commands in the README exited with code 0. Both used native FP64 on the same GPU, the specified 3e-12 span and the 1500-iteration limit. Each latency run timed five full 1920 × 1080 frames including CPU readback after one untimed warm frame.

## SpikeComputeSharp (ComputeSharp 3.2.0)

`correctness`

```text
DEVICE=NVIDIA GeForce RTX 4070
SAMPLES=600 MISMATCHES=0
```

`latency`

```text
DEVICE=NVIDIA GeForce RTX 4070
FRAME_MS=3127.078,3127.947,3129.159,3128.047,3127.876 MEDIAN_MS=3127.947
```

## SpikeVortice (Vortice.Direct3D12 and DXGI 3.9.0, DXC 1.10.2611.19)

`correctness`

```text
DEVICE=NVIDIA GeForce RTX 4070
SAMPLES=600 MISMATCHES=0
```

`latency`

```text
DEVICE=NVIDIA GeForce RTX 4070
FRAME_MS=3127.262,3122.680,3127.350,3122.886,3125.045 MEDIAN_MS=3125.045
```

## Interpretation

The medians differ by 2.902 ms (about 0.09%). The measured ranges overlap, so this run gives little reason to prefer either backend on latency.

A separate full-frame diagnostic at the specified view found all 2,073,600 pixels on each backend had count 1500 and smooth value -1. The 600 count matches therefore provide no coverage of escaped pixels at this view. A supplementary run with a temporary horizontal span of 3e-3 also yielded 0 mismatches in 600 samples on both backends. Smooth values were not compared against an independent oracle. The diagnostic and wider span were removed before the final rebuild and runs above.

## Coordinator verification (Scout's Round 2 coordinator, independent re-runs)

The headline runs above were reproduced independently (fresh Release
rebuild, RTX 4070): ComputeSharp correctness 600/600, median 3127.4 ms;
Vortice correctness 600/600, median 3124.6 ms. Latency difference â‰ˆ0.09% â€”
a tie under the pre-registered <25% rule.

**Coverage caveat (important):** at the specified 3e-12 view every pixel is
interior (count 1500 everywhere), so the headline correctness run alone
exercises no escaped pixels. The coordinator therefore re-ran the same
code in a scratch copy outside the repo (repo constants untouched) with
the checker instrumented to count escaped samples, at the same center:

| Span | Escaped samples (of 600) | Mismatches (both backends) |
|------|--------------------------|----------------------------|
| 3e-3 | 600 | 0 |
| 3e-6 | 214 | 1 (see below) |
| 3e-9 | 591 | 0 |
| 3e-12 at cusp (âˆ’0.75, 0) | 0 (parabolic escape times â‰« 1500 iterations) | 0 |

At span 3e-9 the pixel pitch is â‰ˆ1.6e-12, far below FP32 resolution at
|c|â‰ˆ0.74 (eps â‰ˆ6e-8): 591 escaped samples matching a 28-digit decimal
oracle exactly is only possible with genuine FP64 perturbation. This also
confirms ComputeSharp 3.2.0's FP64 support is real, not silently degraded.

The single 3e-6 mismatch is identical in both backends: pixel (416,135),
GPU 704 vs reference 705 â€” an off-by-one where the orbit grazes the
escape threshold near iteration 704 and FP64 (hi-only reference orbit)
rounds to the other side of |z|Â²>4 than 28-digit decimal arithmetic.
This is the pre-declared "boundary case" category in the G1 criteria.

**FP64 cost note:** ~3.13 s per 1920Ã—1080 frame at this view is the
worst case (every pixel runs the full 1500 iterations; consumer Ada FP64
is 1/64 rate). The FP64 kernel is the correctness baseline, not the
interactive path â€” see `docs/decisions/G1-engine.md`.
