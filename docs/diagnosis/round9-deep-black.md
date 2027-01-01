# Round 9 diagnosis — "deep zoom goes black between renders, depends where you zoom"

**Date:** Jan 1, 2027 · **Machine:** SCOTT-DESKTOP (RTX 4070) · **Method:** `tools/RendererCheck --viewstats` (new this round) — full-frame palette statistics for the product renderer's Final and app-shaped Preview, plus parallel BigFloat-oracle sample grids (288-bit) compared pixel-by-pixel against both.

**The view Scott parked on** (state DB snapshot 1717, 2027-01-01T19:36:15Z):

- center_x = -0.7075638040572137626026367863110255212038462146087091844513284659882529445021193376
- center_y = 0.3522559861347191382337190254659492396634877356974687669120809294809471331626114155
- horizontal_span = 7.500128024914909023510823833869485739269895266502996146102640594484996980650753495e-13
- zoom 4.67e12, Mandelbrot, Rainbow, policy cap 1776

## Verdict: BOTH

**What Scott sees at this view while zooming is the preview pipeline, not the fractal and not the final renderer.** This view is a slow-escape halo: the oracle says **interior fraction 0.0000** — not one sampled pixel is inside the set — but *every* pixel's escape count falls in (400, 800] (99.85% in [400, 800), center count 572). The app's gesture previews run at a hard iteration cap of **400** (`MainViewModel`: `pcap = Math.Min(cap, 400)`), so every pixel of every preview exhausts the preview cap, is classified interior, and is painted the palette's interior color: pure black. The preview of this view is **100.00% pure black, 1 distinct color**, while the final frame of the same view is **0.00% black, 1,491 distinct colors**, oracle-exact (8036/8040 samples exact, 3 off-by-one, 1 graze at delta 5, zero classification flips). During a gesture the app renders previews only (Round 8 design) and `ApplyFrame` presents each landed preview stretched onto the live camera — so the screen goes black within a frame or two of the first preview landing (~10 ms; previews are fast, this is not Round 8's starvation again) and stays black until the gesture ends and the final lands (149–157 ms later at this depth). "Some parts don't go black" is the same mechanism with the sign flipped: where escape counts are below 400, previews are colorful. The whole 9-view neighborhood below is the same halo (all counts in [400, 800) at every span from 7.5e-11 to 7.5e-15), so previews are 100% black in all nine — preview darkness tracks **escape counts vs the fixed 400 preview cap**, not depth and not tier boundaries.

**And there is a real rendering bug in the final tier — in the neighboring views, not at Scott's exact center.** Two spans above Scott's center, the final frame painted **15.21% of the view pure black** (549/3600 oracle samples) where the oracle interior fraction is 0.0000. Root cause: **reference-orbit exhaustion**. The reference orbit stopped at the pixel bailout |Z| > 2; that center escapes weakly (|Z| at the last orbit point = 2.09), and every one of the 549 false-interior samples has an oracle escape count *above* the orbit length (484–740 vs last index 483; zero at or below) — pixels that outlive the reference without triggering a Heiland-Allen rebase run off the end of the orbit and are reported as interior. A second neighbor (−2 spans in x) shows the same signature at 1.86% (70 samples, every one with oracle count exactly 486 = orbit length + 1). **Fixed this round** (reference bailout |Z| > 1000 in `ReferenceOrbit.ComputeOrbit`, shared by all perturbation tiers): false interiors went 549 → 0, 70 → 0, 2 → 0, 2 → 0 across the neighborhood, with oracle agreement in the two worst views improving to 3600/3600 exact. Full gates below. No palette or presentation changes were made; the preview-cap behavior above is a presentation-policy question, documented here as evidence for a later decision, not changed.

## 1. Oracle truth at Scott's view

1920×1080 frame, cap 1776, grid of 8,040 samples (every 16 px), BigFloat oracle at 288 bits:

| Statistic | Value |
|---|---|
| Interior fraction (count = cap) | **0.0000** |
| Escape-count bands | <100: 0 · 100–400: 0 · **400–800: 0.9985** · 800–1200: 0.0015 · 1200–cap: 0 |
| Center point escape count | 572 |
| Fraction with count > 400 ("interior at cap 400") | **1.0000** |

The view is genuinely **not dark** — it is a fully escaped, slow halo around structure. Rainbow maps escape counts through a 36-step cycle whose darkest stop still has a max channel of 0.65 (≈166/255): an escaped pixel in Rainbow is *never* near-black. Consequently every pure-black pixel in any Rainbow frame is an interior-*classified* pixel (count ≥ cap or smooth < 0); there is no third source of black. Decomposition at this view: true interior 0%, palette near-black mapping of slow escapes 0% — all black anywhere in this diagnosis is classification, and the only questions are *whose* classification (preview cap vs final bug) and whether it is true.

## 2. GPU Final vs oracle (tier: perturbation-fp64)

Span 7.5e-13 sits just above the 1e-13 DD boundary, so the final tier is perturbation-fp64 — the brief's quantization suspect. It is **cleared** at Scott's center: 8036/8040 exact, 3 off-by-one, 1 off-by-5 graze, **0 classification flips in either direction**, black fraction 0.0000, render 149–157 ms at 1920×1080. Double-delta quantization produces no measurable degradation here. The nearby failures have the opposite signature from quantization: escaped-pixel counts were *exact* (in the worst view, 3051 exact and 0 off-by-any among correctly classified samples) while a clean subset of pixels flipped to interior — and 100% of the flipped pixels had oracle counts above the reference orbit length. Quantization noise corrupts counts on both sides of the orbit length; exhaustion only strikes above it. It was exhaustion.

Reference-orbit facts (renderer precision, 160 bits): Scott's center orbit = 573 points, last index 572, |Z_last| = 2.98. The +2y neighbor: 484 points, last 483, **|Z_last| = 2.09** — the weaker the escape, the wider the shell of pixels that can shadow the reference to its end while staying bounded themselves, and the worse the false interior (15.21% of frame at |Z_last| 2.09; 1.86% at 3.51; ~0% at 2.98 in the main view — the shell also needs pixels whose counts exceed the orbit length, which the main view's geometry happens to rebase away).

## 3. Preview reality

App preview parameters replicated exactly (⅓ resolution → 640×360 at a 1080p viewport, cap min(policy, 400) = 400, tier perturbation-rescaled-fp32, colorized with cap 400):

| Statistic | Preview | Final (same view) |
|---|---|---|
| Interior fraction | **1.0000** | 0.0000 |
| Pure-black fraction | **1.0000** | 0.0000 |
| Distinct colors | **1** | 1,491 |
| Render time (incl. reference orbit) | 9.6–10.4 ms | 149–157 ms |

The preview is not *miscomputing*: on a 3,600-sample oracle grid at preview resolution, its interior classification agrees with the oracle's cap-400 classification on every sample (0 false black beyond the cap effect, 0 false color). The rescaled-FP32 tier is faithful — at cap 400. The defect is the cap itself relative to this content, compounded by policy: the final cap grows with zoom (1776 here) but the preview cap is pinned at 400 at every depth, so the deeper Scott zooms into slow-escape country, the larger the share of the fractal whose counts exceed 400, and the blacker every gesture looks — while the settled final is fine. Round 8's deep-preview content tests used the Seahorse spiral at spans 1e-4…1e-9, where counts at cap 400 leave a mixed frame; this halo (counts 400–800 across the whole frame) is the case those tests did not have.

## 4. Neighborhood (same span unless noted; finals 960×540, grids of 3,600)

Oracle interior fraction is **0.0000 in all nine views**; oracle "interior at 400" is **1.0000 in all nine**; preview black is **1.0000 in all nine**, before and after the fix. Final-tier black / false-interior samples (of 3,600):

| View | Tier | Final black before | False-int before | Final black after | False-int after |
|---|---|---|---|---|---|
| Scott's center, 7.5e-13 (1920×1080, grid 8,040) | fp64 | 0.0000 | 0 | 0.0000 | 0 |
| +2 spans x | fp64 | 0.0002 | 2 | 0.0000 | 0 |
| −2 spans x | fp64 | 0.0186 | 70 (all count 486) | 0.0000 | 0 (3600/3600 exact) |
| +2 spans y | fp64 | **0.1521** | **549 (counts 484–740)** | **0.0000** | **0 (3600/3600 exact)** |
| −2 spans y | fp64 | 0.0006 | 2 | 0.0000 | 0 |
| span 7.5e-12 (10× shallower) | fp64 | 0.0000 | 0 | 0.0000 | 0 |
| span 7.5e-11 (100× shallower) | fp64 | 0.0000 | 0 | 0.0000 | 0 |
| span 7.5e-14 (10× deeper) | dd | 0.0000 | 0 (3600/3600 exact) | 0.0000 | 0 |
| span 7.5e-15 (100× deeper) | dd | 0.0000 | 0 | 0.0000 | 0 |

Reading: darkness does **not** track interior fraction (flat 0 everywhere) and does **not** step at the fp64→DD tier boundary at 1e-13 (the DD views are clean on both sides of the fix). Pre-fix final darkness tracked per-center reference-escape geometry within a single tier at a single span. Preview darkness tracks the count distribution against the fixed preview cap, uniformly across spans and tiers.

## 5. The fix (final-tier exhaustion)

`ReferenceOrbit.ComputeOrbit` now iterates the reference to **|Z| > 1000** (|Z|² > 10⁶) instead of |Z| > 2 — the standard large-bailout reference. At the escape step, a bounded pixel's delta is then ~1000 in magnitude, the Heiland-Allen rebase condition (|z|² < |delta|²) always fires, and the pixel continues on its own orbit instead of exhausting the reference. Non-escaping references are untouched (they already ran to the iteration cap). Pixel escape counts are mathematically unaffected — each pixel's own |z|² > 4 test is unchanged — and the measurements bear that out: previously-correct views are bit-for-bit as accurate as before (same grazes at the main view and at spans e-11/e-12), and the two broken views became exact. The change is shared by all perturbation paths (fp64, DD, family kernels, and the rescaled-FP32 preview, whose orbit comes from the same function). Orbit lengths grew by 3–5 points in these views (e.g. 484 → 488, |Z_last| 2.09 → 28,878).

Regression pin: `tests/FractalDive.Tests/Round9Tests.cs` — (a) the reference orbit at the +2y center runs past the pixel bailout (last point |Z| > 1000, orbit longer than the center's escape count); (b) the +2y view rendered at 480×270/cap 1776 has **zero** false-interior samples on a 225-sample oracle grid (pre-fix it fails with ~15% false interior). One pre-existing assertion was updated: `DdOrbitTests.FamilySecondIterate` asserted exact orbit counts (4/3) that encoded stop-at-escape; its actual subject — the DD second-iterate values — is unchanged and still asserted, and the count clause now asserts the new contract (orbit runs past the old count, ending at cap or beyond |Z| > 1000), with the reason in a comment.

Gates after the fix: build 0 warnings / 0 errors; **`dotnet test` 183/183** (181 + 2 new); `RendererCheck` default **BAD_VIEWS=0** (the single documented 704-vs-705 graze at span 3e-6 is unchanged); `--ladder` **badRungs=0**, all rungs 0 mismatches; `--sanity` **ok=true** (point counts 1 and 500; split view 0/5184 mismatches). Side observation: the ladder's DD finals at 1080p measured 9–16 s this run vs 121–193 s recorded in Round 4 at identical 0-mismatch results; at the ladder anchor the reference is interior, so the bailout change is inert there and the difference is environmental — recorded here so nobody credits or blames the fix for it.

## 6. What standard apps do here (context only — nothing implemented)

Production deep-zoom renderers (Kalles Fraktaler, FractalShark) treat reference exhaustion as a *glitch* class: large reference bailouts, plus glitch detection that re-references or falls back to direct iteration for affected pixels — the fix above is the first of those. For the preview problem, the common pattern is progressive iteration deepening (successive passes raise the iteration budget and refine the same frame) rather than a hard low cap that reclassifies slow pixels as interior. And for slow-escape banding generally, distance-estimation shading or stripe/average coloring gives near-boundary bands continuous tone — and interiors deliberate definition — instead of flat interior black abutting saturated cycles. Any of those is a product decision for a later round; this round changed none of them.

## 7. Not done / open for Scout and Scott

- **Preview cap policy is unchanged.** Previews in slow-escape territory (counts > 400) will still go black mid-gesture. Options the evidence supports, in increasing invasiveness: raise the preview cap (preview render here costs ~10 ms at cap 400; the final tier does the full 1776 in ~150 ms, so there is headroom); make the preview cap a fraction of the final cap; progressive preview passes; or suppress presenting a preview whose interior fraction is implausibly higher than the last final's. Not decided here.
- No palette/interior-shading changes (not authorized this round).
- The published dist/zip were **not** republished; the exhaustion fix is in source, tests, and this doc. Scott's running app still has the pre-fix final tier (his parked view's final is unaffected — 0% black before and after).
- All diagnosis renders were harness runs (`RendererCheck --viewstats`, kept as a tool mode); Scott's live app instance was not driven or closed.
