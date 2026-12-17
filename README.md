# Metrolist Manager

Metrolist Manager installs, updates, repairs and uninstalls Metrolist Desktop on Windows 10 and 11. It is a WinUI 3 app written in C# and ships as one self-contained executable for x64 and one for ARM64.

## Installation layout

```text
%LOCALAPPDATA%\Programs\Metrolist\
  app\
    Metrolist.exe
    install-manifest.json
    ...
  manager\
    MetrolistManager.exe
    install.json
```

> [!NOTE]
> The manager owns `app` and replaces that directory during repair or update. It keeps `manager`, registers the installation under HKCU, creates a Start Menu shortcut and optionally a desktop shortcut. It validates the download and every ZIP entry before it removes `app`. Replacement is direct: if it is interrupted after the removal, run the manager again. There is no automatic rollback.

## Commands

```text
MetrolistManager.exe install
MetrolistManager.exe update --pid <desktop-pid>
MetrolistManager.exe repair
MetrolistManager.exe uninstall
```

Every command supports `--silent`. Each architecture's manager installs only the portable ZIP built for that architecture, and it checks the `architecture` field of the ZIP's `install-manifest.json`.

## Building

The projects need the .NET 10 SDK. `src/MetrolistManager.Core` and the tests build on any OS:

```bash
dotnet test --project tests/MetrolistManager.Tests
```

Validate a release archive, including every entry's expanded size and CRC:

```bash
dotnet run --project tools/ValidatePayload -- /path/to/Metrolist-Desktop-windows.zip 14.0.0 x64
```

The WinUI app builds only on Windows. Publish it the way the Metrolist release workflow does:

```powershell
$icon = (Resolve-Path ..\Metrolist\desktopApp\src\desktopMain\resources\logo.ico).Path
dotnet publish src/MetrolistManager -c Release -r win-x64 -p:MetrolistVersion=14.0.0 "-p:MetrolistIcon=$icon"
```

MSBuild resolves a relative `MetrolistIcon` against the project directory, so pass an absolute path.

Use `-r win-arm64` for ARM64. On Windows, the test run also covers registry, shortcut and process handling. Set `METROLIST_MANAGER_E2E_BINARY` to a published `MetrolistManager.exe` to run the install, update and uninstall test against the real per-user registry and Start Menu.

> [!WARNING]
> A build without `MetrolistVersion` cannot install a release. The Metrolist release workflow binds production builds to a stable GitHub release and embeds the icon.

## Nightlies

A `MetrolistVersion` with build metadata, such as `14.1.0+91e22b2`, binds an x64 build to the `nightly` prerelease instead of a `v` tag. The nightly workflow rebuilds that release in place, so the manager still checks the payload's version and asks for the current nightly installer when a newer build replaced the one it was made for. Build metadata does not affect version order: a different nightly of the same base version counts as an update. The executable's file version is the base version, and its product version keeps the metadata.

To recover from an interrupted nightly update after the nightly moved on, run the current nightly installer, which installs its own build over the incomplete `app`. Managers built before nightly support reject a version with build metadata, so a nightly installation is serviced by its own `manager\MetrolistManager.exe`, which Apps and Features uses for uninstall, or by any later installer.

## First launch

The executable is a .NET single-file bundle. On its first run it extracts the .NET and Windows App SDK runtimes to `%TEMP%\.net\MetrolistManager\` and reuses them on later runs. The uninstaller removes the extraction folder of its temporary copy.
