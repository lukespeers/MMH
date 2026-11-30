# MMH (Multi Monitor Helper)

WPF app (.NET 10, `net10.0-windows7.0`) that switches between display profiles: which displays are enabled and which is primary.

## Build

`dotnet build` fails (MSB4803) because of the COM reference in `MMH.csproj`. Build with Visual Studio's MSBuild instead:

```
"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" MMH.csproj -nologo -v:m
```

Output: `bin\Debug\net10.0-windows7.0\MMH.exe`. A running MMH.exe locks this folder, so close it before building.

## How it works

- **Applying a profile**: `MainWindow.ApplyProfile` generates a PowerShell script using the [DisplayConfig](https://www.powershellgallery.com/packages/DisplayConfig) module (`Enable-Display`, `Disable-Display`, `Set-DisplayPrimary`), writes it to `scripts\AlterDisplays.ps1` and runs it **without admin and with no window** (DisplayConfig doesn't need elevation). Only if that exits 1 does `RunScript` retry elevated (UAC, window hidden).
  - `WrapWithDiagnostics` wraps each line in its own try/catch by default. Multi-line blocks must use `perLine: false`, because appending `-ErrorAction Stop` after a `}` breaks parsing.
  - Profiles have 3 slots, but 2 or 3 monitors may be connected. Each step checks `Get-DisplayInfo` first. A missing display that should be off is skipped. A missing display that should be on (or primary) is written to `scripts\missing-displays.txt`, and the script exits with code **2**, which makes the app show a notice. Exit code **1** means a real failure.
- **Orientation**: after an Apply, each monitor is compared with the orientation last confirmed **for that profile** (`orientation.json`, keyed `Profile{n}|{monitor DeviceID}`). On a mismatch, `OrientationPromptWindow` shows a four-petal "DOWN" clover, and `OrientationConfirmWindow` offers Keep/Revert (15 s auto-revert). Rotation uses `ChangeDisplaySettingsEx` in `MonitorHelper.SetOrientation` and needs no admin rights.
  - DMDO math: picking the petal rotated `k` quarter-turns clockwise sets orientation `(current - k) mod 4`. Verified on real hardware.
  - Windows can't detect a physical rotation of a monitor. Only a change in Windows' own orientation or aspect ratio is detected; the **Check Orientation** button covers the rest.
- **Monitor layout per profile**: `LayoutWindow` edits a profile's saved layout (position + rotation of each monitor) without touching the screens; `LayoutStore` keeps it in `layouts.json`, keyed by monitor DeviceID. After an Apply, `RestoreSavedLayoutAsync` moves/rotates the monitors that are on (shifted so the current primary stays at 0,0) via `MonitorHelper.ApplyLayout` (`ChangeDisplaySettingsEx` with `CDS_NORESET`, then one apply; no admin), and confirms their orientation so the orientation prompt doesn't ask again.
- **Main window**: clicking a profile card selects it (Edit mode and the Layout editor work on the selected profile); each card's Apply button applies it. The Active pill comes from the live display state (`Get-DisplayInfo`), not the last profile applied.
  - Each card's small display icons draw the profile's saved layout (position, portrait/landscape, size by resolution) when it has one; displays that are off or not in the layout are plain boxes. Slots (DisplayConfig `DisplayId`) are matched to layout keys through the GDI device name while a display is on, else through the hardware id in its `DevicePath` (e.g. `DELA114`).
  - A monitor's key (`MonitorInfo.Key`) is the **active** monitor on its output: `\\.\DISPLAYn` also lists monitors that were attached to it before.
  - Layouts saved before that fix (#23) can hold a wrong or duplicated key. `LayoutStore.RepairKeys` re-points such an entry to the one connected, not-yet-used monitor with the same resolution, saves, and logs `Layout repaired: ...`. It runs on each live display read, before the Layout editor opens and before a layout is restored.
- **Identify Monitors**: `MonitorBadgeWindow`, a full-screen overlay in the same clover style. Esc or a click closes every monitor's overlay.

## Files at runtime

- `profiles.json`, `orientation.json` and `layouts.json`: next to the exe.
- Logs: `%LocalAppData%\MMH\logs\mmh-YYYY-MM-DD.log`. They contain the generated script and a transcript with DisplayConfig's before/after display table.

## Workflow

GitHub Issues are the tickets. Each change goes on a branch `feature/<issue#>-<slug>` (created via `gh issue develop`), is tested locally, then merged through a PR whose body says `Closes #<issue#>`. Never commit straight to `master`.
