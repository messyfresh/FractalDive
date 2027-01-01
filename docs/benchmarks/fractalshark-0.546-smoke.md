# FractalShark 0.546 — Five-Second Smoke Test (Round 1 / Phase 0a)

**Date:** Jan 1, 2027 (overnight session)
**Purpose:** Evidence for the Round 2 engine gate. This benchmarks the *released* FractalShark 0.546 as a candidate reference/export engine. It is **not** a commitment to use it, and **no FractalShark code or binaries are in this repo** (GPLv3 — see HANDOFF.md). The evaluation install lives outside the repo at `C:\Projects\FractalDive-tools\fractalshark-0.546`.
**Method:** Astra's five-second test (technical review §6), followed as written except for the input-feeding deviation documented below.

## Test bench

| Item | Value |
|---|---|
| Machine | SCOTT-DESKTOP |
| GPU | NVIDIA GeForce RTX 4070, 12,282 MiB, driver 621.47 (compute capability 8.9) |
| CPU | AMD Ryzen 9 9900X (12-core) |
| RAM | 61.7 GB |
| Disk free (C:) | 770.4 GB |
| FFmpeg | Full gyan.dev build 2025-07-17 at `C:\FFMPEG\bin\ffmpeg.exe`, with `h264_nvenc` |

Note: Cameron's PC (RTX 2070-class, CC 7.5) is a weaker bench than this. These numbers are an upper-bound reference, not a prediction for his machine.

## Artifact

- Release asset: `FractalShark-0.546.zip`, **470,411,790 bytes**, from the GitHub release tagged `0.546` (published Nov 7, 2026).
- Download time on this machine: 138.4 s. Extracted with `Expand-Archive`; the CLI is `FractalSharkCli.exe` (123,625,472 bytes).

## Configuration (exactly Astra's smoke.ini)

```ini
[movie]
center-x=-0.743643887037151
center-y=0.131825904205330
zoom=1400
zoom-per-frame=1.05
iterations=768
width=1920
height=1080
antialiasing=1
render-algorithm=AutoSelect
video-fps=30
```

Command: `FractalSharkCli.exe --movie .\smoke-job --movie-config .\smoke.ini` (no `--ffmpeg` flag, so PNGs were preserved, per Astra).

## Results

| Check | Expected (Astra) | Actual | Verdict |
|---|---|---|---|
| Render exit code | 0 | 0 ("Movie complete") | Pass |
| Frames produced | 150 | **150** (`frames\00000000000000000000`, indices 0–149) | Pass |
| Render wall time | (not specified) | **18.7 s** for all 150 frames incl. reference work and PNG writes | Recorded |
| PNG disk usage | ~1.87 GB uncompressed payload | **108.2 MiB** total on disk (PNG compression) | Recorded |
| Backend | Confirm GPU vs CPU fallback | See below | GPU (with a nuance) |
| Encode encoder | NVENC H.264 | `h264_nvenc`, preset p5, cq 18 — initialized and completed | Pass |
| Encode wall time | (not specified) | **1.69 s** for 150 frames | Recorded |
| ffprobe: codec | h264 | `h264` | Pass |
| ffprobe: dimensions | 1920×1080 | 1920×1080 | Pass |
| ffprobe: pix_fmt | yuv420p | `yuv420p` | Pass |
| ffprobe: avg_frame_rate | 30/1 | `30/1` | Pass |
| ffprobe: frames | 150 | `nb_read_frames=150` | Pass |
| ffprobe: duration | ~5 s | `5.000000` | Pass |
| Output size | (not specified) | 13,600,514 bytes (12.97 MiB) | Recorded |
| First/mid/last frames distinct | Must not be duplicates | SHA-256 prefixes all differ (frame 0 `CCBE541B…`, frame 75 `CCD0403D…`, frame 149 `537BD3C8…`) | Pass |

**Cross-check:** frame 149 (the deepest frame, zoom 1400) is byte-identical to an independently rendered still of the same view produced by the CLI's still mode (matching SHA-256 prefix `537BD3C8078D6529`). The movie path and the still path agree exactly at the endpoint.

### Backend determination (read carefully)

The movie run's own log does **not** print the selected algorithm — it only reports frame counts. The backend conclusion rests on two pieces of evidence:

1. The job's recorded `movie.ini` shows `render-algorithm=AutoSelect` (with `perturbation-alg=Auto`).
2. A still render through the same CLI with the *identical* view parameters (same center, zoom 1400, 768 iterations, 1920×1080, AA 1, AutoSelect) logs `Using "Gpu1x32"` — the CUDA GPU path engaged, no silent CPU fallback. The same still with `--no-gpu` logs `Using "Cpu64"`, confirming the flag and the log line actually distinguish the paths.

So: AutoSelect on this machine selects the GPU. The movie used AutoSelect with those parameters. Still timings, for the record (process startup dominates at this shallow zoom, so do not over-read them): GPU still 1.16 s end-to-end, CPU still 0.54 s end-to-end.

## Deviation from Astra's script (one, documented)

Astra's encode command feeds FFmpeg with the image2 sequence pattern `…\frames\00000000000000000000\%020d.png`. **That pattern fails on this FFmpeg build**: image2 reports "Could find no file with path '…%020d.png' and index in the range 0-4" — reproduced from inside the frames directory with the bare pattern, while a `%03d.png` pattern over identical frames works fine. The 20-digit width appears to be where this build's image2 sequence handling breaks. (FractalShark's own `movie.ffconcat` in the job folder contained only the header line and no entries, so it could not be used as-is either.)

Workaround used, changing **only the input method** and nothing else (same scale filter, bt709/tv-range conversion, yuv420p, NVENC preset p5 / cq 18, faststart):

- Generated a concat list of the 150 frames in order, each with `duration 0.0333333`.
- Encoded with `-f concat -safe 0 -i frames.ffconcat … -fps_mode passthrough …`.
- Two intermediate attempts are part of the record: without `passthrough`, FFmpeg's frame-rate conversion dropped 24 frames (127 out); with a trailing duplicate concat entry (the usual last-frame-duration trick), passthrough produced 151. The final combination — no duplicate entry + passthrough — produced exactly 150 frames at 30/1 for 5.000 s, as the ffprobe table above shows.

Production implication for FractalDive: if the app ever encodes from FractalShark-style numbered PNGs, it must not rely on wide `%0Nd` image2 patterns on this FFmpeg build; a concat list (or piping raw frames to FFmpeg's stdin, as the plan already specifies for our own renderer) avoids the issue entirely.

## What this test does NOT establish (per Astra, agreed)

- Nothing about 10¹⁰⁰-class depth, an arbitrary start view, or an off-center camera path — this was a shallow, fixed-center dive, exactly as Astra framed it.
- Nothing about interactive preview latency or a shared-texture presentation path.
- Nothing about KineMaster import/trim/re-export — that check needs Cameron's editing device (Scott's morning list).
- Nothing about Cameron's actual PC (GPU/driver/CPU unknown; see the plan, Part 5).

## Gaps carried forward

- The plan's Round 1 also called for a batch-of-stills probe along an off-center camera path (reference reuse, disk cost, cancellation). Not run in this round; it belongs with the Round 2 gate work.
- Visual quality was verified only to the level of frame distinctness and the endpoint cross-check; nobody has eyeballed the MP4's motion/color yet. The file is at `C:\Projects\FractalDive-tools\fractalshark-0.546\work-smoke\Cameron-Smoke.mp4` for Scott to view.
