Sadly ZZZ dev team announced End of Service of Zenless Zone Zero and rebranded to Honkai Impact 4th, therefore maintenance over this is over. Feel free to fork and update it, even if u have 0 knowledge u can do this with free ai from opencode and freebuff.

# ZZZ Manager

ZZZ Manager is a Windows companion app for the zenless-optimizer website. It lets the website
manage your Drive Discs in **Zenless Zone Zero** without clicking every disc yourself.

The app runs a small local server on your PC. When you start a job on the website (for example,
lock a list of discs), the website sends the job to the app. The app reads the game screen with
text recognition (OCR), finds the matching discs in Drive Disc storage, presses the right keys in
the game, and reads the screen again to verify the result. It reports each result back to the
website.

It is useful when you use the optimizer site to decide which discs to keep, lock, discard, equip
or create, and want the game changes done automatically.

## Features

- **Lock, unlock and mark discs as discarded.** One job can combine lock, unlock and discard
  instructions. The app scans Drive Disc storage, acts on each matching disc while it scans, and
  verifies the lock and discard state after every key press.
- **Duplicate discs are handled one by one.** Identical discs are separate items in the game, and
  the app acts on a separate tile for each instruction.
- **Equip in game.** Equips a target disc on a chosen agent, replaces the current disc, confirms
  the owner-switch prompt, or unequips a disc. The app checks the slot after the action.
- **Drive Disc Customization (tuning).** Creates a disc from the website by choosing the set,
  partition, main stat, sub-stats and Tune x01 or Tune x10, then clicks Skip, checks the Tuning
  Results screen and presses Return or Tune Again.
- **Upgrade discs (Enhance).** Opens the Enhance menu from the agent Equipment screen for any disc of the slot (equipped or not),
  uses **Add until next stage** and **Upgrade** to raise the disc to the next stage level (every
  stage is 3 levels: 3, 6, 9, 12, 15) or to the target level, checks the new level, and reports a
  disc at its level cap as already correct. This uses your EXP materials and Credits.
- **Dismantle discarded discs.** Opens the Dismantle Drive Discs screen from the warehouse or
  from the Drive Disc creation menu, clicks **Quick Select**, **Select all discarded** and
  **Confirm**, clicks **Dismantle**, confirms the S-Rank prompt and the **Obtained** screen, and
  checks that no discs stay selected. This removes every disc marked as discarded (it cannot be
  undone) and returns it for materials.
- **Material and cost checks.** Tuning and upgrading report the material cost and the balance
  read from the game, and stop before spending when the balance is below the cost. The manager
  health page (`/health`) lists which actions are ready, for example when the game is not open.
- **In-game Drive Disc filters.** For large jobs the app selects the matching sets (and
  partitions) in the game's filter dialog, scans only the filtered list, and clears the filter
  when the job ends. You can turn this off in the app.
- **Automatic retries and safe failure.** If a key press cannot be verified, the app retries once
  and then reports an error instead of pressing more keys. It never presses the discard key on a
  locked disc; it unlocks the disc first.
- **Dry run mode.** Scans and checks the game without sending any key presses or clicks. Use it
  to test the connection and matching before a live job.
- **Automatic updates.** On startup the app checks the latest GitHub release of
  `pingwinekZ/ZZZ-Manager-0delay`. When a newer version exists, it downloads the release zip,
  verifies its SHA-256 checksum, and asks you to restart to install it.
- **Cancel and diagnostics.** Cancel a running job from the app with the button or `Ctrl+Alt+Q`.
  Failed instructions save a screenshot, a short log and state details for troubleshooting.

## Requirements

- Windows 10 or Windows 11, 64-bit (x64).
- **.NET 10 Desktop Runtime (x64).** The release package does not include the runtime. If it is
  missing, Windows shows a prompt when you start the app with a link to the download page. You
  can install it from <https://dotnet.microsoft.com/download/dotnet/10.0> (choose **.NET Desktop
  Runtime 10.0**, Windows x64). You do not need the .NET SDK to run the release package.
- **Zenless Zone Zero** running in **English** at **1920×1080** (windowed or borderless). The
  screen reading layout is made for this resolution and language.
- The game running and logged in on a normal in-game screen or menu when a job runs.
- A website that can send jobs to ZZZ Manager (the zenless-optimizer Disc management page).
  Loopback websites on the same PC work automatically; public websites must be added in the app.
- If the game runs as administrator, run ZZZ Manager as administrator too. Windows blocks input
  from a lower-integrity app to an elevated game.

An internet connection is needed only for update checks and downloads. No account, API key,
installer or firewall rule is needed.

## Installation

The release package is a portable folder. It does not include an installer.

1. Install the **.NET 10 Desktop Runtime (x64)** if it is not already installed. To check, open a
   Command Prompt and run `dotnet --list-runtimes`. Look for `Microsoft.WindowsDesktop.App 10.x`.
2. Get the release package `ZZZManager-<version>-win-x64.zip` and its
   `ZZZManager-<version>-win-x64.zip.sha256` file (for example version `1.0.1`). If you download
   it from GitHub Releases, pick the `win-x64.zip` file.
3. Optional: check the file hash. In PowerShell, in the folder that holds the zip:

   ```powershell
   Get-FileHash .\ZZZManager-1.0.1-win-x64.zip -Algorithm SHA256
   ```

   The hash must match the value in the `.sha256` file.
4. Extract the whole zip to a writable folder, for example `C:\Tools\ZZZManager`. Do **not**
   extract it under `Program Files`; the app saves settings and logs next to `ZZZManager.exe`.
5. Run `ZZZManager.exe`.

The app is not code-signed, so Windows SmartScreen may show a warning. Choose **More info** and
then **Run anyway** only if you trust the source.

Keep the `Data` and `Resources` folders next to `ZZZManager.exe`. They contain the OCR model,
scan profiles, English game data and the job indicator image.

## Getting started

1. Start Zenless Zone Zero, set the language to English and the resolution to 1920×1080, and log
   in. Leave the game running.
2. Open `ZZZManager.exe`. The window shows **Manager server**, **Website address allowed to
   connect** and **Activity log**.
3. **Website address allowed to connect** already lists `https://pingwinekz.github.io`, which
   covers the public zenless-optimizer site at
   `https://pingwinekz.github.io/zenless-optimizer-0delay/`. If you use another website, add its
   address to the list as well, for example:

   ```text
   https://your-site.example
   ```

   Use only the scheme, host and port from the browser address bar. Do not include a path, a
   slash or a query. You can add one address per line or separate them with commas. Localhost
   addresses (`localhost`, `127.0.0.1`, `[::1]`, any port) are always allowed.
4. Keep **Manager enabled (accept jobs)** checked. Keep **Dry run (no game input)** unchecked for
   real actions. For a first test, turn Dry run on and start a small job.
5. Click **Start server**. The status line shows
   `Server listening on http://127.0.0.1:8765` (or the port you chose). You can open
   `http://127.0.0.1:8765/health` in a browser on the same PC to check it; it should show
   `"status":"ok"`.
6. Open the website's Disc management page in your browser. When the browser asks for permission
   to access apps or devices on the local network, allow it.
7. Start a job on the website, for example lock a few discs, **Equip in Game**, or tune a disc.
   The website sends the job to the app, then shows progress and results.
8. During the job, do not move the mouse or use the keyboard in the game. The app brings the game
   window to the front and sends input. A small animated disc indicator bounces on the screen
   while a job runs.
9. When the job ends, the results appear on the website and in the app's activity log.

### Result statuses

| Status | Meaning |
|---|---|
| `success` | The app changed the disc in game and verified it. |
| `already_correct` | The disc already had the requested state; no key was pressed for it. |
| `not_found` | No readable disc with that fingerprint was found in storage. |
| `ocr_error` | The app could not read a disc panel clearly, or a re-read failed. |
| `ui_error` | The game screen or filter action could not be completed or verified. No further keys were sent. |
| `aborted` | The job was cancelled before this instruction ran. |

Only `success` and `already_correct` are written back to the website's disc list.

### App window controls

| Control | What it does |
|---|---|
| Port | Local port for the server. Default `8765`. Change it while the server is stopped. |
| Start server / Stop server | Starts or stops the local server. |
| Manager enabled (accept jobs) | When off, the app pauses and rejects new website jobs. |
| Dry run (no game input) | Runs scans and checks but sends no game input. Use it for a safe test. |
| Use in-game filters | Lets the app use the game's Drive Disc filter for large jobs. Default on. |
| Cancel job (Ctrl+Alt+Q) | Cancels the running job. Remaining instructions are reported as `aborted`. |
| Updates / Check for updates | Shows the update state. The button checks for updates, or changes to **Restart to update** when a verified update is ready. |
| Check automatically | Checks GitHub Releases for a newer version when the app starts. Default on. |
| Status line | Shows the server address, paused/dry-run state, whether the game was found, and the job state. |
| Website address allowed to connect | List of public website origins that may send jobs. `https://pingwinekz.github.io` is listed by default; loopback is always allowed. |
| Activity log | Shows server events, job progress, key actions and errors. |
| Open logs folder | Opens `Data\diagnostics`, where failed instructions save their files. |
| Export diagnostics… | Saves a zip with the diagnostics, settings, error log and a short summary. Share it when you report a problem. |

## Configuration

Settings are saved in `Data\manager_settings.json` next to `ZZZManager.exe`. The app loads them
at startup and saves them when you change a control or close the window.

```json
{
  "port": 8765,
  "enabled": true,
  "dryRun": false,
  "useInGameFilters": true,
  "autoUpdate": true,
  "allowedOrigins": [
    "https://pingwinekz.github.io"
  ]
}
```

| Setting | Default | Effect |
|---|---|---|
| `port` | `8765` | Local port for the app server. The website must use the same port. |
| `enabled` | `true` | When `false`, the app pauses and returns a paused error to the website. |
| `dryRun` | `false` | When `true`, jobs check the game without sending any input. |
| `useInGameFilters` | `true` | Uses the game's Drive Disc filter to scan only the needed sets. |
| `autoUpdate` | `true` | Checks GitHub Releases for a newer version on startup. |
| `allowedOrigins` | `["https://pingwinekz.github.io"]` | Public website origins allowed to send jobs. The default covers the zenless-optimizer GitHub Pages site; add or remove origins in the app. |

If you change the port in the app, also set the same port in the website if the website has a
port setting.

The job indicator image is `Data\indicator.gif`. You can replace it with your own animated GIF
with a transparent background.

## Updating

The app checks for updates automatically when it starts (unless **Check automatically** is off).
You can also click **Check for updates** at any time.

When a new version is found, the app downloads the release zip in the background and checks its
SHA-256 hash against the `.sha256` file from the same GitHub release. If the hash does not match,
the download is removed and no update is installed. When the download is verified, a message asks
whether to restart now. Choose **Yes** to close the app, install the new files and start the new
version. Choose **No** to install later: the button changes to **Restart to update**.

**Restart to update** waits for any running job first. If a job is still running, finish or cancel
it before you restart. A small hidden update helper waits for ZZZ Manager to close, extracts the
new package over the app folder and starts `ZZZManager.exe` again. The update log is saved to
`Data\updates\update.log`.

Your settings are in `Data\manager_settings.json`, and your diagnostics are in
`Data\diagnostics`. These files are not inside the release zip, so they stay when the update files
are copied over your app folder. As a safety step, copy `Data\manager_settings.json` to a backup
before you update.

You can also update by hand:

1. Close ZZZ Manager.
2. Download the new `ZZZManager-<version>-win-x64.zip` from
   `https://github.com/pingwinekZ/ZZZ-Manager-0delay/releases` and check its `.sha256` file.
3. Extract the new package into a new folder, or over your old folder after you close the app.

If the new version needs a newer .NET Desktop Runtime, install it from the same Microsoft page.

## Troubleshooting

| Problem | What to do |
|---|---|
| Windows says .NET is missing or the app does not start | Install the **.NET 10 Desktop Runtime (x64)** from <https://dotnet.microsoft.com/download/dotnet/10.0> and start the app again. |
| Website shows a network or CORS error | Check that the server is running. Check that the website address in the app matches the browser address exactly (scheme, host, port). Allow the browser's local-network permission prompt. |
| Website says the manager is paused | Turn **Manager enabled** on. |
| Website says the manager is busy | Wait for the current job to finish, or click **Cancel job**. Only one job runs at a time. |
| The server does not start | Another program uses the port. Pick another port, click **Start server** again, and use the same port in the website. |
| The game is not found or a scan fails | Start the game in English at 1920×1080. If the game runs as administrator, run ZZZ Manager as administrator too. |
| Actions do nothing in the game | Turn **Dry run** off. Keep the game in the foreground while the job runs. Check that the game UI is English at 1920×1080. |
| The app warns that the OCR model is not ready | The package files are missing or moved. Extract the release zip again and keep `Resources\models` next to `ZZZManager.exe`. |
| A disc instruction failed | Click **Open logs folder** in the app and open the newest files in `Data\diagnostics`: a `.png` screenshot, a `.log` activity file and a `.json` state file. Use **Export diagnostics…** to save a zip and share it with the problem report. |
| Update check fails | Check your internet connection and try **Check for updates** again. The check uses `https://api.github.com/repos/pingwinekZ/ZZZ-Manager-0delay/releases/latest`. If no release is published yet, the app reports no public release. |
| Settings are not saved | Move the app from `Program Files` to a writable folder such as `C:\Tools\ZZZManager`. |
| The app closes with an error | Open `Data\error.log` in the app folder. |
| No job indicator is shown | Windows may not support capture exclusion on this PC, so the app hides the indicator to protect the image reading. This is not a failure. |

When you report a problem, include:

- The app version (shown in the window title and activity log).
- The instruction status and message from the website or activity log.
- A diagnostics zip from **Export diagnostics…** and, if present, `Data\error.log`.
- What you did just before the problem.

## Known limitations

- The game must use the English UI at 1920×1080. Other languages and resolutions are not
  supported by the screen layouts.
- Only one job runs at a time, and the server accepts jobs only while **Manager enabled** is on.
- The website cannot cancel a job through the API. Use **Cancel job** in the app or `Ctrl+Alt+Q`.
- The `Tune Again` option (`after: "again"`) for Drive Disc Customization has not been tested in
  the live game yet. The default `Return` flow is tested.
- The app is not code-signed.
- Some screens or actions fail closed: the app stops and reports an error instead of guessing when
  the game screen is unexpected.

## Privacy and data handling

- The app listens only on `127.0.0.1` (your own PC). Other devices on your network or the internet
  cannot connect to it.
- Only websites on the same PC (loopback) and the website addresses you add in the app may send
  jobs from a browser.
- Settings, logs, failure screenshots and diagnostics are stored next to the app in the `Data`
  folder. The app does not upload them anywhere; you choose when to export and share a
  diagnostics zip.
- The update check sends a request to GitHub (`api.github.com` for the release `pingwinekZ/ZZZ-Manager-0delay`).
  The release zip and its `.sha256` file are downloaded from GitHub only when a newer version is
  available. The app sends no disc or game data in these requests.
- Do not run untrusted programs on the same Windows account while the app server is running. Any
  local program can call the local server.

## For developers

Build and test from source with the .NET SDK 10.0 on Windows:

```powershell
# Fetch the pinned PP-OCRv5 model (verifies SHA-256)
powershell -ExecutionPolicy Bypass -File scripts\fetch-ocr-model.ps1

# Build and run (Debug builds include the calibration and test tools)
dotnet build ZZZManager.csproj -c Debug
dotnet run --project ZZZManager.csproj -c Debug

# Run unit tests
dotnet run --project tests\ZZZManager.Tests\ZZZManager.Tests.csproj -c Debug
```

Build the release package (framework-dependent `win-x64` zip and SHA-256):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

This writes `dist\ZZZManager-<version>-win-x64.zip` and `dist\ZZZManager-<version>-win-x64.zip.sha256`.
Use `-SkipTests` only for a quick local build.

Useful commands from a console:

```text
ZZZManager.exe --help          List all command-line commands.
ZZZManager.exe --preflight     Report the scan profiles, OCR model and game window status as JSON.
```

For the HTTP API, deployed-site setup, security details and the validation checklist, see
[MANAGER_API.md](MANAGER_API.md). For the roadmap and internal design, see [PLAN.md](PLAN.md).

## License and attribution

ZZZ Manager is released under the MIT License. See [LICENSE](LICENSE).

It is a fork of [ZZZ-Scanner.Next](https://github.com/ZztIsolation/ZZZ-Scanner.Next) (MIT,
Copyright (c) 2025 TeaHeart). The OCR model uses PP-OCRv5 from PaddleOCR (Apache-2.0). Full
details are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Zenless Zone Zero is a trademark of miHoYo/HoYoverse. This project is not affiliated with or
endorsed by them.
