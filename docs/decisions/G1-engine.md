# G1 — Engine decision (Round 2 gate)

**Date:** Jan 1, 2027 · **Decided by:** Round 2 coordinator under Scout's
executive authority, on the criteria Scout fixed before results existed.
**Evidence:** `spikes/RESULTS.md` (incl. coordinator verification),
`docs/benchmarks/avalonia-presentation.md`, `docs/benchmarks/`.

## Decision

- **Interactive engine: ComputeSharp** (FP64 perturbation kernel as the
  correctness baseline; FP32/rescaled fast path + progressive refinement
  to be built on the same stack in later rounds).
- **Presentation path: staged copy** — GPU readback → WriteableBitmap —
  for v1. Avalonia composition GPU interop exists on this machine but is
  D3D11-only (shared textures + keyed mutex), so it would cost a D3D12
  renderer an extra GPU-side copy while saving a ~0.1 ms CPU copy plus
  readback; it stays on the shelf as a known optimization.
- **Export engine: the same custom renderer** (offline, frame-by-frame).
  FractalShark is **not** integrated. Its batch mode remains a useful
  external benchmark (Round 2 Task A). Any future integration is
  **REQUIRES SCOTT — GPLv3 decision** and is not assumed anywhere in the
  plan.

## Justification against the pre-registered criteria

1. **Correctness (mandatory): both pass.** At the specified 1e12 view
   both spikes match the decimal oracle on 600/600 samples (all-interior
   view). Coordinator supplementary runs at spans 3e-3 / 3e-6 / 3e-9
   with real escape coverage: 0 mismatches except one identical
   off-by-one in both backends at 3e-6 (pixel (416,135): 704 vs 705, an
   escape-threshold graze at high iteration — the pre-declared explained
   boundary case). At 3e-9, 591 escaped samples match exactly, which is
   only possible with genuine FP64 perturbation.
2. **Preview latency: tie.** Full 1920×1080 frame incl. readback at the
   specified (worst-case, all-interior, 1500-iteration) view:
   ComputeSharp median 3127.4 ms, Vortice median 3124.6 ms — 0.09%
   apart, far inside the <25% tie band.
3. **Tie-break — integration/maintainability: ComputeSharp.** It is
   C#-native (kernels in C#, no separate HLSL build step, no manual
   D3D12 resource-state/fence code to maintain), which matters for a
   codebase Scott maintains. Task D removes the only counter-argument:
   presentation is a staged copy either way, so Vortice's lower-level
   control buys nothing for presenting frames in Avalonia.

## Recorded consequences for later rounds

- The FP64 baseline costs ~3.1 s/frame worst-case on an RTX 4070
  (consumer FP64 is 1/64 rate). Interactive preview must therefore use
  the FP32/rescaled-perturbation path with progressive refinement,
  keeping FP64 as the deep-zoom correctness reference — as Astra's
  review (§4) prescribes. This was expected; it is not a gate failure.
- The spikes stay under `spikes/` as throwaway evidence; Round 3 builds
  the real renderer informed by them, not by promoting spike code
  wholesale.
