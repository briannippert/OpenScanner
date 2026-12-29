# AI server

[OpenScanner.AIServer](https://github.com/briannippert/OpenScanner.AIServer) is a companion server that runs OpenScanner's heavy AI work on a more powerful machine, such as a desktop with a GPU, instead of on the Raspberry Pi. It provides:

- **Transcription**: Whisper speech-to-text, with models kept loaded in memory so clips are transcribed quickly and several at once. OpenScanner sends each channel's name, radio aliases and common street names as a hint, which helps Whisper spell them correctly.
- **AI call analysis**: a local LLM (through [Ollama](https://ollama.com)) reads each transcript for the call type, service, status and a one-line summary. This is what fills the [call map](map.md), the [incident board](incidents.md) and the [daily report](daily-report.md).
- **Location lookup**: addresses, intersections and businesses mentioned in a call are placed on the map using the US Census and OpenStreetMap geocoders.

It is optional. Without it, OpenScanner transcribes on the device and the call map and daily report are unavailable.

!!! note "Formerly OpenScanner.WhisperServer"
    The AI server used to be called OpenScanner.WhisperServer. Rerunning its installer migrates an existing install.

## What you need

- A Linux machine (Ubuntu or Debian recommended) on the same network as OpenScanner.
- An NVIDIA GPU is recommended. A fast CPU works, but analysis and the large Whisper models are much slower without a GPU.

## Install

On the AI server machine:

```bash
git clone https://github.com/briannippert/OpenScanner.AIServer.git
cd OpenScanner.AIServer
chmod +x scripts/*.sh
./scripts/install_service.sh
```

The installer:

1. Installs .NET, cmake and ffmpeg.
2. Asks for a default Whisper model and a port (default **8090**).
3. Builds whisper.cpp, with CUDA if it finds an NVIDIA GPU.
4. Installs Ollama and asks for the analysis model (default `qwen3:4b`).
5. Downloads the models, checks that they load, and starts the `openscanner-ai` service.

Useful options include `--port=NNNN`, `--llm-model=NAME` and `--rebuild-whisper` (after installing CUDA). Run `./scripts/install_service.sh --help` for the full list.

Check that it is running:

```bash
systemctl status openscanner-ai
journalctl -u openscanner-ai -f
```

`http://<ai-server>:8090/health` reports the loaded model and whether a GPU is in use.

## Connect OpenScanner to it

1. In OpenScanner, go to **Settings → Transcription** and set **Backend** to **Remote server**.
2. Enter the **Server URL**, for example `http://192.168.1.100:8090`, and click **Test**.
3. Pick a **Model**. The list comes from the models installed on the AI server.
4. Turn on **AI call analysis**, which appears once OpenScanner sees that the server supports it. See [Call map](map.md#turning-on-ai-call-analysis) for setting each channel's town and analyzing older calls.
5. Optionally set **History calls**: how many earlier calls on the channel are sent with each call, so the AI can tell a follow-up from a new incident (default 10). More calls help it link them but make each answer slower. OpenScanner never sends more than the AI server accepts, which is set on the AI server's **LLM** page (**History calls** and **History text**).

Audio is sent to the AI server and transcripts come back. Nothing leaves your network except the geocoding lookups for call locations.

## Using more than one server

On a busy night, such as during a storm, one AI server can fall behind. To share the work, install the AI server on another machine and add it under **Settings → Transcription → Extra AI servers**.

- **The main server goes first.** It gets every call while it has room. Only when it is busy do calls go to the extra servers, which take turns.
- **Transcription and AI call analysis are both shared.** Each server transcribes up to **Transcription Threads** calls at once (shown when **Backend** is **Local**; by default half of this device's CPU cores) and analyzes one. Calls on the same channel are always analyzed one at a time, so follow-ups are still linked to their incident. Analysis therefore speeds up only when several channels are busy.
- **A server that fails is skipped** for 30 seconds, and its call goes to the next one.

Install the same Whisper **Model** on every server: the setting applies to all of them, and Settings warns when an extra server lacks it. Keep the servers on the same version too, as an older one may analyze calls without their history.

## Updating

Rerun the installer on the AI server. It pulls the latest code, rebuilds and restarts the service:

```bash
./scripts/install_service.sh
```

## Troubleshooting

- **Test fails**: check the URL and port, that `systemctl status openscanner-ai` shows it running, and that the AI server's firewall allows the port.
- **No AI call analysis switch**: the server is an older Whisper-only version. Update it as above.
- **Transcripts or analysis are slow**: check `/health` for `"acceleration": "GPU (CUDA)"`. If you installed the CUDA toolkit after the AI server, rerun the installer with `--rebuild-whisper`.

For configuration details and the server's API, see the [OpenScanner.AIServer README](https://github.com/briannippert/OpenScanner.AIServer#readme).
