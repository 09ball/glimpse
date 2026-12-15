# 0003. Image matching adapter and per-run template cache

Status: proposed (M2, Phase 3), pending owner and reviewer acceptance. Matching defaults are owner-approved but provisional; see "Provisional defaults".

## Context

M2 added the sequential runner against fake finders. Phase 3 of M2 adds the first real finder: template matching of a
PNG image against a captured frame. It needs OpenCV, a native dependency, which A1 keeps out of `Glimpse.Core`.

## Decision

- **Project boundary.** A new project, `Glimpse.Adapters`, holds adapter implementations of Core interfaces. It
  references `Glimpse.Core`; Core never references it. Image matching lives in `Glimpse.Adapters.Imaging`. There is no
  separate OpenCV project: later adapters (ADB, Windows capture and input) join `Glimpse.Adapters` or get their own
  project when platform dependencies make that necessary.
- **Dependencies.** `OpenCvSharp4` 4.14.0.20261127, with the matching native runtimes
  `OpenCvSharp4.official.runtime.linux-x64.slim` and `OpenCvSharp4.runtime.win.slim` (win-x64 only). Slim runtimes have
  no GUI dependency. Only Linux x64 and Windows x64 are supported; other platforms get no native library and fail
  with a finder error.
- **Frame contract.** Core `Frame` now carries width, height, a single `FramePixelFormat`
  (`Gray8`, `Rgb24`, `Bgr24`, `Rgba32`, `Bgra32`, which fixes layout and channel order) and a row stride. The
  constructor validates positive dimensions, a defined format, `stride >= row bytes` and a payload of at least
  `stride * (height - 1) + rowBytes` bytes, using overflow-safe arithmetic. Frames do not copy pixels: the memory
  must stay alive and unchanged for the duration of `FindAsync`. Frames with any alpha other than 255 are rejected.
- **Finder lifecycle.** `IFinderFactory` is new in Core. `FlowRunner` creates one finder lazily at the first image
  search of a `RunAsync` call, reuses it for that call only, and disposes it on every exit path. The existing
  `FlowRunner(capture, IFinder, input)` constructor keeps a caller-owned finder that the runner never disposes. No
  cache is shared across runs or held globally.
- **Template files.** PNG only, read once from a single open handle into a snapshot bounded to 8 MiB plus one
  sentinel byte, then decoded from those same bytes. A cheap preflight checks the signature, the IHDR chunk and its
  CRC, non-zero dimensions, chunk boundaries, and rejects APNG (`acTL`, `fcTL`, `fdAT`) and any `tRNS` chunk.
  Limits: encoded size at most 8 MiB, width and height at most 4096, at most 8,000,000 pixels. Alpha channels must be
  fully opaque. Everything else about the pixel stream is left to the OpenCV decoder, and the decoded size must match
  the header. EXIF orientation is ignored. Invalid templates are finder failures, never no-match.
- **Cache.** Keyed by canonical full path. The cap is 256 MiB of retained native `Mat` memory per run. Capacity is
  reserved from the PNG header (`width * height * channels`) before decoding. After decoding, the actual allocation
  (`row step * rows`) is verified before insertion. There is no eviction and no uncached fallback. A template that
  does not fit raises `TemplateCacheLimitException`, which the runner reports as an ordinary
  `StepFailureKind.FinderFailed` failure (also for optional steps). No new outcome or Flow field was added.
- **Matching.** `TM_CCOEFF_NORMED`. The result is the highest finite score at least equal to the threshold (equality
  matches). Exact score ties go to the scale closest to 1, then the smaller scale, then the topmost, then the
  leftmost match. The point is the centre of the matched, resized template rectangle (`left + width / 2`, integer
  division). `FindResult` is unchanged; confidence and scale stay internal. Cancellation is checked before and
  after each native call; a running native call cannot be interrupted.
- **Benchmarks.** `benchmarks/Glimpse.ImageMatching.Benchmarks` is an opt-in console tool that prints versioned JSON
  from a seeded synthetic corpus, with the environment and OpenCV configuration needed to reproduce a run. It is not
  part of `dotnet test`.

## Provisional defaults (owner-approved, not finalized production settings)

- Default matching mode: colour (BGR). Owner-approved provisional default.
- Default scale grid: 0.8, 0.9, 1.0, 1.1, 1.25. Owner-approved provisional default.
- Grayscale matching (`Grayscale = true`) is an unselected optimization candidate. It is not the default and has not
  been chosen.
- No performance target (including any p95 latency target) has been set.
- Benchmark results come from a seeded synthetic corpus. They are not production-performance claims.

## Consequences

- Core and its tests stay free of native code. Adapter tests load the real OpenCV library on Linux.
- Scores are `float32`. A threshold of exactly 1.0 can fail to match a perfect copy because of rounding.
- Matching is synchronous on the calling thread and uses OpenCV's own thread pool; the benchmark records the
  thread count. Per-attempt cost scales with frame area, template count of scales and colour mode.
- Scaled template variants are created per attempt and are not cached; only decoded originals are.
- Path canonicalization is `Path.GetFullPath`. Symlinks are already rejected by flow loading (ADR 0002), and file
  access has the same time-of-check limits.
