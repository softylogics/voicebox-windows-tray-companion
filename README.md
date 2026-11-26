# Voicebox Windows Tray Companion

A small Windows tray companion for Voicebox installations that need a reliable distinction between **hide** and **quit**.

This project is an external workaround for the Windows process-persistence behavior reported in [jamiepine/voicebox#729](https://github.com/jamiepine/voicebox/issues/729). It is not affiliated with or endorsed by the Voicebox project.

## What it does

- Starts Voicebox if it is not already running.
- Uses a single-instance mutex so repeated launches do not create duplicate tray icons.
- Double-click the tray icon to show Voicebox.
- Tray menu actions:
  - Show Voicebox
  - Hide Voicebox
  - Start Voicebox
  - Restart Voicebox
  - Quit Voicebox and Tray
- Detects stale Voicebox processes whose main window has disappeared or collapsed to a tiny placeholder.
- Waits for stale Voicebox processes to exit before starting a replacement instance.
- On quit, terminates the Voicebox process tree and Voicebox-owned WebView2 processes.
- Leaves unrelated WebView2 processes, including Windows Search, untouched.
- Removes the stale `.keep-running` sentinel when quitting.

## Safety scope

The companion targets only these exact Voicebox binaries:

```text
C:\Program Files\Voicebox\voicebox.exe
C:\Program Files\Voicebox\voicebox-server.exe
```

For WebView2, it only targets processes whose command line identifies the Voicebox profile/application:

```text
webview-exe-name=voicebox.exe
sh.voicebox.app
```

It does not delete Voicebox profiles, generations, captures, models, caches, or the database. It does not terminate all `msedgewebview2.exe` processes.

## Requirements

- Windows 10/11
- Voicebox installed at the default location: `C:\Program Files\Voicebox`
- .NET 9 SDK only if building from source

The published release is self-contained and does not require .NET to be installed.

## Build from source

From the repository directory:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

The executable is produced at:

```text
bin\Release\net9.0-windows\win-x64\publish\VoiceboxTray.exe
```

## Install/use the release

1. Download `VoiceboxTray.exe` from the [Releases](../../releases) page.
2. Verify its SHA-256 checksum against `SHA256SUMS.txt`.
3. Run it.
4. Optionally create a shortcut in `shell:startup` to start it with Windows.

The release binary is currently unsigned. Users who do not want to run an unsigned binary should build it locally from the published source.

## Uninstall

Exit the companion using **Quit Voicebox and Tray**, then delete `VoiceboxTray.exe` and its shortcut. The companion does not install a service or modify Voicebox application data.

## License

MIT. See [LICENSE](LICENSE).
