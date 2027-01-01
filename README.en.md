# ChatGPT Admin Launcher

**A portable Windows launcher and privilege checker for ChatGPT / Codex** · [简体中文](README.md)

[Download the EXE](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/ChatGPTAdminLauncher.exe) · [Release notes](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest) · [SHA-256](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/SHA256SUMS.txt)

If ChatGPT is open, the launcher checks its existing processes and leaves your work running. Otherwise it requests an elevated start of the Store app and verifies the desktop and Codex backend tokens.

<img src="assets/preview-en.png" width="508" alt="Example showing process elevation, desktop MSIX identity and system UAC policy">

*Illustration rendered with synthetic data. PowerShell may show “Not observed” when no command is running.*

## Getting started

1. Use a Windows administrator account with the Microsoft Store desktop app that includes Codex (`OpenAI.Codex`). The launcher targets Windows 10 / 11 with a standard desktop shell and .NET Framework 4.8 or later.
2. Download `ChatGPTAdminLauncher.exe` into a trusted directory. Compare `Get-FileHash -LiteralPath .\ChatGPTAdminLauncher.exe -Algorithm SHA256` with the checksum for that release. The launcher is unsigned, so Windows may show an unknown publisher. Verify the source before approving elevation.
3. Double-click and approve UAC with the same Windows account. Results stay visible until you click **Close**, click **×** or press **Esc**. ChatGPT stays open. The panel does not poll processes while idle. Click **Check again** for a fresh check.
4. If a standard token is detected, save your work, close the launcher, quit ChatGPT from the tray and run the launcher again.

> Independent project, unaffiliated with OpenAI. Elevation increases what local commands can change. Use only for trusted work that requires it. The launcher leaves UAC, Codex approvals, sandbox settings, computer-use consent and startup settings unchanged.

## Health panel · v1.4.2

Click **Health** after the initial check. The EXE includes the panel code. Only this optional window requires Python 3.11+ with Tk. The launcher looks for `%USERPROFILE%\.venvs\codex\Scripts\pythonw.exe` first, then registered Python 3.11–3.15 installations. Use trusted interpreters, local monitors and executables. The panel runs through the same user's standard desktop shell.

- Check the current Windows user's .codex directory, Store and npm cores, strict startup, doctor, plugin configuration, browser MCP processes, CUA approval counts, history segments and recent warnings. Select a trusted codex.exe for other CLI locations. Codex may write logs and caches or contact update services. Rescan after upgrades.
- The panel keeps the original doctor score. **Host context** indicates the probe lacks only three known browser variables. Desktop injection still needs separate verification. **Indexed segments** indicates that the extra history files have matching segment indexes. Other issues and inconclusive checks retain their warnings. See [diagnostics](scripts/README.md).
- **HTTPS test** sends HEAD requests to chatgpt.com and ab.chatgpt.com with the launcher version in the User-Agent. HTTP 403 means the site denied the root request. Service availability remains unknown. **Export JSON** writes a localized summary and selected metrics without raw logs, application lists, paths or command lines. See [diagnostics](scripts/README.md).
- If a proxy interferes with GitHub update checks and direct access is permitted, create an empty `%LOCALAPPDATA%\ChatGPTAdminLauncher\direct-github-doctor.enabled` file and rescan. Only the two `doctor` subprocesses get `api.github.com` appended to `NO_PROXY`. Remove the file and rescan to opt out. System proxies and the HTTPS test stay unchanged.
- **Repair Node REPL** removes a specific static requirement for a recognized desktop runtime. **Browser MCP** can disable default startup for individual Playwright and Chrome DevTools entries. Confirmed edits use Windows file replacement with adjacent `launcher-*.bak` backups and a rescan. Keep backups private. Undo covers the last edit in this window only and requires unchanged files. Existing sessions stay open.
- **Recover monitor** requests a separately enabled monitor. Its migrations have their own backup policy outside panel undo. The panel leaves proxies, history databases and app approvals alone.

## Administrator access and package identity

Elevation controls administrative access. Windows package identity associates a process with a registered application. Some Windows features, including background delivery of WNS push notifications, require identity. Apps may also use it to choose data locations. See Microsoft's [runtime context guide](https://learn.microsoft.com/windows/msix/detect-package-identity) and [feature list](https://learn.microsoft.com/windows/apps/desktop/modernize/modernize-packaged-apps).

| Mode | Behavior |
| --- | --- |
| Double-click | Inspect an existing session or start via the manifest's package-specific alias when supported. Require both elevation and the expected desktop identity after alias launch. |
| `--direct` | Use the v1.0 executable path, which may lack package identity. Also used for older manifests without the supported alias. |
| `--check` | Read-only privilege check. An elevated existing session without identity can return 0. |
| `--check-msix` | Read-only strict check requiring elevation and matching desktop identity. Run it again after startup to confirm the final state. |
| `--ensure-compat` | Request the optional local monitor without opening or closing ChatGPT. Works while the panel is open. |

Save work and quit ChatGPT from the tray to switch launch modes. The identity row covers the desktop process. Backends and shells have separate elevation checks.

Starting with v1.2.0, the panel includes a **System UAC policy** row. It reads the stored Windows settings `EnableLUA` and `ConsentPromptBehaviorAdmin`. An amber label flags disabled UAC or silent administrator elevation. Policy changes can require a restart. Use the process rows above to check the current session. This read-only indicator does not affect launch decisions or exit codes. See [Microsoft's UAC configuration guide](https://learn.microsoft.com/windows/security/application-security/application-control/user-account-control/settings-and-configuration/).

## Optional local compatibility monitor

Starting with v1.3.0, opening the launcher also requests the local monitor if you have enabled it. Most users can skip this section. Startup does not install a Python environment or monitor or create scheduled tasks. The usual ChatGPT checks and launch continue even if the monitor is unavailable.

Use this integration only with a trusted, separately maintained installation.

- The interpreter path is `%USERPROFILE%\.venvs\codex\Scripts\pythonw.exe`.
- The monitor directory is `%LOCALAPPDATA%\Codex-CUA-Compatibility`. It must contain `guard.py` and an empty opt-in file named `launcher-v1.enabled`. A `STOP` file pauses requests.
- The launcher asks the same user's standard Windows desktop shell to run `pythonw.exe -I -B -X utf8 "<monitor directory>\guard.py" --watch`. The monitor must handle duplicate requests. The launcher waits up to two seconds and never starts the script directly with its own elevated token.

For `--ensure-compat` alone, exit code `0` means the request was handed to the shell. Verify monitor health separately. Code `14` indicates missing components, no opt-in or a paused monitor. Code `15` indicates an unverified or elevated desktop shell. Code `16` indicates failure or timeout. The `--check` and `--check-msix` commands and the **Check again** button leave the monitor alone.

## What it checks

The launcher finds the latest registered main package for the current user. It checks Store origin, location, the manifest's `App` entry and the verified OpenAI signer before requesting a launch. It accepts `app\ChatGPT.exe` and the older `app\Codex.exe` entry. A different or unverifiable desktop owner stops the operation.

When supported, the launcher uses the [package-specific execution alias](https://devblogs.microsoft.com/insidemsix/activation-via-command-line/) for `chatgpt-desktop.exe`. It creates a suspended child and checks the actual image, full package name, app ID, user and elevation on the same process handle before letting it run. On a failed check it discards only that unstarted child and makes no automatic retry. It rechecks identity on the observed desktop after startup. The fixed `--do-not-de-elevate` flag may change in future versions.

The launcher uses WMI to inspect candidate process arguments, parentage and creation times in the current session. It checks ownership and `TokenElevation` for matching processes. Two consecutive samples must agree on the desktop and backend process IDs, including `app-server`. All observed members of the chain, including associated PowerShell children, must be elevated. Independent CLI sessions, unobserved or future shells, WSL and remote machines are outside this result.

No telemetry, persistent service or command-line logs. Windows certificate checks may need network access. Missing cached certificates while offline, unavailable WMI or a pending Store update may prevent verification.

## Diagnostics and build

Use `--zh` or `--en` to override the system language. Close any open launcher panel before running these checks from elevated PowerShell. Both `--check` and `--check-msix` return an exit code without showing a window or starting ChatGPT.

```powershell
(Start-Process -FilePath .\ChatGPTAdminLauncher.exe -ArgumentList '--check' -Wait -PassThru).ExitCode
```

| Code | Meaning |
| --- | --- |
| 0 / 1 / 2 / 3 | Verified / standard token / inconclusive / no desktop in check mode |
| 4 / 5 | Launcher lacks admin access / another copy is active |
| 6 / 7 / 8 | Missing package / trust check failed / unsupported installation |
| 9 / 10 / 11 | Launch failed / desktop account not verified / access denied |
| 12 / 13 | Required identity absent or mismatched / package alias could not be used safely |
| 64 / 1223 | Invalid arguments / window closed during check or app launch cancelled |

From the project root, run `.\build.ps1 -Test`. The script uses the system .NET Framework C# compiler with no external packages and writes the EXE and checksum to `dist`. Synthetic tests cover package selection, process matching and launch decisions without starting ChatGPT.

Optional live test from elevated PowerShell after building · `.\build\Tests.exe --probe-msix` creates a suspended child via the alias, validates its identity and token, and disposes of it before any app code runs. Run it with no other launcher active.

## Validation

**v1.1.0 passed a cold-start check on Windows 11 x64.** After a full exit and fresh launch, the Codex backend initialized and a PowerShell command ran in the new session. Windows process token and identity checks showed the following results.

| Component | Result |
| --- | --- |
| ChatGPT desktop | Elevated. Both the MSIX full package name and app ID matched the installed Store app. |
| `app-server` and `exec-server` | Both elevated. |
| Observed `pwsh` | Started by `app-server` and elevated. The shell had no package identity, which the check does not require. |
| Launcher | Both `--check` and `--check-msix` returned `0`. |

v1.1.1 keeps the same launch and verification logic. The results panel was tested for staying open, refreshing on request and closing manually. After building, run `.\build\Tests.exe --test-window` to test both languages with synthetic data without starting ChatGPT.

Windows 10, ARM64 and installations on other drives have not been tested end to end.

**Acknowledgments** · [This related project](https://github.com/moligod/Codex-APP-CLI-Administrator) informed the alias and identity checks. The C# implementation here requires no scheduled task.
