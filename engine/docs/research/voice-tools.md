# Voice tools that can drive Kettle on Windows

Written 2026-12-21 for the user's question: *"Is there anything like OpenAI Skydive that runs on Windows and can
access and edit files based on voice commands in real time, to work with the game engine we're building?"*

Kettle builds no voice feature (goal 7). Its entry is `kettle mcp`: an MCP server over stdio. With `--attach`, it
joins the editor the user opened with `kettle share`, and its edits show in the user's view about 1.5 ms later
(see `engine/docs/Agents.md`). So the question is: **which voice tool on Windows can call a local stdio MCP server,
or run commands and edit files, while you talk to it?**

Sources are listed at the end. Many 2026 sources are third-party blogs that disagree on details. Where only a
secondary source backs a claim, it's marked *(unconfirmed)*. Nothing here was installed or tried: this container
runs Linux and has no microphone.

## The short answer

- **"OpenAI Skydive" is real**, and the name is right. It's the computer-use mode in the ChatGPT desktop app that you
  talk to (or type to). It watches your screen as live video and clicks, types and moves between apps. It launched
  on Mac on 2026-12-14 and came to the **Windows** ChatGPT app on 2026-12-18. It's rolling out gradually; Plus and
  Business Standard users get a free holiday trial until 2 January.
- **Skydive works Kettle through the screen, not through MCP.** It clicks the editor much as a person would. It doesn't
  use MCP servers, plugins or skills yet: a community feature request (Dec 2026) asks for exactly that. So it can't
  use `context`, `group`, `undo`, `query` or screenshots taken from the user's camera. Those are what make voice
  edits precise and reversible. Treat it as a curiosity, not the setup to use.
- **Top pick (closest to Skydive, hands-free): ChatGPT Voice in Codex on Windows, with `kettle mcp --attach`
  registered as a stdio MCP server in Codex.** Voice runs on GPT-Live, which is full-duplex: it listens all the
  time and you can interrupt it. It starts, steers and interrupts Codex tasks, and Codex calls Kettle's tools.
  Codex reads local stdio MCP servers from `config.toml`, which the desktop app shares with the CLI.
- **Second pick (most reliable today, cheapest to try): Claude Code with `/voice`, plus `kettle mcp --attach`.**
  This is push-to-talk (hold Space), and the replies come back as text. The MCP path is the one Kettle already
  documents and tests (`mcp-attach`), and it works natively on Windows.
- **What Kettle should add (not built):** a loopback Streamable HTTP transport for `kettle mcp` (for tools that only
  take a URL); a `kettle.exe` on PATH so configs don't need `dotnet <path>.dll`; Windows config snippets for Codex and
  Claude Code in `Agents.md`; and MCP `instructions` telling a voice agent to put each spoken request in a `group` and
  read `context` first. Details are below.

## Survey

Key: **PTT** = push-to-talk. **Always-on** = listens continuously while a session is open. "Local MCP" means it can
start a local stdio MCP server, i.e. `kettle mcp --attach`.

### OpenAI

| Tool | Windows | Listening | Latency | Local MCP / commands / files | Cost | Licence | Maturity |
|---|---|---|---|---|---|---|---|
| **Skydive** (ChatGPT desktop) | Native, since 2026-12-18; gradual rollout | Speak or type; a voice session | Not published; OpenAI says it is "more than 10×" faster than its earlier computer use (one source: 17×/26× by tier) | **No MCP** (feature requested). Works any app by watching the screen and clicking and typing, so it can work an editor or terminal visually. Needs screen, accessibility and microphone permissions | Pro / Business Premium; Plus and Business Standard get a free trial until 2 Jan *(trial limits vary by source)* | Proprietary | Brand new (one week on Windows) |
| **ChatGPT Voice in Codex** (desktop app) | Native, since desktop build 26.715 (2026-07-23) | **Always-on, full-duplex** (GPT-Live); start a "new voice chat" in an empty Codex task | GPT-Live has no published figure. Agora measured it ~205 ms faster at the median than the old Advanced Voice, with a tight tail (P90 ≈ median + 104 ms). Then add the Codex task's own time (seconds) | **Yes, through Codex:** voice delegates to Codex tasks, which use Codex's tools, including stdio MCP servers from `~/.codex/config.toml`, shell commands and file edits | Plus, Pro, Business, Edu, Enterprise; about 6 credits a minute on credit-billed workspaces *(unconfirmed)*, and tasks use normal Codex quota | Proprietary app (the Codex CLI itself is Apache-2.0) | Five months old; Windows MCP has known rough edges (below) |
| **Codex CLI** | Native | Has no voice mode of its own; experimental spacebar dictation was removed in 0.118 (Mar 2026) *(unconfirmed)*. Use Win+H or a dictation app | n/a | Yes: stdio MCP, shell, files | ChatGPT plan or API key | Apache-2.0 | Mature |
| **ChatGPT desktop chat** (not Codex) | Native | Voice mode | as above | The settings list MCP servers, but a late-2026 bug report says Windows local stdio tools are discovered and **not exposed** in chat | ChatGPT plan | Proprietary | Unreliable for local MCP |
| **Realtime API** (`gpt-realtime-*`) | Any OS (it's an API) | Always-on (server VAD) | Speech-to-speech, typically sub-second | **Remote MCP only** (a URL in the session config), which can't reach a local stdio server. The Agents SDK for TypeScript's `RealtimeAgent` takes `mcpServers`, so a local client can bridge (sketch below) | Per token (launch: $32 / 1M audio input tokens, $64 / 1M output); blogs estimate ~$0.03–0.20 a minute | API terms; SDKs MIT | GA since Aug 2025 |

### Anthropic

| Tool | Windows | Listening | Latency | Local MCP / commands / files | Cost | Licence | Maturity |
|---|---|---|---|---|---|---|---|
| **Claude Code `/voice`** | Native (WSL needs WSLg) | **PTT**: hold Space (`/voice hold`, the default) or tap to start and stop (`/voice tap`); rebind with `voice:pushToTalk` | Dictation transcribes on release; then a normal Claude Code turn | **Yes:** stdio MCP (`claude mcp add`), shell, files. The path Kettle documents | Needs a claude.ai login (Pro/Max/Team); not with API-key logins *(per one source)* | Proprietary | Since v2.1.69; mature |
| **Claude desktop: voice mode** | Native | Conversational voice (beta) | Not published | The desktop app runs local stdio MCP servers (`%APPDATA%\Claude\claude_desktop_config.json`). Nothing found confirms that **voice mode** can call them; "giving Claude tasks in voice mode" is listed for Pro and above | All plans (beta) | Proprietary | Beta |
| **Claude desktop: Quick Write / dictation** | Native (2026-12-17, desktop 19.28495.0 or later) | PTT: hold right Ctrl; "Dictate anywhere" types into any app | Not published | Types text only. Pointed at a Claude Code terminal, it becomes a voice front end for it | Free and up | Proprietary | Beta, four days old |

### Windows itself

| Tool | Windows | Listening | Local MCP / commands / files | Notes |
|---|---|---|---|---|
| **Copilot Voice ("Hey Copilot")** + Copilot Actions | Native, opt-in | Wake word | Windows has a native MCP **on-device agent registry** (`odr.exe`) with File Explorer and Settings connectors. Copilot Actions run in a separate agent workspace with approvals. Sources disagree on whether it's preview or GA, and actions on local files are **Copilot+ PC only**. No evidence that Copilot calls arbitrary third-party stdio servers | Not a practical way into Kettle today. Worth watching: if Kettle registered `kettle mcp` with the registry, any registry-aware agent could find it |
| **Windows voice typing (Win+H) / Voice access** | Native, free | PTT (Win+H) or always-on (Voice access) | Types into any window, so it works as a dictation front end for Claude Code or the Codex CLI | The zero-cost baseline |

### Dictation apps (voice into an agent)

These turn speech into text in whatever window has focus. Pair one with Claude Code or the Codex CLI, which do the
acting.

| Tool | Windows | Listening | Cost | Licence | Notes |
|---|---|---|---|---|---|
| **Wispr Flow** | Native | Hotkey PTT or hands-free toggle | Free: 2,000 words a week; Pro $15/month ($12 billed yearly) | Proprietary, cloud | Polished; good at code identifiers |
| **Superwhisper** | Native since Nov–Dec 2025; a few Mac features are missing | Hotkey | Free tier; Pro $8.49/month, $249.99 lifetime | Proprietary; local Whisper models possible | Local models suit an RTX 4070 |
| **Spokenly** | Mac, Windows, Linux, iOS, Android | Hotkey | Free tier | Proprietary | Also runs a local **HTTP** MCP server, so an agent can ask you a question and hear your spoken answer (`codex mcp add spokenly --url http://localhost:51089`) |
| **Talon Voice** | Native | Always-on, command grammar | Free (Patreon for betas) | Proprietary, free | Best for precise hands-free *commands* (it can bind phrases to `kettle do "…"`); steep learning curve |
| **Voice-MCP** (ShiroTsuma) | Windows only | Ctrl+Alt+D dictation; offline speech | Free | Open source *(licence not checked)* | An MCP server that lets Claude Code or Codex speak to you and take dictated answers. Small project |

### Open-source realtime voice agents with MCP clients

Build-your-own: you run a voice pipeline, and it calls `kettle mcp` as an MCP client.

| Framework | Windows | Listening | Local stdio MCP | Cost | Licence | Notes |
|---|---|---|---|---|---|---|
| **Pipecat** (Daily) | Python; runs on Windows | Always-on (VAD), interruptible | **Yes:** `MCPClient` over stdio, SSE or Streamable HTTP, registering the server's tools with the LLM | Free; pay for whichever STT, LLM and TTS you choose, or $0 with local models | BSD-2-Clause | Mature, v1.10+ in Sept 2026. Can be fully local on a 4070 (faster-whisper + a local LLM + Piper or Kokoro TTS) |
| **LiveKit Agents** | Python; runs on Windows | Always-on, turn detection | MCP through `MCPToolset`, Python only; docs show HTTP servers, stdio unconfirmed | Free self-hosted (needs a LiveKit server, or Cloud) | Apache-2.0 | Heavier: built around WebRTC rooms |
| **OpenAI Agents SDK (TS) `RealtimeAgent`** | Node; any OS | Always-on (Realtime API VAD) | `mcpServers` on the agent; the SDK has a stdio MCP client | Realtime API tokens | MIT | The cheapest "realtime sample" to point at Kettle (sketch below) |
| **openSkydive / Opensky** and similar | Mac, Windows, Linux | Voice or text | Desktop control "by voice, text or MCP with any model" | Free | Varies by fork (MIT or Apache-2.0 claimed; ThinkFlowLab's not checked) | Screen-driving clones of Skydive; young and with many look-alikes |

## Recommendation

**Try A first. Keep B as the dependable fallback.** Both use the same `kettle mcp --attach`, so the user can switch
between them.

On latency: Kettle's part is about 1.5 ms (held by the `agent-latency` check). What you feel is the voice model, plus
the agent's reasoning, plus one or two tool calls. Expect roughly 1–2 s from finishing a sentence to seeing a simple
edit in B, and a few seconds in A, where voice hands the work to a Codex task.

### A. ChatGPT Voice in Codex on Windows (hands-free, the closest to Skydive)

Needs a ChatGPT plan that includes Codex Voice (Plus or above) and the ChatGPT/Codex desktop app for Windows.

1. Build Kettle once, in a terminal in the engine checkout:
   `dotnet build engine/hosts/Editor -c Release`
2. Open the project in the editor with a session:
   `dotnet engine/hosts/Editor/bin/Release/net10.0/win-x64/kettle.dll share --project <DIR>`
   Once you're in, it writes `<DIR>/.kettle/attach.json`.
3. Register Kettle with Codex. Edit `%USERPROFILE%\.codex\config.toml`, or in the app go to Settings → MCP servers →
   Add server → STDIO. Use **forward slashes**, or single-quoted TOML strings. A backslash such as `\d` inside a
   double-quoted string breaks the whole file, and that has hung the Store app on startup:
   ```toml
   [mcp_servers.kettle]
   command = "dotnet"
   args = ["C:/Projects/engine/engine/hosts/Editor/bin/Release/net10.0/win-x64/kettle.dll",
           "mcp", "--attach", "--project", "C:/path/to/project", "--name", "voice"]
   ```
4. Restart the app. In a Codex task, check that the `kettle` tools are listed (ask "list your kettle tools").
5. Open a **new empty Codex task**, choose **Start new voice chat**, and talk: *"Look at what I've selected and make
   it twice as tall."* "Undo that" works too, since `undo` takes back only the agent's edits.
6. If a task can't see the tools, try a project-scoped `.codex/config.toml` (trusted projects), or wrap the command in
   `powershell.exe -File kettle-mcp.ps1`. Both are community workarounds for Windows stdio spawn quirks.

Unverified: whether tasks started by voice get the same MCP tools as typed tasks. They should (voice delegates to
normal Codex tasks), but no source shows it with a local server. Test this first.

### B. Claude Code with `/voice` (push-to-talk, the most proven)

1. Steps 1–2 as in A.
2. In the engine checkout (PowerShell):
   ```powershell
   claude mcp add kettle -- dotnet C:/Projects/engine/engine/hosts/Editor/bin/Release/net10.0/win-x64/kettle.dll mcp --attach --project C:/path/to/project --name voice
   ```
3. Allow desktop apps to use the microphone (Windows Settings → Privacy & security → Microphone).
4. In Claude Code, run `/voice` (or `/voice tap` for toggle mode). Hold **Space**, speak, release.
5. Optional, hands-free-ish: use Claude desktop's **Dictate anywhere** (hold right Ctrl), Win+H, Wispr Flow or
   Superwhisper to type into the Claude Code window instead. Add a line to the project's `CLAUDE.md` telling it to
   act without confirming small, undoable edits, and to `group` each request, so that one sentence becomes one
   action.

Not recommended for Kettle: **Skydive** (it clicks the screen, so edits are slower, less exact and outside the
agent's own undo); **Copilot** (no route to a third-party stdio server); and the **Realtime API's own MCP** (remote
URLs only, which would mean exposing Kettle to the internet).

## What Kettle could add (listed, not built)

1. **A loopback Streamable HTTP transport: `kettle mcp --http 127.0.0.1:PORT`**, with a bearer token taken from
   `.kettle/attach.json`. Tools that take only a URL need it: Spokenly-style apps, LiveKit's `MCPToolset`, and the
   ChatGPT desktop chat, where Windows stdio is flaky. Bind to loopback only; never a public tunnel. This is the one
   change that widens the field.
2. **A `kettle` command on PATH on Windows** (an apphost `kettle.exe`, or a `kettle.cmd` shim from a
   `kettle install-cli` step). Every config above then becomes `command = "kettle"`, avoiding `dotnet <long path>.dll`
   and Windows quoting and backslash traps.
3. **Windows snippets in `engine/docs/Agents.md`** for Codex (`config.toml`, forward slashes), Claude Code and Claude
   desktop (`claude_desktop_config.json`). Today the doc shows Linux paths only.
4. **MCP `instructions` in Kettle's `initialize` reply** (a field in the protocol since 2025-03-26), giving
   voice-friendly guidance to whichever agent connects: read `context` to resolve "this" and "that"; put each spoken
   request inside `group begin/end` with a short label; act without confirming, since everything can be undone; keep
   replies to one sentence. That's cheap, and it helps every tool at once.
5. **Later, optionally:** register `kettle mcp` with Windows' on-device agent registry, so Copilot and other
   registry-aware agents can find it. Wait until that API settles out of preview.

## Sketch: a realtime voice client pointed at `kettle mcp` (not built, no keys used)

The cheapest route is a small Node script using the OpenAI Agents SDK for TypeScript (MIT). `RealtimeAgent` takes
`mcpServers`, and the SDK's stdio MCP client starts `kettle mcp --attach` as a child process, so the Realtime model's
function calls go to Kettle's tools locally. The Realtime API's *own* MCP support takes only remote URLs, which is
why the bridge runs on the user's machine.

```ts
// voice-kettle.ts: a sketch, untested. Requires @openai/agents (+ realtime), an OPENAI_API_KEY at run time.
import { RealtimeAgent, RealtimeSession } from '@openai/agents/realtime';
import { MCPServerStdio } from '@openai/agents';

const kettle = new MCPServerStdio({
  name: 'kettle',
  fullCommand: 'dotnet C:/…/win-x64/kettle.dll mcp --attach --project C:/path/to/project --name voice',
});
await kettle.connect();

const agent = new RealtimeAgent({
  name: 'Kettle voice',
  instructions: 'You edit the user\'s open game in Kettle. Read `context` for "this/that/over there". ' +
                'Wrap each request in group begin/end. Act; don\'t ask. Answer in one short sentence.',
  mcpServers: [kettle],
});

const session = new RealtimeSession(agent, { model: 'gpt-realtime', transport: 'websocket' });
await session.connect({ apiKey: process.env.OPENAI_API_KEY! });
// Audio: feed 24 kHz PCM16 mic frames with session.sendAudio(buf), and play 'audio' events.
// On Windows, a small native mic/speaker package or an ffmpeg/sox pipe does this; in a browser, the WebRTC transport
// handles audio itself, but then the MCP server has to be reached over HTTP (Kettle change 1).
```

Check before relying on it: whether `RealtimeSession` in Node forwards `mcpServers` tools in the installed SDK
version (the reference documents the property, but no example with a stdio server was found); and the audio plumbing.

**A $0 alternative on the user's RTX 4070:** Pipecat (BSD-2) with local faster-whisper for speech-to-text, a local
LLM that is good at tool calling (through Ollama or llama.cpp), Piper or Kokoro for text-to-speech, and Pipecat's
`MCPClient` with `StdioServerParameters(command="dotnet", args=[…, "mcp", "--attach", …])`. No API keys, nothing
leaves the PC. Small local models are weaker at multi-step tool use, though: good for "make it taller" and worse
for "lay out a village".

## Sources

- Skydive: [OpenAI: Meet Skydive](https://openai.com/index/meet-skydive/) ·
  [OpenAI on X (Mac launch)](https://x.com/OpenAI/status/2132557293476823050) ·
  [OpenAI on X (rollout and Windows "soon")](https://x.com/OpenAI/status/2132557299093017008) ·
  [CNBC, 2026-12-14](https://www.cnbc.com/2026/12/14/openai-rolls-out-skydive-lets-users-control-computer-by-talking-to-it.html) ·
  [Neowin: Skydive on Windows](https://www.neowin.net/news/openai-brings-chatgpts-skydive-to-windows-offers-free-access-to-plus-users/) ·
  [Digit: Windows setup](https://www.digit.in/news/general/chatgpts-skydive-computer-control-now-available-on-windows-here-is-how-to-set-it-up.html) ·
  [ContextBolt: Skydive on Windows](https://contextbolt.com/blog/chatgpt-skydive-windows/) ·
  [Zapier explainer](https://zapier.com/blog/openai-skydive/) ·
  [DataCamp explainer](https://www.datacamp.com/blog/openai-skydive) ·
  [ChatGPT release notes](https://help.openai.com/en/articles/6825453-chatgpt-release-notes) ·
  [Feature request: MCP in Skydive](https://community.openai.com/t/feature-request-native-access-to-skills-plugins-and-mcps-in-skydive/1443585) ·
  [mcp.so: Skydive vs MCP](https://mcp.so/blog/openai-skydive-vs-mcp)
- Codex and voice: [Codex MCP docs](https://developers.openai.com/codex/mcp) ·
  [Digital Applied: ChatGPT Voice drives Codex](https://www.digitalapplied.com/blog/chatgpt-voice-desktop-codex-hands-free-agentic-coding) ·
  [SaaS Sentinel, 2026-07-26](https://saassentinel.com/2026/07/26/openai-adds-full-duplex-voice-control-to-codex-and-chatgpt-desktop/) ·
  [OpenAI: GPT-Live](https://openai.com/index/continuous-voice-interaction-with-gpt-live) ·
  [Agora: GPT-Live latency measured](https://prod.agora.io/en/blog/openai-didnt-publish-gpt-lives-latency-so-we-measured-it) ·
  [Spokenly: Codex voice](https://spokenly.app/blog/voice-dictation-for-developers/codex) ·
  [Codex CLI realtime sessions](https://codex.danielvaughan.com/2026/03/31/codex-cli-realtime-sessions-voice-transcription/) ·
  [Bug: TOML backslash hangs Codex desktop](https://community.openai.com/t/codex-desktop-app-hangs-on-startup-when-config-toml-contains-invalid-toml-escape-in-mcp-windows-path/1389631) ·
  [Windows stdio MCP thread](https://community.openai.com/t/how-to-configure-codex-ide-mcp-on-windows/1362722) ·
  [Issue: ChatGPT desktop local MCP tools not exposed](https://github.com/openai/codex/issues/38162)
- Realtime API: [Introducing gpt-realtime](https://openai.com/index/introducing-gpt-realtime/) ·
  [Agents SDK TS: RealtimeAgent](https://openai.github.io/openai-agents-js/openai/agents/openai/namespaces/realtime/classes/realtimeagent/) ·
  [Agents SDK TS: MCP guide](https://openai.github.io/openai-agents-js/ja/guides/mcp) ·
  [Agents SDK Python: realtime guide](https://openai.github.io/openai-agents-python/beta/realtime/guide/) ·
  [Cookbook: MCP-powered voice agents](https://developers.openai.com/cookbook/examples/partners/mcp_powered_voice_agents/mcp_powered_agents_cookbook) ·
  [Fora Soft: Realtime pricing](https://www.forasoft.com/blog/article/openai-realtime-api-pricing)
- Claude: [Claude Code voice dictation docs](https://code.claude.com/docs/en/voice-dictation) ·
  [Claude help: voice mode](https://support.claude.com/en/articles/11101966-use-voice-mode) ·
  [WinBuzzer: Claude dictation and Quick Write, 2026-12-18](https://winbuzzer.com/2026/12/18/claude-adds-voice-dictation-and-drafting-across-desktop-apps-xcxwbn/) ·
  [Claude Desktop MCP config](https://mcpstepbystep.com/learn/claude-desktop/) ·
  [VoiceMode on Windows (WSL2)](https://medium.com/@sankeththesmasher/running-voicemode-with-claude-code-on-windows-using-wsl2-23c9be3e6ca8)
- Windows: [Microsoft: Ignite 2025 Copilot and agent experiences](https://techcommunity.microsoft.com/blog/windows-itpro-blog/evolving-windows-new-copilot-and-ai-experiences-at-ignite-2025/4469466) ·
  [Windows blog: every Windows 11 PC an AI PC](https://blogs.windows.com/windowsexperience/2025/10/16/making-every-windows-11-pc-an-ai-pc/) ·
  [Windows Forum: native MCP and agent connectors](https://windowsforum.com/threads/windows-11-insider-preview-26220-7344-adds-native-mcp-and-agent-connectors.392323/) ·
  [Zylos: Windows agent platform at Build 2026](https://zylos.ai/zh/research/2026-06-24-windows-ai-agent-platform-build-2026/)
- Dictation: [Wispr Flow pricing](https://zackproser.com/blog/wisprflow-pricing-guide-2026) ·
  [Superwhisper for Windows](https://superwhisper.com/windows) ·
  [AlternativeTo: Superwhisper Windows launch](https://alternativeto.net/news/2025/12/ai-powered-transcription-tool-superwhisper-has-officially-launched-a-windows-version) ·
  [Lume: Superwhisper pricing](https://lumevoice.com/blog/superwhisper-pricing-2026-worth-it) ·
  [Voice-MCP for Windows](https://github.com/ShiroTsuma/Voice-MCP) ·
  [Best dictation apps for Windows](https://www.getvoibe.com/resources/best-ai-dictation-apps-windows/)
- Open-source voice agents: [Pipecat](https://github.com/pipecat-ai/pipecat) ·
  [Pipecat vs LiveKit Agents](https://trembit.com/blog/pipecat-vs-livekit-agents/) ·
  [Voice agents in production, 2026](https://www.reactify-solutions.com/articles/voice-ai-agents-production-2026) ·
  [openSkydive](https://github.com/ThinkFlowLab/openSkydive) ·
  [Opensky](https://alphasignal.ai/repo/opensky-challenges-openai-s-skydive-with-open-source-desktop-agent-on-any-os)
