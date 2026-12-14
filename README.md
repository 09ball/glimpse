# Glimpse

Playwright-style end-to-end tests for apps without a DOM.

Glimpse is a visual UI automation and testing tool for apps that DOM- and accessibility-based tools
cannot see: games and engine builds, canvas and kiosk apps, legacy desktop software, and Android apps
on emulators or devices.

## Status

Early development. Milestone 1 (project foundation) provides the solution layout and the flow v1
format with its loader and validation. There is no runner, capture, input or editor yet. See
[docs/spec.md](docs/spec.md).

## Build

Requires the .NET 10 SDK. Development and CI run on Linux.

```sh
dotnet restore Glimpse.sln
dotnet build Glimpse.sln --configuration Release --no-restore
dotnet test Glimpse.sln --configuration Release --no-build --no-restore
dotnet format Glimpse.sln --verify-no-changes --no-restore
```

## License

[MIT](LICENSE)
