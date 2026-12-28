[![SSA Icon](SuperSimpleAgentGUI/ssa.ico)](SuperSimpleAgentGUI/ssa.ico)

### SuperSimpleAgent

*AI Chatbot/Agent for Windows XP+*

## About

SuperSimpleAgent is a lightweight C# CLI and GUI application that makes LLMs accessible on both legacy and modern Windows systems. The software is designed to work with OpenAI-compatible endpoints and can be extended via a tool system.

This project is a continuation of the original [SimpleLLMChat](https://github.com/randomNinja64/SimpleLLMChat) by [randomNinja64](https://github.com/randomNinja64), extended with session management, context compaction, tool approval modes, and hardened tool execution. The fork is maintained by [amzor030285-lab](https://github.com/amzor030285-lab). See [Credits](#credits).

This fork maintains its own version series (starting at 1.0.0), independent of upstream SimpleLLMChat releases.

## Features

-   **Customizable GUI** - The GUI's colors and fonts can be customized, with light/dark themes and several built-in palettes, including `xp` — a Windows Luna-like palette (`#ECE9D8` window, `#003C74` accents) for nostalgia on Windows 7 and later. On actual Windows XP the `system` theme already gives the native Luna look.
-   **GUI/CLI Modes** - The software can be used either via its REPL CLI or a GUI wrapper.
-   **Image Support** - Images can be passed to supported models via both the CLI and GUI.
-   **Markdown Rendering** - The GUI renders Markdown, including copyable code blocks.
-   **OpenAI-Compatible Endpoint Support** - In addition to OpenAI, any service/server offering the OpenAI v1 chat endpoint can be used, including [llama.cpp](https://github.com/ggerganov/llama.cpp) and [LM Studio](https://lmstudio.ai/).
-   **Retrieval Augmented Generation (RAG)** - Retrieve information from documents via a local knowledge folder (see [RAG](#configuration)). While indexing, the GUI distinguishes scanning files from embedding chunks (`Embedding... N/M`) and reports progress one batch at a time.
-   **Script-Friendly** - Output without tool calls, tool outputs, and reasoning can be piped out of the CLI using the `-o` or `--output-only` flag.
-   **Streaming Responses** - Responses are streamed from the LLM server in real-time.
-   **Context Compaction** - Long chats are managed automatically before the context window fills: old tool output is dropped first, then the old part of the conversation is summarized into a recap (the newest ~8k tokens are kept verbatim) before anything is destroyed, with bounded truncation only as a last resort. Your latest message is never summarized or clipped — even after a long tool run, the model receives exactly what you typed. `/compact` and `/compactfull` run the same passes on demand.
-   **Session Management** - Sessions can be saved, loaded, renamed and deleted (`/save`, `/load`, `/sessions`, `/rename`, `/delete`). The current chat is mirrored to a `lastsession` file after every turn and restored automatically on the next launch. Each chat gets a human-readable title from the first message you typed (whitespace collapsed, 60 characters plus an ellipsis, cut at a word boundary); it names `/save` without an argument, appears in the session lists and in the window title, and is stored in the session file. Old files without a title still load and get their title from their first message. The GUI's left sidebar lists saved chats grouped by Today / Yesterday / Older; clicking one loads it, and switching during a running answer is refused.
-   **Scheduled Tasks** - The GUI runs prompts on a schedule (`at <time|offset>`, `every <interval>`, or a 5-field cron expression / `@hourly`-style alias). Each task runs as a separate headless CLI pass into its own session file, independent of the live chat, and keeps a per-task run history with the last output.
-   **Tool Approval** - Tool calls can be gated: `config` (default, prompts for the tools listed in `toolsrequiringapproval`), `ask` (prompts for every tool call), `auto` (never prompts by itself; with the exec auto-reviewer on — new installs write `autoreviewenabled=1` — unbindable `run_shell_command` calls are judged by the reviewer in context (binding only guards commands that resolve to one executable) and reviewer `ask` verdicts or repeated denials prompt you; with a Jev gate configured, a call it declines is first handed back to the model for up to `jevretrylimit` rewrites, then to you), or `plan` (read-only). Set via `--approval` (CLI), `/approval` or `/plan on|off` (REPL), or the toggle button in the GUI, which cycles `ask` -> `auto` -> `config` -> `plan`. The GUI writes the mode into `LLMSettings.ini` (`approvalmode`), so it survives a restart, and the button follows the CLI when the mode is changed from the CLI prompt.
-   **Plan Mode** - A read-only phase for planning work. The model may read files, search the web, inspect windows and query memory or skills; the only thing it may write is `plans\plan.md` next to the executable, where it puts the plan for you to read and approve. Anything that could change state - shell commands, scripts, downloads, edits, deletes, window clicks and keystrokes - is refused before the tool starts, so a plan cannot quietly become an edit. Turning plan mode off returns the button to `ask`.
-   **Encrypted Settings** - API keys are stored on disk protected with Windows DPAPI instead of plain text.
-   **Bounded Execution** - File reads and process output are capped so a single huge result cannot exhaust memory, and every tool runs in a Windows job object so cancel or timeout kills the whole process tree, not just the direct child.
-   **Tools** - A modular, extensible tool system is available. For information about the included tools, see [Tools](#tools).
-   **MCP Servers** - External [Model Context Protocol](https://modelcontextprotocol.io/) servers can be configured in `mcp.json` beside the executables (see [MCP Servers](#mcp-servers)). Their tools appear in the model alongside the built-in ones as `Server__tool`, are discovered once and cached in an `MCP` folder, and can be enabled or given a timeout just like built-in tools. Stdio servers run as local executables; Streamable HTTP servers use HTTPS (loopback HTTP is allowed) with a bearer token or OAuth 2.0 (PKCE) login, and on Windows XP the HTTP transport falls back to the bundled `curl.exe`.

## Requirements

-   Access to the OpenAI API or a compatible LLM server
    -   **Note**: If your server or endpoint requires modern TLS that the OS does not support, a `curl.exe` and `curl-ca-bundle.crt` can be placed in the same folder as the application executable as a fallback (already included in the release build).
-   Windows XP (SP3 recommended) or later

## Setup

To use the application, download the latest release, extract it, and run the appropriate executable from the `SuperSimpleAgent` folder.

On first launch of `SuperSimpleAgentGUI.exe`, if `LLMSettings.ini` does not exist next to the executable, a setup wizard walks through System settings. Settings can also be changed later via Options.

Once configured, the software can be used via the `SuperSimpleAgentCLI.exe` or `SuperSimpleAgentGUI.exe` executables.

## Building

The project can be built via the included `build.bat` script (Visual Studio/Visual Studio Build Tools/MSBuild required).

Alternatively, the project can be built using the `SuperSimpleAgent.sln` file directly in Visual Studio.

Both methods require the .NET 4.0 Targeting Pack to be installed.

On a fresh clone run `nuget restore SuperSimpleAgent.sln` once: the projects reference Newtonsoft.Json 13.0.4 through `packages.config` into the gitignored `packages\` folder.

**Note**: Builds generated using these methods include only the core executables by default. Optional binaries (`7za.exe`, `grep.exe` and its DLLs, `curl.exe`, `curl-ca-bundle.crt`, `yt-dlp.exe`) are packaged when present under `deps\` or can be manually placed beside the matching tool's executable. Optional binaries are specified in [Tools](#tools).

**Note**: There is no CI. The target is the .NET 4.0 Client Profile (Windows XP+), which GitHub-hosted runners cannot build; `build-and-test.bat` from the repo root is the canonical pipeline, and `AGENTS.md` documents the full build/test protocol and known harness quirks.

## Tests

Test projects live under `Tests\` and are not included in release builds. There are ten suites: FileTools, MemoryTools, SkillTools, ShellTools, PythonTools, WebTools, DesktopTools, SearchTools, SuperSimpleAgentCLI, and SuperSimpleAgentGUI. From the repo root, run:

```
build-and-test.bat
```

which builds the product and test projects, stages the release, and runs every suite. To run a single suite, pass its name (`build-and-test.bat SuperSimpleAgentCLI`). Alternatively, `build-tests.bat` rebuilds and stages the test binaries and `run-tests.bat [Suite]` runs the already-built suites; logs are written under `Tests\logs\`.

**Note**: For cases that need external executables (7za, grep, cURL, YT-DLP), either put them in `deps\` before `build-tests.bat`, or place them beside the matching tool executable before `run-tests.bat`.

## Configuration

On first use, if `LLMSettings.ini` does not exist, the GUI setup wizard creates it from System settings. Appearance, RAG, Tools, and other options can be changed later via Options or by editing the INI manually. The options available within the INI file are as follows:

**Appearance**

-   `assistantname`: Display name for assistant responses (default `LLM`)
-   `codeblockfontfamily`: Font used for rendering code blocks in the GUI
-   `customfontfamily`: Font used for all non-code block text in the GUI
-   `fontsize`: Font size for chat and input text
-   `markdownparsing`: Enables/disables Markdown rendering in the GUI (`1` or `0`)
-   `historysidebar`: Shows the saved-chat sidebar on the left (`1`, default) or hides it (`0`); the clock button in the toolbar toggles it and writes this key. Each row shows the chat title (full text on hover) and the exact save date+time with the message count; clicking the already-open chat does nothing, a chat switch is refused while one is in flight, and leaving a chat you did not write to does not change its save date (saving unchanged content is a no-op)
-   `thinkingdisplay`: Model reasoning appearance (`shown`, `collapsed`, or `hidden`; default `collapsed`)
-   `toolcalldisplay`: Model tool call appearance (`shown`, `collapsed`, or `hidden`; default `collapsed`)
-   `tooloutputdisplay`: Tool result appearance (`shown`, `collapsed`, or `hidden`; default `shown`)

**RAG**

-   `ragenabled`: Enables RAG (`1` or `0`, default off)
-   `historyragenabled`: Enables RAG over saved chats (`1` or `0`, default off). Past sessions are indexed into a separate index and their relevant excerpts are injected as hidden context for the next prompt; the chat that is currently open (the `lastsession` mirror and whatever name it was last saved or loaded under) is never retrieved
-   `historyragcount`: How many past-chat excerpts to inject per prompt (default `3`)
-   `historyragminscore`: Minimum cosine score for a past-chat excerpt (default `0.35`)
-   `ragallowedextensions`: Comma-separated file extensions to index (blank = built-in defaults)
-   `indexchunkoverlap`: Chunk overlap in lines (default `10`)
-   `indexchunklines`: Chunk size in lines (default `60`)
-   `embeddingsapikey`: Embeddings API key (`apikey` if blank)
-   `embeddingsendpoint`: Embeddings API base URL (`llmserver` if blank)
-   `embeddingsmodel`: Embeddings model name (required)
-   `ragknowledgepath`: Knowledge folder path (`knowledge` folder next to EXE by default)
-   `ragmaxsnippetlength`: Max characters per chunk for embedding/injection (default `2000`)
-   `ragmaxresults`: Number of chunks to retrieve per search (default `5`)
-   `ragretrievemode`: When to retrieve information from knowledge (`everyturn` or `newchat`) (default: `newchat`)

**System**

-   `apikey`: API key (if required by model provider)
-   `chatpath`: Chat completions path appended to `llmserver`. Leave empty and the CLI detects it from the endpoint, which is right for every provider that keeps the version in the base URL
-   `llmserver`: Base URL of the OpenAI-compatible endpoint
-   `model`: Model name to use for text generation (if supported by the endpoint)
-   `sysprompt`: System prompt for the LLM
-   `contextWindowSize`: If known, can be set here to enable automatic context management when context fills
-   `approvalmode`: Tool approval mode (`ask`, `auto`, `config`, or `plan`; default `config`). The GUI button in the bottom-left corner writes this key when you click it, so the mode survives a restart and a `/reload` (saving `Options`, applying a preset, building the index) picks it up instead of falling back to the default. When a call needs confirmation, the GUI opens a `Tool Call` window with the tool name, its confidence (when a Jev gate reported one and `showjevconfidence` is on) and the full arguments in a scrollable monospace field; the initial focus is on **No**, and Enter/Space/Esc all deny — approving takes an explicit click on **Yes**
-   `streamstalltimeout`: Seconds a stream may stay silent before it is abandoned (default `120`)
-   `requesttimeout`: Seconds before the whole request is abandoned (default `300`)
-   `repetitionguard`: Stop a generation that has degenerated into repeating the same block of text (default `0`, off). How prone a model is to loop is a property of the model, so this is off by default and enabled per model in `Options` -> `System`, next to `Context Window Size`

**Workspace**

-   `workspaceenabled`: Read project instructions (`AGENTS.md`, `CLAUDE.md`) and keep project state inside the workspace (`1` or `0`, default on). `0` restores the pre-workspace behavior exactly: no instructions are injected and every state folder stays beside the EXE. Editable in `Options` -> `Workspace`
-   `workspacepath`: Workspace folder. When set, the instruction files are read from it (marked trusted, because the user picked the folder) and the mutable state - sessions, memories, skills, plans, knowledge and the RAG index - moves into `<workspace>\.ssa\...`. The whole structure (`sessions`, `memories`, `skills`, `plans`, `knowledge`, `rag-index`) is created empty as soon as the folder is configured, so it can be filled right away; files that already sit beside the EXE are never moved automatically. Empty means the launch folder is used for instructions only: `AGENTS.md` / `CLAUDE.md` are read from the folder the CLI was started in (the GUI starts the CLI in its install folder), the content is marked untrusted, and no `.ssa` folder is created. `LLMSettings.ini` and the guard rules always stay beside the EXE, never in the workspace, so a workspace file cannot weaken its own guard. An explicit `ragknowledgepath`, `memoriesdirectory` or `skillsdirectory` still wins over the workspace folder; the last two are edited under `Options` -> `Workspace` and are empty by default. A configured folder that no longer exists injects nothing and leaves the state beside the EXE; it does not silently fall back to the launch folder
-   `workspacemaxkb`: Total size budget in kilobytes for the injected instruction files (default `32`, the same budget Codex applies to `project_doc_max_bytes`). Content beyond the budget is cut and an explicit `[... truncated N bytes of M total ...]` marker is injected, so a rule never disappears silently; the truncation is also shown in the CLI banner and in `Options` -> `Workspace`

**Tools**

-   `tools`: Comma-separated list of tools the AI is allowed to use
-   `toolsrequiringapproval`: Comma-separated list of tools that require manual approval for the AI to use in `config` mode (default: `run_shell_command`, `download_file`, `run_python_script` - the tools that execute arbitrary code or fetch external content)
-   `maxconsecutivefailedtoolcalls`: Maximum number of tool calls that can fail in a row before the turn is stopped (default `10`; `0` = off)
-   `autoguardenabled`: Safety guard for unattended tool execution in `auto`/`config` modes: a deterministic rule set in `guardrules.json` blocks dangerous shell commands (disk formatting, shutdown, remote-code runners, registry/service/user changes, pipe-to-shell and exfiltration patterns) and file operations on protected system paths. A blocked call is not executed - the model gets an error with the rule id and a reason and continues. Three blocks of the same reversible rule stop the turn; an irreversible/remote-execution block taints the turn, and the next block of any kind stops it (default `1`, on; `0` = off). Never active in `ask` mode (the human is the gate) or `plan` mode
-   `autoreviewenabled`: Exec auto-reviewer in `auto` mode only. The main model judges each `run_shell_command` call in the context of the user's goal and recent messages, answering `allow` (runs once, low/medium risk only), `deny` (the model gets the reason and must find a safer form) or `ask` (the human is prompted). Commands that resolve to a file (absolute path, relative path, or a bare name found on PATH) are bound to that file's path and SHA-256, which ShellTools re-verifies immediately before spawn; commands that do not resolve (built-ins, pipes, redirections, chains, nested shells) are judged by the reviewer in context instead of being denied outright. Three consecutive reviewer denials escalate to a human. Independent of the Jev gate and the safety guard: all three can be on at once, and the strictest verdict wins (new installs write `autoreviewenabled=1`; an ini without the key keeps the old no-reviewer behaviour; `0` = off)
-   `autoreviewtools`: Comma-separated tools the reviewer judges in `auto` mode (default: `run_shell_command`). Only `run_shell_command` and `run_python_script` are reviewable; other names are ignored.
-   `autoreviewtimeoutms`: Milliseconds the reviewer may take before falling back to a human prompt (default `30000`; values below `1000` are clamped to `1000`)
-   `autoreviewmaxdenials`: Consecutive reviewer denials before escalating to a human (default `3`; `0` = never escalate)
-   `autoreviewmodel`: Model for reviewer calls (empty = the main `model` on the same endpoint)
-   `tooltimeout.<toolname>`: Timeout for a tool call in seconds. For MCP tools the name is the `Server__tool` id; when unset or `0`, an MCP call defaults to 30 seconds (unlike built-in tools, an unbounded MCP call would hang forever)
-   `mcpmaxoutputlength`: Maximum characters of an MCP tool's text result before it is capped head+tail with a marker and the full text is offloaded to a temp file readable in parts with `read_file` (offset), exactly like process tools (default `20000`; `0` = no limit)
-   `redactsecrets`: Mask credentials in tool output before the output reaches the model. Provider keys (OpenAI/Anthropic, AWS, GitHub, GitLab, Slack, Google, Stripe, Hugging Face, npm), JWTs, `Bearer` tokens, PEM private key blocks, `api_key = ...`-style assignments and the password part of a URL are replaced with a `[REDACTED:<kind>]` marker; the API keys configured in `LLMSettings.ini` are masked as well, since no pattern can recognise them. The masked text is what the model sees, what the session file stores and what the API request carries, so a secret read from a file does not travel to a third-party endpoint (default `1`, on; `0` = off)
-   `jevbaseurl`: Full URL of a System One decision endpoint (`/v1/systemone`), e.g. `http://127.0.0.1:11434/v1/systemone` for an Ollama decision model (`ollama pull nimble`) or `http://127.0.0.1:8080/v1/systemone` for a llama.cpp decision model. When set, a small decision model answers the tool-approval question before the human does: an explicit `allow` runs the call without prompting (shown as `[tool auto allowed, confidence 0.97]`); a `confirm` in `auto` mode is handed back to the model for up to `jevretrylimit` rewrites (see below) and then to the human; any other answer, a produced error, or a failed request falls back to the normal approval prompt. The request carries the tool name, description and arguments, the workspace root, the user's request (`goal`), and the last few messages, so the gate judges the call against what was actually asked and where it would run. In every mode a disabled tool call skips the gate, `plan` mode keeps refusing calls at the registry level, and the safety guard still screens the calls it screened before, so the gate never bypasses it (default empty, off)
-   `jevmodel`: Model name sent to the decision endpoint (e.g. the decision model's name in llama.cpp router mode; default empty, the endpoint's default)
-   `jevapikey`: API key for the decision endpoint, stored DPAPI-protected like `apikey` (default empty)
-   `showjevconfidence`: Show the gate's confidence on the `auto allowed` line and in the approval prompt (`Jev confidence: 0.30`); display only, it never gates the decision (default `1`, on)
-   `jevscreenask`: Consult the gate for every tool call in `ask` mode (default `1`, on)
-   `jevscreenconfig`: Consult the gate for every tool call in `config` mode, including the tools outside `toolsrequiringapproval` (default `1`, on)
-   `jevscreenauto`: Consult the gate for every tool call in `auto` mode; a `confirm` is then handed to the human, so an attended call never runs without either an `allow` or an explicit `Y` (default `1`, on). Set `0` to restore the old behaviour: `auto` runs unattended and never consults the gate
-   `jevretrylimit`: In `auto` mode, how many times a call the gate declined (`confirm`) is handed back to the model to be rewritten into a narrower, safer variant before the human is asked (default `3`; `0` = ask the human at once, the old behaviour). A retry never executes the declined call: the model receives an error result and the next call is screened again from scratch. An identical repeat skips the remaining budget, and a gate that did not answer (dead endpoint, malformed reply, unknown choice) is never retried - it falls straight through to the human prompt. Shown as `Auto-mode retries after the gate declines a call` in `Options` -> `System`

Tool-specific configuration options for the included tools are available in the [Tools](#tools) section.

## MCP Servers

External MCP servers are configured in `mcp.json` beside the executables (the GUI's Options -> **MCP** page edits it; hand-editing is also supported). Servers are keyed by name under `mcpServers`:

```json
{
  "mcpServers": {
    "LocalTools": {
      "command": "C:\\tools\\mcp-server.exe",
      "args": ["--flag"],
      "env": { "API_KEY": "value" }
    },
    "RemoteTools": {
      "type": "http",
      "url": "https://example.org/mcp",
      "headers": { "X-Api-Key": "value" },
      "bearer": "token"
    }
  }
}
```

-   A server with a `command` (no `type`/`url`) is a **stdio** server: an executable run with the given `args` and `env` environment variables. A server with a `url` is a **Streamable HTTP** server; only HTTPS is accepted (plain HTTP is allowed for loopback addresses only).
-   Remote servers authenticate with a `bearer` token, or with OAuth 2.0 when `"oauth": true` (plus optional `clientId`, `clientSecret`, `scope`, `callbackPort`). When OAuth is on, a bearer token is ignored. The GUI's MCP page has an Authenticate button that runs the browser login (PKCE) and stores the tokens; OAuth takes precedence over a stored bearer token.
-   Discovered tools are cached in an `MCP` folder beside the executables, keyed by the server's configuration, so later launches reuse them without reconnecting. A server's tools appear to the model as `Server__tool` (the server name, a `__` separator, and the tool name, hashed when it would exceed 64 characters) and are enabled through the usual `tools` list; `tooltimeout.Server__tool` sets their timeout (30 seconds when unset).
-   MCP tools are hidden in plan mode and refused there, because a call can change state. The GUI's MCP page lists servers, edits them, and has a Test/Refresh button that reconnects and re-discovers tools.
-   Secrets written by the GUI (`bearer`, `clientSecret`, and OAuth tokens in `mcp-oauth-tokens.json`) are DPAPI-protected on disk; hand-edited plaintext values are accepted and read as-is. `env` and `headers` stay plaintext - they are trusted exactly like `mcp.json` itself.

## Usage

**GUI**: To launch the GUI interface, open `SuperSimpleAgentGUI.exe`.

-   To adjust application settings, select `Options`. The category list on the left switches between pages; the System page holds the model, its context size, saved presets for a provider plus model combination, and the per-model `Stop repetitive output automatically` guard.
-   To attach an image, press the image attachment button (camera icon) and choose a file using the file picker.
-   To clear the chat, press `Clear Chat`.
-   To send a message, type it into the input box and press `Enter` or `Send`. To create multi-line messages, press `Shift+Enter`.
-   The button in the bottom-left corner cycles the tool approval mode (`ask` -> `auto` -> `config` -> `plan`); the compaction button in the header runs a full compaction (equivalent to `/compactfull`).
-   To manage scheduled tasks, press the clock icon in the header. Add a task by choosing a name, a schedule and a prompt. The schedule is picked with a small builder rather than typed in: one-shot (`at`, either "after N" or an exact local date/time), recurring (`every N`), or cron (daily / weekdays / weekly / monthly presets, or a custom 5-field expression). It validates as you type and shows the exact expression plus the next run time before you can add. Then enable/disable, remove, or inspect a task's next run, last status and recent runs.

**CLI**: To run the CLI in interactive/REPL mode, open `SuperSimpleAgentCLI.exe` directly or from a terminal.

The input line supports shell-style editing: arrow keys, `Home`/`End`, `Delete` and `Backspace`, `Tab` completing the leading `/command` word (repeat it to cycle through the matches), and `Up`/`Down` walking the input history. An unknown `/...` word prints a hint pointing at `/help` instead of being sent to the model.

Interactive mode provides the following commands:

-   `/approval [ask|auto|config|plan]`: Gets or sets the tool approval mode
-   `/buildindex`: Reconciles the knowledge index (adds/updates/removes changed files)
-   `/clear`: Clears chat context
-   `/clearindex`: Clears the on-disk knowledge index
-   `/compact`: Drops old tool messages
-   `/compactfull`: Full compaction (micro-compaction plus summarization of the old conversation)
-   `/delete name`: Deletes a saved session
-   `/exit`: Exits the application
-   `/help`: Repeats the command list on screen
-   `/image`: Sends an image to the model alongside the next message, used as `/image "path" prompt`
-   `/load keyword`: Loads a saved session
-   `/plan [on|off]`: Shortcut for read-only plan mode (`/plan` alone reports the current state)
-   `/reasoning`: Sets reasoning effort for supported models (`none`, `minimal`, `low`, `medium`, `high`, `xhigh`); `/reasoning` alone uses the API default
-   `/reload`: Reloads configuration in place (doesn't clear chat)
-   `/rename old new`: Renames a saved session
-   `/save [name]`: Saves the current session
-   `/sessions`: Lists saved sessions

The application can also be used in a non-interactive mode.

For a single prompt, use `SuperSimpleAgentCLI.exe <prompt>`.

To pass in an image alongside a prompt, use `SuperSimpleAgentCLI.exe --image <path> <prompt>`.

CLI mode provides the following additional flags:

-   `--no-banners`: Suppresses instructional prompts
-   `--session name`: For a one-shot prompt, loads `name` (instead of the default `lastsession`) and saves the conversation back to it when done, so a scheduled or scripted run does not disturb the interactive session
-   `-o`, `--output-only`: Outputs only the model's response text (no thinking, tool-call, or tool-output UI). Tools that do not require approval still run silently. If the model calls a tool that requires approval, the session ends with `Error: Model called <tool> which requires approval`.
-   `--reasoning-effort`: Sets initial reasoning effort for supported models (`none`, `minimal`, `low`, `medium`, `high`, `xhigh`)
-   `--approval ask|auto|config|plan`: Sets the initial tool approval mode

## Tools

SuperSimpleAgent includes the following 7 tool packages:

-   File Tools
    -   Tools
        -   `copy_file`: Copies a file from one location to another
        -   `delete_file`: Deletes a file from the file system
        -   `edit_file`: Replaces exact text in an existing file via one or more old\_string/new\_string edits
        -   `extract_file`: Extracts an archive to a destination directory
        -   `grep_search`: Recursively searches files for a regex pattern and reports every hit as `path:line: text`
        -   `list_directory`: Lists all files and subdirectories in a given directory
        -   `move_file`: Moves a file from one location to another
        -   `read_file`: Reads the contents of a local file (bounded excerpt of a configurable size)
        -   `write_file`: Writes contents to a local file
    -   Configuration Options
        -   `maxFileContentLength`: Maximum number of characters to read from a file or return from `grep_search` (default: `8000`)
    -   Dependencies
        -   `7za.exe`: used to extract archives
        -   `grep.exe` (+ `libiconv2.dll`, `libintl3.dll`, `pcre3.dll`, `regex2.dll`): used by `grep_search` (GnuWin32 GNU grep)
-   Memory Tools
    -   Tools
        -   `delete_memory`: Deletes a saved memory entry
        -   `list_memories`: Lists the names of all saved memory entries
        -   `recall_memory`: Reads a saved memory entry
        -   `save_memory`: Saves or updates a memory entry
        -   `search_memories`: Searches all memory entries by keyword
    -   Configuration Options
        -   `memoriesDirectory`: Directory for memory `.md` files. Empty (the default) means `<workspace>\.ssa\memories` when a workspace owns the state, otherwise the `memories` folder next to `MemoryTools.exe`. It is not shown on this page any more: edit it under `Options` -> `Workspace`, where the effective folder is displayed
        -   `maxContentLength`: Maximum length of a memory entry (in characters) (default: `2000`)
        -   `maxMemories`: Maximum number of memories to store (default: `50`)
    -   Context Injector
        -   `get_memory_context`: Creates a summary of saved memories to be injected into the system prompt
-   Python Tools
    -   Tools
        -   `run_python_script`: Creates and executes a Python script
    -   Dependencies
        -   Python must be installed and available on PATH.
-   Shell Tools
    -   Tools
        -   `run_shell_command`: Executes a shell command
-   Desktop Tools
    -   Tools
        -   `list_windows`: Lists visible top-level windows; optional `window_title` filter. Use for browsing or disambiguation - other tools accept `window_title` directly.
        -   `list_controls`: Lists controls with element indices (`#N`), roles and capture-relative rects (`@x,y` same space as a window screenshot)
        -   `navigate`: Pointer/focus - `click`, `double_click`, `scroll`, `focus` (target via `element`, `hwnd`, or `x`/`y`); `drag` with start (`element` or `x`/`y`) and end (`to_element` or `to_x`/`to_y`); optional `modifiers` (`ctrl`/`shift`/`alt`/`win`) on click/drag. `x`/`y` use the same pixel space as `screenshot` for that scope (window image if `hwnd`/`window_title` is set; desktop image if not).
        -   `set_control_text`: Sets text in a control (target via `element` or `hwnd`)
        -   `send_keys`: Sends keystrokes to the foreground window
        -   `screenshot`: Capture a window or the virtual desktop as JPEG; click with `navigate` using image `x`/`y` and the same scope
    -   Configuration Options
        -   `maxTreeDepth`: Maximum depth when listing control trees (default: `8`)
        -   `maxControls`: Maximum number of controls returned per query (default: `80`)
    -   Context Injector
        -   `get_desktop_context`: Injects a one-line summary of open windows (up to 5 titles, then "and N more")
-   Skill Tools
    -   Tools
        -   `create_skill`: Creates a new agent skill
        -   `edit_skill`: Updates an existing agent skill (description and/or instructions; omitted fields unchanged)
        -   `edit_skill_file`: Creates or overwrites a supporting file under an existing skill (e.g. scripts, references)
        -   `remove_skill`: Deletes an agent skill
        -   `view_skill`: Loads a skill's full `SKILL.md`, absolute path to the skill folder, and relative paths for linked files (optional `relative_path` loads one relative file)
    -   Configuration Options
        -   `skillsDirectory`: Directory to scan recursively for skill folders (folders containing 'SKILL.md'). Empty (the default) means `<workspace>\.ssa\skills` when a workspace owns the state, otherwise the `skills` folder next to `SkillTools.exe`. It is not shown on this page any more: edit it under `Options` -> `Workspace`, where the effective folder is displayed
        -   `selfImprovement`: Tells the agent to save a non-trivial procedure that worked as a skill before its final reply, and to fix a skill that was missing a step (default: `1`). `0` disables the rule
    -   Context Injector
        -   `get_skills_context`: Injects the skills directory path, skill names and descriptions, and instructions to load matching skills via `view_skill`, run scripts as shell commands under the skill root, and author skills with `create_skill` / `edit_skill` / `edit_skill_file` / `remove_skill`. With `selfImprovement` on, it also injects the rule to keep a procedure that worked as a skill.
-   Web Tools
    -   Tools
        -   `download_file`: Downloads a file using cURL
        -   `download_video`: Downloads an online video using YT-DLP and saves it to the user's desktop
        -   `read_website`: Reads a webpage as Title/Description, body text (image alt+src kept), and a Links section with a configurable cap
        -   `run_web_search`: Searches the web using SearXNG, then Firecrawl (the public keyless cloud API when no endpoint is configured), Keenable, Brave (with a key), Exa and Parallel (keyless MCP endpoints), with DDG and Wiby as last fallbacks; a dead engine falls through to the next one, and each engine is bounded by a 10s connect / 20s total curl timeout so one hung host cannot stall the chain
    -   Configuration Options
        -   `maxSearchResults`: Maximum number of search results to retrieve (default: `20`)
        -   `maxWebContentLength`: Maximum number of characters to return when reading a webpage (default: `20000`; `0` = no limit)
        -   `maxLinks`: Maximum number of unique links to include at the end of a webpage read (default: `40`)
        -   `FirecrawlEndpoint`: Firecrawl API base URL (e.g. `http://localhost:3002`). If set, `read_website` will attempt to use it to view page content. (default: none)
        -   `FirecrawlApiKey`: Firecrawl API key (optional) (default: none)
        -   `SearXNGInstance`: SearXNG instance to use for running web searches (must support JSON API) (default: none)
        -   `BraveSearchApiKey`: Brave Search API key (optional; free tier) for the Brave search fallback (default: none)
        -   `userAgent`: User agent to use when making web requests (default: `Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/151.0.0.0 Safari/537.36`)
    -   Dependencies
        -   `curl-ca-bundle.crt`: used for cURL
        -   `curl.exe`: used to download web content
        -   `yt-dlp.exe`: used to download online videos

**Note**: Dependencies should be placed alongside tool executables. The release builds already include these dependencies, with the exclusion of Python.

Third-party tools can be installed by extracting them into the `tools` folder. For more information on developing/distributing custom tools, see [SimpleLLMChat-Tool-SDK](https://github.com/randomNinja64/SimpleLLMChat-Tool-SDK)

## License

SuperSimpleAgent itself is licensed under the [MIT License](LICENSE).

## Third-party components

The tools shell out to external programs that are **not** covered by the MIT license above. They are redistributed unmodified, each with its license text in [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES) (shipped in the release ZIP as well):

| Component | Bundled as | License |
| --- | --- | --- |
| [Markdig](https://github.com/xoofx/markdig) | `Markdig.dll` | BSD-3-Clause |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) | `Newtonsoft.Json.dll` | MIT |
| [cURL](https://curl.se/) (XP builds by LoRd\_MuldeR) | `curl.exe` | curl license |
| [cURL CA bundle](https://curl.se/docs/ca-bundle.html) | `curl-ca-bundle.crt` | MPL-2.0 |
| [7-Zip](https://www.7-zip.org/) | `7za.exe` | 7-Zip license (LGPL-2.1-or-later plus the unRAR restriction) |
| [GNU grep](https://www.gnu.org/software/grep/) 2.5.4, GnuWin32 port | `grep.exe`, `libiconv2.dll`, `libintl3.dll`, `pcre3.dll`, `regex2.dll` | GPL-3.0-or-later |
| [YT-DLP](https://github.com/yt-dlp/yt-dlp) (XP builds by nicolaasjan) | `yt-dlp.exe` | The Unlicense (public domain) |
| OpenSSL, libpsl, libidn2, zlib | linked into the bundled cURL build | Apache-2.0, MIT, LGPL-3.0-or-later, zlib |

Every one of these stays a separate, unmodified executable: the tools start them as child processes and never link against their code, so the MIT terms above cover SuperSimpleAgent only and no GPL obligation extends to it. Keep it that way - do not patch these binaries or build their code into the tools, since that would create a combined work with different licensing consequences. The `grep.txt` notice also carries the GPL-3 Section 6 source offer for GNU grep.

When adding or removing a bundled binary, keep `deps\`, `build.bat` and `THIRD_PARTY_LICENSES` in sync.

## Credits

Thank you to the following for all of their contributions:

-   [randomNinja64](https://github.com/randomNinja64) for the original SimpleLLMChat project, which this repository continues
-   [amzor030285-lab](https://github.com/amzor030285-lab) for the SuperSimpleAgent fork: session management, context compaction, in-app scheduled tasks
-   [michaeldhopkins/safe-chains](https://github.com/michaeldhopkins/safe-chains), [agentkit's shellguard](https://pkg.go.dev/github.com/vinayprograms/agentkit/shellguard) and [All-Hands-AI/OpenHands](https://github.com/All-Hands-AI/OpenHands) for the command-safety rule patterns adapted into the safety guard (ideas and rule structure only - no code or data copied; see `SECURITY.md`)
-   [LoRd\_MuldeR](https://github.com/lordmulder/cURL-build-win32) for the cURL builds for XP
-   [nicolaasjan](https://github.com/nicolaasjan) for the YT-DLP builds for XP
