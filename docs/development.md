# Development

This page is for building OpenScanner from source. To just use it, see [Install](install.md).

## Layout

| Path | Contents |
|---|---|
| `server/OpenScanner.Server` | ASP.NET Core backend: SDR control, decoding, recording, transcription, API. |
| `server/OpenScanner.Tests` | Server tests. |
| `server/OpenScanner.Bench` | Benchmarks. |
| `client/` | React + TypeScript web client (Vite, MUI). `src/components` has a folder for each part of the page. |
| `desktop/` | The [desktop app](guide/desktop.md) (Electron): it runs the server and shows the client. |
| `scripts/` | Installer, updater and release packaging. |
| `docs/` | This site. |

## Build and run on Linux

You need the **.NET 10 SDK** and **Node 22**. Building the server also builds the client.

```bash
git clone https://github.com/briannippert/OpenScanner.git
cd OpenScanner

# System libraries and the radio decoders
sudo ./scripts/install.sh --deps-only

# Whisper, for local transcription (optional)
git clone https://github.com/ggerganov/whisper.cpp.git
cmake -S whisper.cpp -B whisper.cpp/build
cmake --build whisper.cpp/build -j --config Release

cd server/OpenScanner.Server
dotnet run --urls "http://0.0.0.0:8080"
```

Then open `http://localhost:8080`.

Run from a checkout, the server keeps its data in `data/` at the repository root. Setting the `OPENSCANNER_HOME` environment variable switches it to the installed layout described in [Install](install.md#where-things-live).

## macOS

macOS is supported for development and desktop use. There is no background service.

```bash
git clone https://github.com/briannippert/OpenScanner.git
cd OpenScanner
./scripts/install_mac.sh

cd server/OpenScanner.Server
dotnet run -c Release --urls "http://0.0.0.0:8080"
```

The script needs [Homebrew](https://brew.sh) and macOS 13 or newer. It installs the dependencies and the .NET SDK, and builds whisper.cpp and DSD-FME from source.

## No radio? Use the mock source

OpenScanner ships a mock radio that plays back sample audio, so the whole UI works without a dongle. In `server/OpenScanner.Server/appsettings.Development.json`:

```json
"Radio": { "Provider": "Mock" }
```

## Client development

For live reload, start the server on port `5212` instead of `8080` to match the HTTP and WebSocket proxies in `client/vite.config.ts`. In another terminal, run the following from the repository root and open the local URL printed by Vite.

```bash
cd client
npm ci
npm run dev
```

## Tests

```bash
# Server
dotnet test server/OpenScanner.slnx -p:SkipFrontendBuild=true

# Client
cd client
npm ci
npm run lint
npm test -- --run
npm run test:e2e     # Playwright
```

The Playwright tests build the page themselves, so no server or dev server is needed. They include
performance budgets (`e2e/performance.spec.ts`) on how much code runs for each scanner update and how much
is downloaded to show the page. To run only those: `npx playwright test --project=performance`.

To see what the tests miss:

```bash
# Server: writes coverage.cobertura.xml under TestResults/
dotnet test server/OpenScanner.slnx -p:SkipFrontendBuild=true --collect:"XPlat Code Coverage"

# Client: prints a summary and writes an HTML report to client/coverage/
cd client && npm run test:coverage
```

## Screenshots

The screenshots in the README and this guide are generated from made-up demo data. No server or SDR is needed:

```bash
cd client
npm run screenshots
```

This starts a dedicated Vite server on port `15371`, mocks every API and WebSocket with the fictional county in `client/screenshots/demo.ts`, and writes `docs/assets/*.png`. The set includes the dashboard with expanded scan groups, Manage Channels, the channel editor, Display settings, transcript search, Statistics, call map, daily report, and an unplugged radio in Settings. The call map loads OpenStreetMap tiles, so that shot needs internet access. To change what a shot shows, edit the data there or the steps in `client/screenshots/docs.spec.ts`.

## API

The server exposes a REST API, documented with Swagger at `/swagger` on any running instance, for example `http://<your-device-ip>/swagger`.

Requests that a browser sends from another website are refused with `403`, because the API has no login. Programs such as `curl`, the desktop app and the phone apps are not affected. To let a web page of your own use the API, list its origin in `config/appsettings.json` in the install directory, then restart OpenScanner:

```json
{ "AllowedOrigins": ["https://wall.example"] }
```

This does not replace a login: anyone who can reach the device on your network can still control it, so don't expose it to the internet.

## Releases

Releases are cut manually: **Actions → Release → Run workflow** on `main`.

1. **Build**: the workflow builds a self-contained server, the web client and `whisper-cli` for `linux-x64` and `linux-arm64`.
2. **Beta**: it publishes them with `SHA256SUMS` and `install.sh` as a GitHub pre-release. Devices set to [Beta](updating.md#stable-and-beta) pick it up.
3. **Stable**: the **Promote to stable** job marks the same release as the latest. Stable devices and the install command then use it. The job waits for approval if the `stable` environment has required reviewers; without them it promotes straight away.

If a newer beta is published while an older one is waiting for approval, the older promotion is cancelled.

Running the workflow from another branch publishes a test build with a `-g<commit>` suffix, which neither stable nor beta devices install. Install one explicitly with `install.sh --version <tag>` to test it.

To build a release tarball locally:

```bash
scripts/build_whisper.sh /tmp/whisper
scripts/package_release.sh linux-x64 dist --whisper-dir /tmp/whisper
```

## Working on these docs

The site is built with [Material for MkDocs](https://squidfunk.github.io/mkdocs-material/).

```bash
python3 -m venv .venv && . .venv/bin/activate
pip install -r docs/requirements.txt
mkdocs serve
```

Then open `http://127.0.0.1:8000`. Pages live in `docs/`, navigation in `mkdocs.yml`, and the theme colors in `docs/stylesheets/openscanner.css`. Changes merged to `main` are published automatically.

## Profile FastScan

Run the offline benchmark from the repository root. It needs no radio and never contacts a scanner.

```bash
dotnet build server/OpenScanner.Bench -c Release -p:SkipFrontendBuild=true
DOTNET_TieredCompilation=0 dotnet server/OpenScanner.Bench/bin/Release/net10.0/OpenScanner.Bench.dll --fastscan 10
```

The number after `--fastscan` is the duration of synthetic IQ in seconds. The first table gives the time to channelize and demodulate one second of IQ per channel, plus the cost of filtering analog audio. LSM uses the P25 simulcast demodulator. Append `--dsp-only` when collecting a sampling profile of these paths.

The second table compares scheduling policies with 20, 4 and 4 simultaneous channels at 2.40, 1.44 and 0.96 MSPS. It models both fragmented 8 KiB reads and full 64 KiB reads. The original policy runs a parallel loop per read. FastScan now groups short reads until it has at least 10 ms of IQ, processes small banks on the reader, and allows one worker per ten channels rounded up, capped by the logical CPU count. Dispatch stays sequential within each bank.

Compare CPU milliseconds, managed allocations and completed thread pool work items per second of IQ. A value above 1× real time indicates headroom for this DSP workload. The benchmark excludes USB, external decoders, squelch, recording and the UI. Run it on an idle machine for repeatable results.

### Decoder logs

To inspect raw sync, idle and call metadata, set the log level for `OpenScanner.Server.Devices.RtlDevice` to `Debug` in the server logging configuration. Use `Information` for routine operation. Decoder parsing and channel quality metrics run at either level.
