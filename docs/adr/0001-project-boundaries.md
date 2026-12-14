# 0001. Project boundaries

Status: accepted (M1)

## Context

Glimpse needs an engine that can be tested without a UI or a device, plus a CLI for CI and a desktop
editor. Development happens on Linux; the app ships for Windows.

## Decision

- Four projects: `Glimpse.Core` (engine, no UI dependency), `Glimpse.Cli` and `Glimpse.App`
  (Avalonia), both thin consumers of Core, and `Glimpse.Tests` (xUnit).
- Core and its tests build and pass on Linux. Platform-specific code will sit behind interfaces
  (capture source, finder, input) added in later milestones; the runner will not branch on a type.
- M1 adds no runtime interfaces, no OpenCV, no ADB client, no command parser and no DI container,
  because nothing implements or uses them yet. Each arrives with the milestone that needs it.
- Core uses `System.Text.Json` only. Avalonia is referenced only by `Glimpse.App`.
- The Avalonia app compiles on Linux. That is not a claim that capture or input works on Linux.

## Consequences

Core stays small and testable. A dependency is added when the first real use for it exists.
