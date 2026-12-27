# AGENTS.md

## Canonical build & test workflow

One command does the whole pipeline (product build + stage, test build + package, run all suites):

    cmd /c build-and-test.bat

Optionally pass a suite name to run only that suite in step 3:

    cmd /c build-and-test.bat SuperSimpleAgentGUI

### Order matters — do not skip steps
- `run-tests.bat` only runs EXEs that already exist under `Tests-Build\`; it builds nothing.
- `build-tests.bat` rebuilds product + test projects AND copies fresh product EXEs (SuperSimpleAgentGUI.exe, SuperSimpleAgentCLI.exe, Newtonsoft.Json.dll, Markdig.dll) into every `Tests-Build\<Suite>\`. Without it, suites run against stale binaries.
- `build.bat` alone = product build + staging into `SuperSimpleAgent\` only (no tests).
- After any source change, always use `build-and-test.bat` (or at least `build-tests.bat`) before `run-tests.bat`.

### MSBuild / process hygiene
- All MSBuild invocations use `/nodeReuse:false`; parallel worker nodes do not linger after builds.
- If orphan `MSBuild.exe` processes are ever found (e.g. after an interrupted build), kill them: `Stop-Process -Name MSBuild -Force`.

## Environment constraints
- Target: .NET Framework 4.0 (Client profile), C# 5-compatible scoping. A local variable name may not be reused in a nested block if it was declared in an enclosing method scope (CS0136 with this toolchain).
- Windows XP SP3+ is a supported target. The user verifies on real XP before release, so
  XP compatibility is a hard constraint, not a nice-to-have: no API, font or glyph that
  XP lacks, and every HTTPS path must work through the bundled `curl.exe` fallback
  (see "Windows XP and TLS" below).
- No post-4.0 BCL APIs (e.g. no `StreamReader.ReadAsync`, no `string.Contains(char)`).
- Files are CRLF, UTF-8 without BOM (enforced for tracked text files by `.gitattributes` with `eol=crlf`). After editing, verify CRLF was preserved and fix if an editor flipped the file to LF.
- Build toolchain: VS2019 Build Tools MSBuild (located via vswhere in the .bat scripts).
- Do not normalize line endings with an inline PowerShell regex over source files. Defender on this machine flags that command shape (`Trojan:Win32/FileFix.BBA!MTB`). Use the git round-trip in the checklist below.

## Checks you must run before declaring work done
Run them in order. Every item here exists because skipping it has already produced a wrong result in this repository.

### 1. Line endings — use the git round-trip, not an editor
File-writing tools emit LF. For every file you created or edited:

    git add -A -- <files>
    Remove-Item <file> -Force; git checkout -- <file>
    git ls-files --eol <files>      # every line must read w/crlf

The round-trip also normalizes a file that was added with the wrong endings. For a file that is
not tracked by git (e.g. anything under `release\`), state the ending you used instead of claiming it was verified.

### 2. A new source file is not compiled until a .csproj lists it
MSBuild silently ignores a `.cs` that no project includes, so the feature simply never runs and
the build stays green.
- product file: add `<Compile Include="Name.cs" />` to that tool's .csproj
- `Shared\` file: add a linked `<Compile Include="..\Shared\Name.cs">` to EVERY project that uses it —
  `SuperSimpleAgentCLI.csproj`, `SuperSimpleAgentGUI.csproj`, and any test project that exercises it
- a tool `.json` manifest is content, not source: it ships next to the `.exe`, so it only changes in the release after step 5

### 3. Signature change: enumerate the call sites before editing
    Select-String -Path <sources> -Recurse -Pattern "MethodName\("
Count declaration + call sites, change all of them, then run the same search and confirm the count
is unchanged and every site compiles. A missed site is a build break at the least.

### 4. A new bundled dependency must reach the test environment
If a tool starts an external program, add it to BOTH `build.bat` (release staging) and
`build-tests.bat` (into `Tests-Build\<Suite>\`), including every runtime DLL it needs.
A test that skips when the binary is missing is hiding a failure of this step — treat such a skip as
a build bug, not as a tolerated condition.

### 5. `SuperSimpleAgent\` is generated — never edit it by hand
`build.bat` deletes and recreates that folder; only sources at the repo root are authoritative.
The folder is gitignored: the release artifact is the ZIP from `package.bat`, not the tree.
If a document, license, manifest or `.json` changes AFTER `package.bat` has run, re-run
`cmd /c build.bat` and `cmd /c package.bat <version>`, otherwise the archive ships stale text that
no longer matches the repository.

### 6. Tag last, and only after the archive has been verified
    git add -A
    git commit
    cmd /c build.bat
    cmd /c package.bat <version>            # the version argument is required; no arg exits 1
    <unpack release\SuperSimpleAgent-<version>.zip and confirm the new bits are inside>
    git tag -f <version>
The tag must point at the commit whose tree produced the ZIP. Moving a tag to an older commit, or
packaging before the last commit, leaves the release describing code it does not contain.

### 7. Confirm the behavior is really in the shipped binary
.NET string literals live in the metadata heap as UTF-16LE. A naive byte scan reports false
negatives, so either decode as UTF-16 or, better, prove it behaviorally with a test that calls the
code. "It compiled" is not evidence that the staged `.exe` was rebuilt.

### 8. Before `git commit`
- `git status --short` lists only the files you meant to touch
- `release\` and `Tests\logs\` are gitignored — never `git add -f` them
- the `SuperSimpleAgent\` staging folder is gitignored: never commit it; the release artifact is
  `release\SuperSimpleAgent-<version>.zip`, uploaded to GitHub Releases manually
- a staged document must be byte-identical to its root copy (`build.bat` is the only writer)

### 9. A user-visible change is documented in the same commit
`README.md`, `CHANGELOG.md` and `SECURITY.md` are maintained in this repo, and nothing in the build
catches them going stale — three commits here shipped a default change with the README still
promising the old one, and left `chatpath`, `streamstalltimeout`, `requesttimeout` and the presets
undocumented.

- a new or changed INI key goes into the README `Configuration` list with its real default, and
  changing a default is a README edit in the same commit, not a code-only change;
- `CHANGELOG.md` gets an `[Unreleased]` section (`Added` / `Changed` / `Fixed`) in the same commit;
  the version heading is filled in at release time;
- `SECURITY.md` when a credential path, trust boundary or vulnerability is touched;
- `readme_documents_every_ini_key` (GUI suite) derives the key list from a config actually written
  by `WriteInitialConfig` and fails if any key is missing from the README. Run it after touching
  `SettingsIniWriter`, and treat its failure as the real defect it is, not as a test to relax.

## Secrets and credentials (DPAPI)
- `Shared\SecretProtector.cs` is the single source of truth: `SecretConfigKeys` lists
  every INI key holding a credential (`apikey`, `embeddingsapikey`, `firecrawlapikey`,
  `bravesearchapikey`, `jevapikey`). Values on disk are `dpapi:` + base64
  (`ProtectedData`, `CurrentUser` — XP-compatible). `ConfigHandler.GetConfigValue`
  unprotects on read; plaintext values still read fine (legacy configs), so never
  break reading by assuming the prefix.
- **The write side must protect too.** `SettingsIniWriter`, `PresetStore` and the
  dynamic tool-option writer (`AddDynamicToolSettings` in `Options.xaml.cs`) all call
  `SecretProtector.Protect` for secret keys. This was missed once: tool options were
  written raw, so `FirecrawlApiKey` sat in `LLMSettings.ini` in plaintext while the
  read side thought it was protected. A new API-key option = add the key to
  `SecretConfigKeys` + protect on every write path + a test (see `Ini.secret_protection`).
- `ToolRegistry.CollectConfiguredSecrets` masks configured keys by value in tool
  output (`SecretRedactor`); a new secret key gets masking for free only if it is in
  `SecretConfigKeys`. Tool processes receive the plaintext only in-memory via the
  stdin JSON payload — never write a decrypted secret back to disk.
- New credential files (e.g. MCP `mcp.json` bearer/clientSecret, `mcp-oauth-tokens.json`)
  follow the same rule: DPAPI on write, plaintext only on hand-edited input.

## Windows XP and TLS — curl fallback
- XP's native TLS stack cannot negotiate modern HTTPS. Every new HTTPS path must
  work when `HttpWebRequest` fails: use `TlsCurlFallback.CanAttempt(url, ex)` to
  retry through the bundled `curl.exe` (`DefaultCurlPath` = beside the EXE), and
  call `TlsConfig.EnsureModernProtocols()` first. This already covers the main
  client, embeddings, the exec reviewer and WebTools.
- Never put credentials or bodies on the curl command line: pass them via stdin
  (`--config -`) or a named pipe (`--data-binary "@\\.\\pipe\\..."`, see
  `Shared\CurlJsonPost.cs`). A key visible in a process list is a leak.
- `build.bat` stages `curl.exe` + `curl-ca-bundle.crt` beside the EXE and in
  `tools\WebTools`; any new curl consumer must reach the same staging (checklist 4).

## Timeouts — nothing hangs forever
- `ToolHelper.RunProcess` waits with `WaitForExit()` and no deadline, and the GUI's
  STOPTOOL is the only rescue in interactive mode. Bound every network/engine call
  at the curl level (`--connect-timeout`/`--max-time`, see `CurlHelper` for search)
  and every tool call via `tooltimeout.<name>`. MCP calls default to 30 s when no
  `tooltimeout` is set.
- A dead engine must fall through, not end the chain: handlers return `""` on
  exception (never an "Error running curl.exe..." string the caller treats as a
  result), and parsers are wrapped so a malformed payload reaches the next engine.

## Options, INI carry-through and tool options
- `Options` saves the whole `LLMSettings.ini` (`SaveIni`/`AddDynamicToolSettings`).
  Any key with no UI control must be carried through from the current config
  (`historysidebar`, `historyrag*`, `autoguardenabled`, `redactsecrets`,
  `autoreview*`, `jev*`, workspace overrides) — saving Options must never silently
  reset a key the user set by hand.
- A new tool option needs all of: manifest entry in the tool's `.json`, GUI control
  via `BuildToolOptionsUI`, write path in `AddDynamicToolSettings` (protect if
  secret), and the key in the README `Configuration` list.
- `GetBareToolName` strips everything before the last `/` — display names like
  `Server/tool` (MCP) lose the server prefix there; resolve through an explicit
  display→id map (`McpIds`) before using bare names for saving, selection or
  `tooltimeout.<name>`.

## Approval layers — independent, strictest wins
- Jev gate, `CommandGuard` (`guardrules.json`), the exec auto-reviewer and plan
  mode are independent layers; none bypasses another. `CommandGuard.Evaluate`
  returns `Allow` for unknown tools — MCP tools are therefore not guard-screened;
  their trust comes from `mcp.json` itself, like tool manifests.
- The exec auto-reviewer judges only `run_shell_command` (default
  `autoreviewtools`) in `auto` mode and never overrides a deterministic denial.
  New tools that execute code need the same treatment before they are offered.

## Sessions and workspace state
- `LLMSettings.ini` and `guardrules.json` always stay beside the EXE. Mutable state
  (sessions, memories, skills, plans, knowledge, RAG index) lives under
  `<workspace>\.ssa\...` when an explicit workspace is configured, and beside the
  tools otherwise — do not move config files into `.ssa`.
- `SessionStore.Save` is idempotent: saving content identical to the file on disk
  (messages + title) skips the write, so sidebar dates do not move without a real
  change. New file writes follow the same temp-file + `File.Replace` atomic pattern
  (`SessionStore` lines 446–479); a failed write must not leave an orphan `.tmp`.

## Test honesty
- A live-network test proves "something answered", not which engine/parser worked.
  New parsers get fixture unit tests with the source linked into the test project
  (see `Tests\WebTools.Tests` linking `SearchHandler.cs`); fake servers
  (`FakeOpenAiServer`, loopback `HttpListener`, `FAKE_CURL_MODE`, `--mock-mcp`)
  are the default, not the live internet.
- A skip because a binary is missing is a build bug (checklist 4), not a tolerated
  condition. GUI tests that write files beside the GUI EXE (`mcp.json`, `MCP\`)
  clean up after themselves; CLI tests use temp workspaces.
- Full `build-and-test.bat` takes ~12 min (GUI alone ~7.5 min). Run the targeted
  suite first (`TEST_FILTER` / `run-tests.bat [Suite]`), full run only before
  declaring done or committing.

## Reviews
- Reviews are done by subagents and by native `ocr` (open-code-review skill),
  never local delegate mode. OCR provider: `my-glimmer` (`http://127.0.0.1:8080/v1`,
  `Muse-Glimmer-1.5-30B`, `timeout_sec=3000`). Findings are fixed before commit;
  a review that only reports is not finished work.

## Comparing against upstream
`upstream` is the author's repository: `https://github.com/randomNinja64/SimpleLLMChat.git`.
Use git, not the GitHub API — the API costs one fetch per file and a large amount of context:

    git fetch upstream --tags
    git log --oneline v1.4.5..v1.5                 # what a release range changed
    git diff --stat upstream/v1.5 -- <path>         # how far this fork has moved
    git show <commit> -- <path>                     # one commit's diff

Port behavior, not file layout. The upstream diffs are dominated by file splitting
(`LLMClient.Http`/`LLMClient.Request`, `Options.Settings`/`Options.ToolsUi`,
`ChatTurn.Blocks`/`Tags`/`View`, `CurlClient` into `Shared\CurlHttpsClient`), and this fork's
copies have moved on since. A renamed or split file is not a gap: compare tool manifest entries,
config keys and method signatures before concluding that something is missing. Also check whether
this fork already solved the same problem differently — a straight port can be a regression
(the upstream stderr-deadlock fix is redundant here: both streams were already drained, on top of
job-object teardown and the STOPTOOL abort).

## Tests
- Suites (filter name for `run-tests.bat [Suite]`): FileTools, MemoryTools, SkillTools, ShellTools, PythonTools, WebTools, DesktopTools, SearchTools, SuperSimpleAgentCLI, SuperSimpleAgentGUI.
- `run-tests.bat` builds nothing, but the suite EXE it runs honours `TEST_FILTER`: set it to a
  substring of the case name and only matching cases run. A GUI case takes minutes, the
  feedback loop without this is unusable — run `Tests-Build\<Name>.Tests\<Name>.Tests.exe`
  directly after `build-tests.bat`. Unset it before committing anything to the harness.
- `SuperSimpleAgentGUI` was unreliable on this machine: a rotating handful of cases failed with
  `sendButton never entered Stop state within N ms` (proved at bdda060 with `git stash` + a
  clean-tree run). Root cause was the harness, not the product: `GuiDriver` re-walked the whole
  window tree every 50 ms, so a wait made up to 600 UI Automation tree walks that competed with
  the UI thread being waited on. Fixed on 2026-10-01 - elements are cached between polls and waits
  are state-based ("not generating and the transcript stopped growing"), never a fixed grace
  period. A wait that gives up now reports caption + input state + process liveness.
- Still open, and it looks like a product bug rather than a harness one:
  `gui.stop_button_interrupts` fails ~50% of the time because the reply arrives truncated
  (~200 of 3000 chars) while the fake server keeps the stream open for 15 s. The app's caption
  returns to `Send` as if the turn had ended. Do not "fix" it by widening a timeout or lowering
  the expectation - find out what ends the turn.
- The Options window is a category list, not tabs: a control on the `SystemPage` is only in the
  automation tree after `SelectListItemInWindow("Options", "CategoryListBox", "System", ...)`,
  and reopening Options starts back on category 0. `x:Name` does supply the AutomationId.
- SearchTools needs no external binary: the suite runs its own loopback `HttpListener` stand-in for Everything's HTTP server, so it passes on a machine with no Everything installed.
- GUI suite takes ~7.5 min; a `SLOW` verdict on `gui.window_and_long_chat` is normal and still passes. Current sizes: FileTools 21, SuperSimpleAgentCLI 194 (+4 skip), SuperSimpleAgentGUI 57, DesktopTools 30, ShellTools 29, WebTools 12 (+2 skip), PythonTools 2, MemoryTools 3, SkillTools 5, SearchTools 14. `cli.curl_fallback_stall`, `cli.curl_fallback_connect_timeout` and `cli.tool_tree_killed_on_timeout` are inherently `SLOW` (they wait out the stall/connect/tool timeouts) and still pass. `gui.second_turn_still_streams` sits right on the 5 s `SLOW` line by design — it deliberately streams a long reply so it can assert the text is on screen while the turn is still running.
- Logs: `Tests\logs\<runid>\`.
- One known transient failure: `gui.code_block_copy` can fail with `CLIPBRD_E_CANT_OPEN` if another process holds the clipboard; a re-run passes.

## Git
- Never `git commit` or `git push` without the user's explicit permission or direct order.
  A finished task, a green test run, or approval of a plan is NOT permission; changes stay in
  the working tree until the user says to commit/push.
- The `SuperSimpleAgent\` staging folder and `release\` archives are gitignored; the release ZIP
  is uploaded to GitHub Releases manually.
- Working branch: `main`. `origin` is `https://github.com/amzor030285-lab/SuperSimpleAgent.git`
  (push happens only on the user's explicit command; `upstream` is the author's repo,
  read-only for comparison).
