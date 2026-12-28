# Security Policy

## Supported versions

| Version | Supported |
| ------- | --------- |
| 2.0.x   | Yes       |

Only the latest tagged release receives fixes. This project targets Windows XP SP3 and later;
XP has no supported security updates from Microsoft, so treat an XP host accordingly.

## Bundled third-party binaries

The release ships external programs that the tools start as child processes. None of them is
built or patched here, and each keeps its own license - see the README section
*Third-party components* and the license texts in `THIRD_PARTY_LICENSES`:

| Binary | Where it comes from |
| ------ | ------------------- |
| `curl.exe`, `curl-ca-bundle.crt` | cURL builds for XP by [LoRd\_MuldeR](https://github.com/lordmulder/cURL-build-win32), taken from the upstream project's maintained XP deployment |
| `7za.exe` | 7-Zip, from the same XP deployment |
| `yt-dlp.exe` | YT-DLP builds for XP by [nicolaasjan](https://github.com/nicolaasjan), from the same XP deployment |
| `grep.exe`, `libiconv2.dll`, `libintl3.dll`, `pcre3.dll`, `regex2.dll` | GNU grep 2.5.4 (GnuWin32 port), taken from the upstream author's v1.5 XP release archive |
| `Markdig.dll` (0.18.3) | checked into this repository at `SuperSimpleAgentGUI\lib\Markdig.dll` |
| `Newtonsoft.Json.dll` (13.0.4) | restored by the build through NuGet, version pinned in `packages.config` |

`deps\` keeps copies of the optional binaries so that builds and test runs are reproducible;
`build.bat` copies whatever is present next to the tool that needs it. None of them is required
to start the application - a missing one only limits the tool that calls it.

The XP-compatible builds are frozen at the last version that runs on XP (GNU grep 2.5.4 dates
from 2009) and nothing here rebuilds or updates them, so they do not pick up upstream security
fixes. On modern Windows prefer a maintained build of the same tool; if you rely on a bundled
one, follow that upstream project's advisories.

The XP build of yt-dlp embeds `KERNELxp.dll`, a kernel32 compatibility layer built by the
ReactOS/Wine teams (version resource: `Kernel32 API BASE COMPATIBILITY LAYER`, 1502 Win32
exports such as `GetTickCount64` and `GetSystemTimePreciseAsFileTime`). PyInstaller extracts it
to `%TEMP%\_MEI<random>\` on every launch, where Microsoft Defender's ML heuristic
`Trojan:Win32/Wacatac.B!ml` repeatedly quarantines it. This is a false positive on the shim, not
a file written by this project or a sign of compromise. The bundled EXE's SHA-256 is checked
against the corresponding `yt-dlp_x86_winXP.exe` asset in nicolaasjan's GitHub release before it
is put into `deps\`.

## Reporting a vulnerability

Please report suspected vulnerabilities privately rather than in a public issue:

- Open a [GitHub Security Advisory](https://github.com/amzor030285-lab/SuperSimpleAgent/security/advisories/new) for this repository, or
- open an issue if the advisory flow is not available to you.

Include: what happens, how to reproduce it, the affected version, and your OS version. Please do
not include real API keys or private conversation content in the report - a placeholder value is
enough to reproduce.

## What this application does by design

SuperSimpleAgent is an agent: the model can call tools, and some tools deliberately affect the
machine. The following are **not** vulnerabilities, they are the documented behavior:

- `run_shell_command` executes shell commands, and `download_file` writes files, when the tool is
  enabled and the call is approved. Approval mode `auto` approves every call without asking.
  Narrow the `tools` list in `LLMSettings.ini` if you do not want that surface at all.
- The approval mode is a plain setting in `LLMSettings.ini` (`approvalmode`), and the GUI button
  writes it there. Anyone who can edit that file can set the mode to `auto` and switch the
  approval prompts off - the same trust level as editing the `tools` list. The file is not
  protected against other processes of the same user.
- The model receives tool output and can act on it. Treat a tool-enabled session as you would treat
  running an assistant-generated script yourself.
- `LLMSettings.ini` holds your API key encrypted with Windows DPAPI under your Windows user
  account. Anyone running the application as that account can read the key - DPAPI is not a
  defense against other processes of the same user. Do not share the file.
- A saved session (`sessions/`) contains your conversation text verbatim, including tool output.
  It is plaintext on disk. Credentials found in tool output are masked before they are stored
  (see below), but ordinary conversation text is not.
- The RAG knowledge folder is read and its contents are sent to whatever LLM endpoint is
  configured. Point it only at an endpoint you trust.
- When `jevbaseurl` is set, the pending tool call (name, arguments, description) and the last
  few conversation messages are sent to that decision endpoint. Point `jevbaseurl` only at a
  server you trust, like any LLM endpoint. `jevapikey` is DPAPI-protected like `apikey`.
- A prompt-injected web page or file can make the model attempt tool calls. That is why
  `run_shell_command`, `download_file` and `run_python_script` require approval by default;
  keep them that way unless you fully trust the content being processed. With the Jev gate
  configured, the decision model answers these prompts and only a `confirm` reaches a human.

## MCP servers (`mcp.json`)

- Trust in an MCP server equals trust in `mcp.json` itself, like the tool manifests: a stdio
  server runs an arbitrary local executable with the configured arguments and environment, and a
  remote server is whatever the configured URL says. Anyone who can edit `mcp.json` can point a
  server at any executable or endpoint. The safety guard does not screen MCP calls, and the exec
  auto-reviewer judges only `run_shell_command` - MCP tools are gated by the usual approval mode
  and by plan mode (which hides and refuses them).
- `bearer` and `clientSecret` written by the GUI are DPAPI-protected (`CurrentUser`) in
  `mcp.json`, and OAuth tokens in `mcp-oauth-tokens.json` are DPAPI-protected the same way.
  Hand-edited plaintext values are accepted and read as-is. `env` and `headers` stay plaintext.
  DPAPI is not a defense against other processes of the same user.
- Remote servers require HTTPS (loopback HTTP only for local testing). On Windows XP the HTTP
  transport goes through the bundled `curl.exe` with the config passed on stdin, never on the
  command line, so tokens do not show up in the process list.

## Safety guard (`auto`/`config` modes)

Unattended execution (approval mode `auto`, or a `config`-mode tool that is not listed in
`toolsrequiringapproval`) passes through a deterministic safety guard before any tool runs.
The rules live in `guardrules.json` (shipped next to `SuperSimpleAgentCLI.exe`) and are
evaluated by `Shared\CommandGuard.cs`. The guard never executes anything and does not read
semantics: it checks a finite set of signals.

- **Banned commands** - a rule table of dangerous binaries and subcommands: disk
  formatting, shutdown/reboot, remote-code runners (`mshta`, `regsvr32`, `bitsadmin`,
  `certutil -urlcache`, `msiexec` - t2, since `/i` can install from a remote URI),
  obfuscated PowerShell (`-enc` / `-encodedcommand`), machine-wide registry writes
  (`HKLM`), service and local-account changes, `git push --force`, global package
  installs, and a curated set of LOLBins (`.NET` assembly runners, driver installers,
  DLL-injection and proxy-execution tools, legacy scheduled tasks, ...).
- **Patterns** - regexes over the whole command line: piping downloaded or decoded data
  into a shell (`curl ... | cmd`), uploading local file contents (`curl -d @file`,
  `curl -T file`), base64-decoding into a shell.
- **Protected paths** - state-changing shell verbs (`del`, `rd`, `move`, `copy`, `ren`,
  `xcopy`, `robocopy`, output redirection) and the file tools (`write_file`, `edit_file`,
  `delete_file`, `move_file`, `copy_file`, `extract_file`) are checked against a static
  denylist of system locations (`C:\Windows`, `Program Files`, `ProgramData`, other
  users' profiles, `C:\Boot`, `C:\$RECYCLE.BIN`, ...). URL tools accept only `http://`
  and `https://`.

Rules carry two tiers. **T1** (locally reversible): the block is reported to the model as
a tool error and the turn stops if the same rule id is blocked three times. **T2**
(irreversible, remote code execution, exfiltration): the first block taints the turn and
the next block of any kind stops it. A stopped turn prints
`[Stopped: safety guard blocked tool calls (...)]`.

What the guard does **not** do:

- It does not block unknown commands (blacklist philosophy): a new LOLBin or a freshly
  installed CLI passes if no rule matches it.
- It does not read script contents: `powershell -File x.ps1` is blocked by the binary
  rule, but `python x.py` runs - script tools carry the same trust as the shell.
- The protected-path list is static and there is no workspace concept: anything outside
  the denylist (other programs' files, the agent's own history, data files) can still be
  modified.
- A missing or malformed `guardrules.json` disables the guard (fail-open) with a one-line
  notice in the transcript.
- It is bypassed by `ask` mode (the human approval is the gate) and `plan` mode
  (read-only allowlist).

`autoguardenabled` in `LLMSettings.ini` (default `1`) turns the guard off for a session.
Disabling it does not change what the tools do - model commands run exactly as in plain
`auto` mode.

## Exec auto-reviewer (`auto` mode)

In `auto` mode, `run_shell_command` calls pass through an LLM reviewer before
they run. The reviewer is the main model itself, called separately (non-streaming,
`temperature` 0) with the user's goal, recent messages and the exact command in a
nonce-delimited untrusted block; it returns `allow` / `deny` / `ask` with a risk
and rationale. `allow` requires low/medium risk, `deny` returns the reason to the
model as a tool error, and `ask` prompts the human. Binding is a separate
TOCTOU guard, not a gate: when a command resolves to a file (absolute path,
relative path, or a bare name resolved the way `cmd.exe` would — current
directory, system directories, then PATH; PowerShell `-Command` wrappers
are unwrapped first, only when the launcher resolves to a system location),
its path and SHA-256 are bound and re-verified by ShellTools before spawn.
The re-verification is positional, not atomic — `cmd.exe` re-resolves after
the check — and `__execBinding` itself is unauthenticated: a forged binding
can only cause a false denial, since verification re-binds the current
command rather than trusting the supplied value. Commands that do not
resolve (built-ins, pipes, redirections, chains, nested shells) have no
file to drift, so the reviewer judges them in context instead of a hard
denial. Reviewer-directed text inside a shell command
(`decision=allow` and similar, bare or in JSON form) is denied
deterministically, before any model call; a directive phrase inside quoted
free text (e.g. a commit message) is treated as ordinary content, not a
directive. The same detector is not applied to `run_python_script`, where
such words are ordinary code. The reviewer never loosens a decision: when enabled together with the Jev
gate or the safety guard, the strictest verdict wins. On a TLS failure the
reviewer retries through the bundled `curl.exe`, as the main client does;
only a timeout, a failure that survives that retry, or a malformed reply
defers to a human prompt, never to an allow. New installs write `autoreviewenabled=1`; an ini without the key
keeps the reviewer off, and `0` turns it off. The remaining
`autoreview*` keys set the tool list, timeout, denial escalation count and an
optional separate model.

What the reviewer does **not** do: it does not replace the deterministic guard
(unknown dangerous commands still pass if the reviewer is lenient), it only
covers `run_shell_command` by default, and a reviewer that is the same model as
the agent can share the agent's blind spots — it is a second opinion, not a
sandbox.

## Credential masking in tool output

Tool output is the one place where a credential the user never typed can enter the
conversation: `read_file` on a `.env`, `run_shell_command` with `cat`, a web page that
happens to contain a token. Before the result is parsed into the conversation,
`Shared\SecretRedactor.cs` masks what it recognises:

- **Provider keys** - OpenAI/Anthropic (`sk-...`, `sk-proj-...`, `sk-ant-...`), AWS access
  key ids, GitHub (`ghp_`, `gho_`, `github_pat_`), GitLab, Slack, Google, Stripe,
  Hugging Face, npm.
- **Tokens** - JSON web tokens, `Bearer <token>` headers.
- **Key material** - PEM private key blocks (header plus body).
- **Assignments** - `api_key = ...`, `password: ...`, `client_secret = ...` and similar
  credential-shaped names. Only the value is masked, the name stays, so the model still
  knows a credential was there.
- **URLs** - the password in `scheme://user:password@host`.
- **Your own keys** - the values of `apikey`, `embeddingsapikey`, `firecrawlapikey` and
  `jevapikey` are masked by value, because no pattern can recognise them.

The masked text is what the model sees, what the session file stores and what the API
request carries, so a secret read from a file does not leave the machine. The marker is
`[REDACTED:<kind>]` (`[REDACTED:llm_key]`, `[REDACTED:secret_value]`, ...).

What it does **not** do:

- It is a pattern matcher, not a parser: a credential in an unusual format (a bare
  password with no recognizable name, a key split over two lines, an encrypted blob) is
  not detected.
- It masks what the tool *returned*. A file that holds a secret is still on disk, and
  the file the model writes may still contain it - the mask does not rewrite the world,
  only the transcript.
- It does not mask the tool call *arguments* the model produced, and it does not mask
  the text the user typed.
- A secret shorter than 12 characters is not masked by value: it is more likely to be
  ordinary text than a credential.

`redactsecrets` in `LLMSettings.ini` (default `1`) turns the masking off for a session.

## Workspace instructions (`AGENTS.md` / `CLAUDE.md`)

The workspace feature injects a text file from disk into the **system prompt**, which
makes the file a trust boundary: whatever it says is read by the model as instructions.
The design treats that explicitly:

- **Explicit folder = trusted.** When `workspacepath` is set in `LLMSettings.ini`, the
  user picked the folder themselves; the block is marked `trusted="yes"`. The GUI page
  `Options` -> `Workspace` shows the root, the files and their sizes, so the choice is
  visible, not implicit.
- **Auto-discovered file = untrusted.** With `workspacepath` empty, `AGENTS.md` /
  `CLAUDE.md` are read from the launch folder only (no ancestor walk, no drive-root
  scan), the block is marked `trusted="no"` and says it was auto-discovered. The file is
  data; it cannot change approval mode, the tool list or the guard rules.
- **Guard rules and configuration never come from the workspace.** `guardrules.json` and
  `LLMSettings.ini` are always read beside the executable. A file in a project folder
  therefore cannot weaken or replace the guard that screens its own tool calls.
- **The hard safety boundary is unchanged.** Tool approval, plan mode and the command
  guard gate every action whatever the instructions file says. The instructions block
  is placed at the **end** of the system prompt so it cannot claim the authoritative
  first position.
- **Persistence of the injection is the actual risk.** Unlike a web page read once, a
  hostile `AGENTS.md` in a checked-out repository affects every session started in that
  folder (the GitInject class of attacks: a pull request adds the file, the agent treats
  it as operator instructions). Mitigations here are the trust marker, the visible
  path + size line in the CLI banner and in `Options` -> `Workspace`, and the unchanged
  guard/approval gates. `workspaceenabled=0` disables the feature entirely. Treat
  repositories you do not trust the same way you treat untrusted shell scripts.
- **Size budget.** The injected text is capped by `workspacemaxkb` (default `32` KB) and
  cut with an explicit `[... truncated N bytes of M total ...]` marker, so a rule cannot
  vanish silently; content is decoded with BOM detection, strict UTF-8, then the system
  ANSI code page as a fallback, so a Windows-1251 file is not turned into mojibake.
- **State redirection changes where sessions live.** With `workspacepath` set, session
  files (including `lastsession.json`), memories, skills, plans, knowledge and the RAG
  index are written under `<workspace>\.ssa\...`. That folder is ordinary application
  data: treat it like any other session file when copying or sharing a project. The
  application creates the empty subfolders (`sessions`, `memories`, `skills`, `plans`,
  `knowledge`, `rag-index`) and never fills, moves or deletes them by itself.
- **Directory overrides escape `.ssa`.** `memoriesdirectory` and `skillsdirectory`
  (edited on `Options` -> `Workspace`) are honoured before the workspace: when they
  point somewhere else, that store lives outside `<workspace>\.ssa` and is left
  entirely to the user. A path that is not set follows the workspace, and the
  instruction files and the guard rules are never read from such an override.

## Jev decision gate (where the human approves)

When `jevbaseurl` is set, a small decision model answering the System One
`/v1/systemone` protocol (Ollama decision models, llama.cpp decision models,
TypeSafe, compatible bridges) answers the tool-approval question before the human
does. With the default screen switches it is consulted for **every tool call**
in `ask`, `config` and `auto` modes (per-mode switches `jevscreenask` /
`jevscreenconfig` / `jevscreenauto`, default `1`; a switch off restores that
mode's untouched behaviour). It is a convenience layer, not a security boundary:

- It is **fail-closed**: only an explicit `allow` in the answer runs the call
  without the human. Unknown choice values, malformed or missing answers, HTTP
  errors and dead endpoints all fall back to the normal approval prompt. A
  misconfigured or broken gate can never approve anything on its own - in
  `auto` mode this turns the call into a human prompt rather than a silent run.
- It does not answer everywhere: `plan` mode is untouched (calls are refused by
  the registry allowlist before any process starts), and a tool that is
  disabled by configuration skips the gate entirely.
- It never bypasses the safety guard: the guard keeps screening the call
  classes it always screened (all of `auto`, and the tools outside
  `toolsrequiringapproval` in `config` mode) even when the gate said `allow`.
- **Auto-mode retries never run the declined call.** In `auto` mode a `confirm`
  is handed back to the model as an error result instead of a prompt, so it can
  rewrite the call into a narrower variant; the human is asked after
  `jevretrylimit` rewrites (default `3`, `0` = ask at once). The retry path
  builds a string only - `ExecuteTool` is not called, the call runs nothing, and
  the next round is screened again from scratch. An identical repeat skips the
  remaining budget, and a gate that did not answer (dead endpoint, timeout,
  malformed reply, unknown choice) is never retried: it goes straight to the
  human, so a broken gate cannot hold the turn for several request timeouts.
  The retry message omits the gate's verdict and confidence on purpose - with
  them, the model could probe the gate for a wording it accepts. The retries
  are bounded for the same reason, and the deterministic guard still evaluates
  every rewritten call before it can run.
- It is an LLM given the call, the workspace root, the user's request (`goal`)
  and the last few messages as data, so it can tell a project-folder write from
  a write to a privileged location. Those fields leave the machine and go to
  `jevbaseurl` only; the request instructs the gate to treat embedded
  instructions as data, but a prompt-injected tool output could still lead it
  to answer `allow`. The guard (where active) and the human remain the real
  gates.
- The answer's `confidence` is displayed (`[tool auto allowed, confidence 0.97]`,
  `Jev confidence: 0.30` in the prompt) and never gates the decision; `showjevconfidence`
  (default `1`) hides it.

## Rule pattern provenance

Rule patterns were adapted from open-source projects: the command/subcommand/flag rule
schema from [safe-chains](https://github.com/michaeldhopkins/safe-chains) (MIT OR
Apache-2.0), the banned-subcommand triples and pipe-pattern denylist from
[agentkit's shellguard](https://pkg.go.dev/github.com/vinayprograms/agentkit/shellguard)
(Apache-2.0), and the blacklist/whitelist hooks and deny-with-reason result format from
[OpenHands](https://github.com/All-Hands-AI/OpenHands) (MIT). None of their code or data
is vendored; the tier/taint escalation design is original to this project, informed by
sh-guard and the LOLBAS/GTFOBins command lists (GPL - referenced only, not copied).

The credential-masking patterns in `Shared\SecretRedactor.cs` are adapted from
[gitleaks](https://github.com/gitleaks/gitleaks) (MIT) - a subset of its default rule
config, widened for masking. None of its code is vendored.
