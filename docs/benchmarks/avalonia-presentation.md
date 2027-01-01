# Avalonia presentation spike (Round 2, Task D)

**Date:** Jan 1, 2027 (overnight session)
**Machine:** SCOTT-DESKTOP (RTX 4070 + AMD iGPU + Meta Virtual Monitor)
**Spike:** `spikes/PresentationSpike` (Avalonia 12.2.2, matching the app
project; throwaway, not product code, not in `FractalDive.sln`).
**Method:** the spike opens a real window on this machine, queries the
compositor, times the WriteableBitmap fallback, writes results to a file,
and closes. It ran successfully in the SSH session on this bench.

## GPU interop — what the compositor actually supports here

- `ICompositionGpuInterop`: **SUPPORTED**
  (`Compositor.TryGetCompositionGpuInterop()` returned a live instance,
  `IsLost = False`).
- Compositor adapter `DeviceLuid`: `C485010000000000`
  (LUID 0x00000000000185C4). The exact adapter this maps to was not
  independently resolved (candidates on this bench: RTX 4070, AMD iGPU,
  Meta Virtual Monitor); Avalonia presents on the display adapter, and the
  important fact for Round 3 is that interop is live on the adapter the
  compositor is actually using.
- Synchronization capabilities by external image handle type:
  - `D3D11TextureGlobalSharedHandle` → **KeyedMutex**
  - `D3D11TextureNtHandle` → **KeyedMutex**
  - `VulkanOpaqueNtHandle`, `VulkanOpaqueKmtHandle`,
    `VulkanOpaquePosixFileDescriptor`, `DmaBufFileDescriptor`,
    `IOSurfaceRef` → **0 (None)**

**Interpretation:** on Windows, Avalonia 12.2.2's compositor interop is
**D3D11-flavoured**: it imports D3D11 shared textures synchronized with a
keyed mutex. It does *not* import Vulkan images or raw D3D12 resources.
A D3D12 renderer (ComputeSharp or hand-written Vortice/D3D12) therefore
cannot hand its render target straight to the compositor; the interop path
would be: render in D3D12 → copy/blit into a D3D11 shared texture (opened
in D3D12 via shared handle) → import into the compositor with keyed-mutex
sync. That is one extra GPU-side copy, no CPU readback.

## Fallback path — staged copy (GPU readback → WriteableBitmap)

Measured here (CPU side only): filling a 1920×1080 `WriteableBitmap`
(lock + row-by-row copy of an 8.29 MB BGRA frame) over 30 frames:
**median 0.12 ms, min 0.12 ms, max 0.72 ms.** The CPU copy is negligible.
What this does *not* time: the compositor's subsequent upload of the
bitmap to a GPU texture (~8.3 MB over PCIe per frame) and the GPU→CPU
readback of the renderer's output — the readback half is included in the
Task C frame times, which are the honest end-to-end numbers for the
staged path.

## Recommendation for Round 3

Plan on the **staged copy (readback → WriteableBitmap) as the v1
presentation path**: its measured CPU cost is ~0.1 ms/frame, it works with
any renderer, and it doubles as the movie-frame path (frames already land
on the CPU for FFmpeg). Keep the D3D11 shared-texture interop as a
measured, known-available optimization if preview latency ever demands
it — the door is open, it is just not free with a D3D12 renderer, and
nothing in the Task C numbers is expected to require it for a fractal
preview that also refines progressively.
