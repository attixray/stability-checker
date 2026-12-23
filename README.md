# Stability Checker

Stability Checker records Windows hardware readings in a size-limited database so you can look back after a restart. Follow CPU usage, temperature and power, fan speeds, GPU temperature and voltages in the system tray or on a live chart. Select a minimum or maximum to see exactly when it happened.

**[Download the Windows x64 installer](https://github.com/attixray/stability-checker/releases/latest/download/StabilityChecker-win-Setup.exe)** · [Release notes](https://github.com/attixray/stability-checker/releases/latest) · [MIT license](LICENSE)

![Default five-minute view with CPU temperature, usage and power overlaid above the recording timeline and voltage readings](docs/images/overview.png)

*Screenshots show Stability Checker 1.0.20 with simulated readings.*

## First recording

1. Run `StabilityChecker-win-Setup.exe`. The app installs for the current Windows user and includes the .NET runtime. You can leave the [optional CPU power service](#optional-windows-service) unchecked for monitoring only. The app and installer are unsigned.
2. Open **Settings**. For additional CPU and motherboard sensors, choose **Install PawnIO** if offered. The app downloads the signed [PawnIO installer](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0) and checks its SHA-256 digest. Approve the installation in Windows, then choose **Enable sensors** to start the elevated reader for this session. Available sensors depend on your hardware and permissions.
3. Turn on **Start at sign-in** and leave **When closing → Hide to tray** selected. The dashboard starts in the notification area after you sign in. Click its icon to reopen it. The built-in recorder runs while the app is open or in the tray. Enable elevated sensor access again after restarting the app if needed.
4. After a reboot, drag left to **Before restart** on the timeline or use **Current session → Before restart**. This view becomes available once a recording exists from the previous boot. It can contain readings from a normal shutdown or an unexpected restart.

## CPU power limits

On the Intel Core i7-14700K with PawnIO and the [optional Windows service](#optional-windows-service) installed, open **Settings → Power limits**. The modal dialog reads the active limits immediately and every three seconds until closed. The fields and the option to enable startup become available after a valid, unlocked reading. The live reading can change while you edit without replacing your draft. The startup row shows which limits the service will use, even when they differ from the live limits.

![CPU power limits dialog showing live readings, 180 W and 220 W targets, and the startup profile enabled](docs/images/power-limits.png)

PL1 limits average CPU package power over sustained work. PL2 responds to short power spikes. For example, 180 W / 220 W allows an extra 40 W for bursts, while 180 W / 180 W provides no extra burst allowance. Brief overshoots can still occur. For example, a PL1 time constant (Tau) of 56 seconds controls how quickly the average responds, while a PL2 register window of 2.44 milliseconds relates to short spikes. Neither sets a fixed duration for turbo. The dialog displays the time windows from the CPU register. These limits apply to CPU package power only. See [Intel's package power control definitions](https://cdrdv2-public.intel.com/743844/743844-015.pdf#page=77).

Enter 125–253 W for each, with PL1 at or below PL2. Press **OK** to apply and save edited limits and return to Settings. **Cancel**, **Esc** and **×** discard unconfirmed edits. The service checks the package lock and verifies writes twice. It leaves the time windows and BIOS settings unchanged.

**Remove override** queues a reset. Choose **Undo** to cancel it. Confirming with **OK** turns off the startup profile and restores the PL1 and PL2 values that were active before Stability Checker first changed them during this Windows boot. The protected rollback record expires on reboot. If no record exists or a different controller has changed the pair, the service leaves the live values alone.

Turn on **Apply saved targets at Windows startup** and press **OK** to use the displayed limits at startup. When enabled, confirming new limits updates that profile. Changing just the startup switch and confirming it leaves the active limits alone. The service applies its profile once when it starts, including before Windows sign-in. Switching it off prevents future startup writes. Restart Windows to let firmware initialize the limits again, or confirm **Remove override** to undo the change immediately. Firmware and other power controls can override the MSR values.

### Optional Windows service

Run the Windows x64 setup and select **Install CPU power service (optional)** to add **Stability Checker Power** (`StabilityCheckerPower`). This option is off by default and requires an Intel Core i7-14700K. The desktop and the service each include a .NET runtime. No SDK, PowerShell scripts or separate runtime installation are needed.

![Windows setup with the optional CPU power service unchecked and a notice about installing PawnIO](docs/images/setup.png)

1. If PawnIO is missing, setup offers to download its official installer from GitHub. It checks the SHA-256 digest before launching it. Finish the driver installation and approve the Windows prompt. If the driver needs a reboot, run setup again after restarting Windows.
2. Approve the service prompt with the same Windows administrator account. Declining the driver or service leaves the desktop installed. On a new installation, the startup profile is off and the service does not change CPU limits.
3. To add the service later or update it, run the full setup again and select the optional service checkbox. A service update keeps your settings and restarts the service only if it was running. An enabled startup profile is applied when it restarts. Silent setup (`--silent`) and in-app updates install the desktop only.

The installer places the service under `Program Files\StabilityChecker.PowerService` with write access restricted to administrators and SYSTEM. The service runs as LocalSystem with a restricted privilege list and depends on PawnIO. It accepts a fixed set of commands from the installing Windows account and SYSTEM over a local named pipe. Any process running as that user can request these operations. There is no network listener or general register API. If the service is unavailable, the controls report an error without requesting elevation.

Desktop updates and uninstallation leave the service installed. To remove it, turn off **Apply saved targets at Windows startup**, then run `Stop-Service StabilityCheckerPower` and `Remove-Service StabilityCheckerPower` in an elevated PowerShell 7 session. Once the service is gone, remove its installation folder. Reboot to restore the firmware limits.

## Compare sensors

**CPU usage** shows the percentage of processor time in use across all logical processors. The recorder samples it about once a second and exports it as `CPU_load_pct`.

1. Click **CPU temperature**. Hold **Ctrl** and click **CPU power** and **CPU usage** to overlay all three. You can also Ctrl+click a sensor name in the table to add a voltage or fan speed.
2. Hover over the chart to read all selected values at the same second. Click to pin that time. The translucent lines share the time axis and use independent vertical scales. Compare the timing of changes and use **Readings** for the values in their original units.
3. The last sensor you enable appears on top of the chart and first in **Readings**. Ctrl+click a selected sensor twice to bring it to the front.
4. Ctrl+click again or use **×** beside a reading to remove it. A regular click on a card or sensor name returns to a single chart with a labelled vertical axis.

![One-hour comparison with CPU usage on top of power and temperature](docs/images/compare.png)

The overview uses orange for CPU temperature, cyan for CPU power, gray for total CPU usage, magenta for GPU temperature and blue for fan speed. The +12 V trace is purple. The small blue and red dots still mark minimum and maximum readings.

![Five synchronized readings with matching card borders, lines and values](docs/images/compare-all.png)

## Read a candle chart

On first launch, Stability Checker shows **CPU temperature**, **CPU usage** and **CPU power** together in **Line** mode over the last **5 minutes**. The temperature trace is on top. Select **Candles** for the **Median** view. Each wick reaches the lowest and highest valid readings. The **5 min**, **15 min** and **60 min** views use 5-, 15- and 60-second periods respectively.

| Mode | Body | Horizontal mark |
| --- | --- | --- |
| **Median** (default) | 25th to 75th percentile, the middle half of the readings | Median |
| **Average** | Mean ± one population standard deviation, clipped to the observed minimum and maximum | Arithmetic mean |
| **Last** | First to last valid reading. Hollow bodies rise and filled bodies fall. | A dash when the two values coincide |

Hover for the interval, sample count, minimum, maximum and mode-specific values. The Average tooltip shows the actual standard deviation and flags a clipped body. In comparison mode, the tooltip describes the topmost sensor with readings in that interval. **Readings** still shows each sensor at the selected second.

For example, with 55 readings at 40 °C and five at 100 °C, the median and both quartiles are 40 °C. The body collapses to a line at 40 °C while the wick still reaches 100 °C. The mean is 45 °C and the standard deviation is 16.58 °C. The visible Average body runs from 40 °C to 61.58 °C.

Percentiles use linear interpolation at zero-based index `(n - 1) × p` in the sorted readings. Population standard deviation uses all valid readings in the interval, with divisor `n`. Periods follow the clock. At chart edges only visible readings are included. Empty periods stay blank. Select **Line** for the original trace. Raw recording and CSV export keep their original resolution.

![CPU temperature with a P25–P75 body, a median mark and full minimum and maximum wicks](docs/images/candles.png)

## Restore your chart after a restart

Stability Checker saves the selected sensors in layer order, the **Line** or **Candles** view, your preferred candle calculation and the 5-, 15- or 60-minute range when you change them. The file is local to your Windows account at `%LocalAppData%\StabilityChecker.Data\settings.json`. Both normal and tray launches restore the chart with current readings. Pausing, hovering and scrubbing through a previous recording do not save a frozen timestamp.

## Rewind the timeline

Drag the **Timeline** handle below the chart or click a point on the graph. When earlier boots are available, the left segment covers the retained history before the last restart and the right segment covers **Current session**. Marks on the left separate older boots. The session menu lists each retained boot. Each has its own time scale. Drag across the break to skip the unrecorded interval. The chart, statistics and CSV export use the selected session. The cards and the **Selected** column show the readings for that second. Switch sensors to compare them at the same time. The 5-, 15- and 60-minute charts follow the selection. The cards and table summarize the last hour of the selected session.

- Use the arrow buttons, **Left / Right** or the mouse wheel over the timeline to step one second. Hold **Shift** to move by a minute with the keyboard or wheel.
- Press **Home** for the earliest retained reading across all saved sessions and **End** for the newest. A single step across the break moves directly between the last pre-restart reading and the first post-restart reading.
- Select **Live** to leave history and return to the current session. Recording continues while you inspect earlier readings.

![Before restart with the lowest estimated +12 V reading selected on a five-minute chart](docs/images/timeline.png)

## Investigate a reading

In **Min & Max**, select **5 min**, **15 min** or **60 min**. Blue dots mark the lowest reading and red dots mark the highest. Select a value or its timestamp to locate the first occurrence on the chart. Missing measurements appear as gaps and are excluded from calculations. Long gaps are shown as breaks. The raw CSV includes all retained measurements for the selected boot, regardless of chart zoom.

![Min and Max view with timestamps for the lowest and highest values across twelve sensors](docs/images/ranges.png)

| Action | What to look for |
| --- | --- |
| Select a card or sensor row | The chart follows the selected signal. The overview cards and sensor table summarize the available portion of the last hour. |
| Open **Event log** | Inspect high CPU temperature or power, missing temperature samples and the lowest estimated +12 V reading. The 100 °C and 253 W markers are fixed reference points. |
| Choose **Pause view** | Freeze the display while recording continues. Press **Ctrl+Space** to resume. |
| Choose **Export CSV** | Save the session readings or export interval extrema and their timestamps from **Min & Max**. Timestamps include the UTC offset. |
| Hover over the tray icon | Read the current CPU temperature and power alongside their one-hour minimums and maximums. Right-click for settings, pause and exit. |

## Motherboard sensors

The 1.0.22 source includes an offline database covering **761 distinct motherboard names**. The Intel and AMD Gigabyte catalogs list 504 and 255 names respectively. Additional profiles cover the ASUS P8H77-I and Biostar A960D+V2. These counts describe the catalog. Actual readings depend on the controller, board revision, firmware and driver access. The optional Intel power service is separate from sensor monitoring.

- Open **Settings → Enable sensors** with the built-in recorder. **Cooling** lists fan speeds and temperatures across controllers. Each row identifies the chip and channel. A stopped fan can report 0 RPM. Missing samples appear as gaps.
- **Voltages** shows named supply rails from LibreHardwareMonitor. When the manufacturer, board and chip match a profile, the recorder can also convert raw inputs using the documented voltage dividers. For example, the Gigabyte B660M DS3H DDR4 and B760 DS3H DDR4 profiles for IT8689E use the same three dividers. Where several configurations match, only shared mappings are used.
- Values marked **EST** are estimates. One-second samples can miss brief voltage drops. A low reading alone cannot identify the cause of a reboot.
- On other hardware, the recorder uses available LibreHardwareMonitor readings. Unidentified voltage inputs stay in the local diagnostic report.

### Troubleshoot missing readings

After enabling sensors, wait about ten seconds and select **Settings → Copy sensor report**. The report goes to the clipboard. It includes the board model, profile version, chip identifiers, channel labels, available values and mapping decisions. The reader retries incomplete Super I/O discovery up to three times.

| Report entry | Meaning |
| --- | --- |
| `Super I/O chips detected: 0` | Check driver access and any LPC error shown in the report. A board profile needs a readable controller. |
| `not exposed by library` | The profile lists a channel that LibreHardwareMonitor did not return. |
| `unmapped` | The reader found a raw input without a matching conversion. |
| `library only` | The recorder is using the library's channel information for this chip. |

For a support request, include the board revision and a comparison with the firmware's hardware monitor if possible. Review the report before sharing. External recorders manage their own sensor access and conversions.

<details>
<summary>More screenshots</summary>

**Single sensor**

![CPU temperature over one hour with minimum and maximum markers and recent events](docs/images/temperature.png)

**Event log**

![Event log with a voltage minimum and coincident CPU temperature and power peaks](docs/images/events.png)

**Light theme**

![Light theme with the estimated +12 V line and its minimum and maximum markers](docs/images/light.png)

</details>

## Local storage and updates

The built-in recorder samples approximately once per second. **Settings → Database size limit** sets the maximum size of `%LocalAppData%\StabilityChecker.Data\sensors.sqlite` in decimal MB. The default is **20 MB**. Enter a whole number from 1 to 500 and choose **Apply**. Reducing the limit requires confirmation and can permanently remove older measurements. The writer reads the new setting on its next sample.

![Settings with a 20 MB database size limit, sensor access, CPU power limits and manual updates](docs/images/settings.png)

The limit applies to the main database file, rounded down to whole SQLite pages. The WAL, shared memory, temporary files and CSV exports are separate. At capacity, the recorder reuses space from the oldest readings across all boots. There is no fixed time, row or boot count cutoff. Available history depends on sensor count and sampling rate. Settings and sensor data stay on the PC. Uninstalling the app leaves the recordings in place.

If you already use a compatible background recorder, **Settings → Data source → Choose file** opens its SQLite database read-only. Choosing the built-in database switches back to local recording. **Auto** restores discovery. When the status bar shows **Background recorder**, that process manages recording and permissions. The compatible auto-discovered recorder also reads its size setting from a `.limit-mb` file alongside its database. Other external databases are read-only and manage retention independently.

Choose **Settings → Updates → Check for updates** to check GitHub Releases manually. Choose **Apply & restart** for an application update. When the application is current, the same check looks for a newer [profile database](src/StabilityChecker.Desktop/Profiles/version.json). Choose **Update profiles** to download it, then restart the app and enable sensors again. The app verifies the catalog hashes before replacing the local copy. If the cache is damaged, the reader uses the bundled database. Monitoring works offline.

## Build from source

Use Windows x64, the .NET 10 SDK and PowerShell 7. Run these commands from the repository root.

```powershell
dotnet restore StabilityChecker.slnx
dotnet build StabilityChecker.slnx -c Release --no-restore
dotnet run --project tests/StabilityChecker.Checks -c Release --no-build
dotnet run --project src/StabilityChecker.Desktop -c Release --no-build
```

To run the checks and build the Windows installer and update feed, use a fresh version number for each release. The packaging script compiles a small WPF setup wizard with the .NET Framework compiler included with Windows. The wizard embeds the Velopack desktop installer and the self-contained power service.

```powershell
./scripts/Pack.ps1 -Version 1.0.22
```

Publish the three files from `artifacts/releases/<version>/` together in the same GitHub release. Users only need the setup EXE. Velopack reads `releases.win.json` and downloads the matching full `.nupkg` for in-app updates.

[MIT license](LICENSE) · [Third-party notices](docs/ThirdParty.md)
