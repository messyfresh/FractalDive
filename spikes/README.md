# FP64 perturbation spikes

Run from `spikes/` on Windows x64 with the .NET 10 SDK, NuGet access for restore and a Direct3D 12 GPU supporting FP64 and shader model 6.0.

```powershell
dotnet build PerturbationSpike.sln -c Release
dotnet run --project SpikeComputeSharp -c Release --no-build -- correctness
dotnet run --project SpikeComputeSharp -c Release --no-build -- latency
dotnet run --project SpikeVortice -c Release --no-build -- correctness
dotnet run --project SpikeVortice -c Release --no-build -- latency
```

ComputeSharp uses its default device and translates the C# shader at build time. Vortice selects the first high-performance DXGI adapter and builds the HLSL with the x64 DXC NuGet executable. Check the printed device names before comparing results. Both use 16 by 8 thread groups and link the same CPU sources in `Shared/`.

## Numerical conventions

The fixed 1920 by 1080 view centers on (-0.743643887037151, 0.131825904205330). The horizontal span is 3e-12 and the vertical span scales by height / width. Pixel offsets use pixel centers with imaginary values increasing upward.

The CPU parses each center coordinate as an exact integer over a power of ten, recovering the low part of the quotient with an FMA residual. Double-double arithmetic with TwoSum and FMA-based TwoProduct gives roughly 31–32 significant digits, comfortably above the roughly 18 needed at 1e12 zoom. A deeper production renderer would use MPFR. The GPU receives only the high doubles, interleaved real and imaginary, from Z₀ = 0 through the first escape or Z₁₅₀₀ inclusive.

Each FP64 step computes δ′ = 2 Zₘ δ + δ² + dc, advances both indices and pairs δ′ with the new Zₘ. When |z|² < |δ′|², setting δ = z and m = 0 leaves z and its squared magnitude unchanged. Escape at |z|² > 4 takes precedence over reference exhaustion. The last valid index is the number of stored complex points minus one. Exhaustion without escape or reaching the cap without escape yields count 1500 and smooth value -1. Escapes store the one-based count n and float smoothing n + 1 − log₂(0.5 log₂ |z|²). Only the smoothing calculation uses float.

## Measurement

Correctness reads the entire frame, then compares counts at (32 + 64i, 27 + 54j) for 30 columns and 20 rows. Direct iteration starts from zero and uses System.Decimal throughout, including the pixel coordinates. Its 28–29 significant digits suffice for this view. The checker compares counts only, so an escape on iteration 1500 is indistinguishable from a capped count.

Latency reuses the fixed orbit and allocated buffers. Each wall time includes dispatch, GPU completion and readback of all count and smooth pairs into a managed array. Vortice uploads the orbit once, transitions the output from UAV to copy source and back each frame, and waits on a fence before reading or reusing resources. Setup and one warm frame are excluded. The median uses five timed frames, reduced to three if warm-up exceeds 120 seconds.
