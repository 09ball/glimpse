# 0002. Flow format v1 and asset paths

Status: accepted (M1)

## Context

Flows are committed to users' repositories, so the format must be stable, versioned, strict and safe
to load from untrusted sources.

## Decision

- Flows are JSON with `formatVersion` and `steps`. Steps are `image` or `wait`, chosen by a `type` field.
  Unknown fields and unsupported versions are rejected. A change to the format bumps the version and
  ships a migration with tests.
- The loader applies defaults itself. JSON Schema `default` is only an annotation, and tests compare the
  loaded model with the schema and `docs/spec.md`. The schema describes fields and ranges; the loader
  also enforces cross-field rules (`searchTimeoutMs` and `durationMs` must not exceed `stepTimeoutMs`).
- Image paths are relative to the flow file, use `/`, and must stay beneath the flow file's directory.
  Rooted, drive, UNC and backslash paths, `.`, `..` and empty segments, missing assets, and symlink or
  reparse-point components are rejected.
- The loader validates and reports all problems at once, with locations.
- Retry cadence is a fixed runtime value, not a flow field. Timing is plain and deterministic; no
  randomized or humanized behavior is added to the format or the runtime.

## Consequences

- Asset checks are point-in-time (TOCTOU). Handle-based, race-resistant access is deferred past M1.
- Runtime semantics (retries, optional steps, clicks) are documented in `docs/spec.md` and implemented
  in M2.
