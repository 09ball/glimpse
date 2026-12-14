# Glimpse spec

Glimpse is a visual UI automation and testing tool for apps that DOM- and accessibility-based
tools cannot see. Flows are JSON files meant to be committed next to their images.

This document covers the **flow format v1** (implemented in M1) and the **runtime semantics**
planned for later milestones (not implemented yet).

## Flow format v1

A flow is a JSON object. The machine-readable schema is [flow-v1.schema.json](flow-v1.schema.json).

```json
{
  "formatVersion": 1,
  "steps": [
    { "type": "image", "image": "images/start-button.png" },
    { "type": "wait", "durationMs": 500 }
  ]
}
```

- `formatVersion` (required): integer. Only `1` is supported; any other value is rejected.
- `steps` (required): array with at least one step.
- Unknown fields are rejected, at the top level and in every step.
- Every step has a `type`: `"image"` or `"wait"`.

### Fields and defaults

Defaults apply when a property is omitted. A property that is present is never replaced by a default;
an invalid value is an error.

| Field | Step | Required | Default | Constraint |
|---|---|---|---|---|
| `image` | image | yes | none | non-empty relative path, see [Asset paths](#asset-paths) |
| `threshold` | image | no | `0.8` | number from 0 to 1; a match needs score >= threshold |
| `searchTimeoutMs` | image | no | `10000` | integer from 1 to 2147483647; not greater than `stepTimeoutMs` |
| `optional` | image | no | `false` | boolean |
| `clickCount` | image | no | `1` | integer from 1 to 10 |
| `durationMs` | wait | no | `1000` | integer from 1 to 2147483647; not greater than `stepTimeoutMs` |
| `stepTimeoutMs` | image, wait | no | `30000` | integer from 1 to 2147483647; total deadline for the step |

The schema describes each field and range. The loader also enforces the cross-field rule that
`searchTimeoutMs` and `durationMs` must not exceed `stepTimeoutMs`. It compares the effective values,
defaults included: `{"type":"wait","stepTimeoutMs":500}` is rejected because the default
`durationMs` of 1000 exceeds 500. Integers must be written as integers (`1000`, not `1000.5`).
The three time fields accept the inclusive Int32 range 1 to 2,147,483,647 (`2147483647` is valid,
`2147483648` is an error).

The loader reports every problem it finds, each with its location (for example `steps[2].threshold`).

### Versioning

A change to the flow format bumps `formatVersion` and ships a migration with tests. Loading a flow with
an unsupported version fails with a clear message and no other validation is attempted.

## Asset paths

Image paths are resolved beneath the directory that contains the flow file. They use `/` separators on
every platform. The loader rejects:

- rooted or absolute paths, drive paths (`C:/x.png`) and UNC paths (`//server/share/x.png`);
- backslashes, `:` anywhere, control characters (Unicode category Cc: U+0000-U+001F, U+007F-U+009F), empty segments, and `.` or `..` segments;
- paths that normalize to a location outside the flow file's directory;
- missing assets, and assets that are not regular files;
- any existing symbolic link or reparse-point component between the flow directory and the asset.

Path-containment checks use the platform's comparison (case-insensitive on Windows).

### Limitation: time of check to time of use

Validation is a point-in-time check. A file or link can change between validation and the moment a
later milestone reads the image. Race-resistant, handle-based access is deferred beyond M1. Do not treat
asset validation as a security boundary against a hostile local user; it guards against mistakes and
untrusted flow files.

## Runtime semantics (planned, not implemented in M1)

These describe M2 and later. M1 has no runner, capture, input or finders.

- An `IFlowRunner` owns sequential execution, the total per-step deadline, retries after no match,
  cancellation, progress and fail-fast handling. It uses the standard .NET cancellation and progress
  mechanisms.
- `ICaptureSource` captures one frame per request. `IFinder` checks one target against one frame and
  returns match or no match. `IInputController` performs one input action. None of them retries internally.
- Image search retries only after a no match, at a fixed 150 ms cadence. The cadence is not configurable
  and has no JSON field. The search deadline (`searchTimeoutMs`) covers the capture-and-find loop; the
  step deadline (`stepTimeoutMs`) covers the whole step. Every operation honors cancellation.
- An `optional` image step is skipped only when the search times out without a match. A missing or invalid
  asset, a capture, finder or input error, and an expired step deadline are failures.
- `clickCount` sends sequential clicks at the same matched point, without searching again. A click error
  stops the step. Clicks are not retried and earlier actions are not rolled back.
- A wait runs for `durationMs` and can be cancelled.
- Timing is plain and deterministic. Glimpse adds no randomized or humanized timing or movement.

## Safety

Every run path keeps a working abort (a global hotkey, plus cancellation in the CLI) and a per-step
timeout. Tests use fake capture and input sources; they never drive the real desktop or a device.

## Platforms

Development and CI run on Linux. `Glimpse.Core` and its tests build and pass there. `Glimpse.App`
(Avalonia) compiles on Linux; that is not a claim that capture or input works on Linux. Windows-specific
capture and input will sit behind interfaces in later milestones.
