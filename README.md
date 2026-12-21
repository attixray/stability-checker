# Stability Checker

Stability Checker records the last hour of Windows hardware readings so you can look back after a restart. Follow CPU usage, temperature and power, fan speeds, GPU temperature and voltages in the system tray or on a live chart. Select a minimum or maximum to see exactly when it happened.

**[Download the Windows x64 installer](https://github.com/attixray/stability-checker/releases/latest/download/StabilityChecker-win-Setup.exe)** · [Release notes](https://github.com/attixray/stability-checker/releases/latest) · [MIT license](LICENSE)

![Stability Checker showing an hour of CPU temperature, power and fan activity, with recent events and voltage readings](docs/images/overview.png)

*All screenshots use simulated readings.*

## First recording

1. Run `StabilityChecker-win-Setup.exe`. The app installs for the current Windows user and includes the .NET runtime. The app and installer are unsigned.
2. Open **Settings**. For additional CPU and motherboard sensors, choose **Install PawnIO** if offered. The app downloads the signed [PawnIO installer](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0) and checks its SHA-256 digest. Approve the installation in Windows, then choose **Enable sensors** to start the elevated reader for this session. Available sensors depend on your hardware and permissions.
3. Turn on **Start at sign-in** and leave **When closing → Hide to tray** selected. The dashboard starts in the notification area after you sign in. Click its icon to reopen it. The built-in recorder runs while the app is open or in the tray. Enable elevated sensor access again after restarting the app if needed.
4. After a reboot, drag left to **Before restart** on the timeline or use **Current session → Before restart**. This view becomes available once a recording exists from the previous boot. It can contain readings from a normal shutdown or an unexpected restart.

## Compare sensors

**CPU usage** shows the percentage of processor time in use across all logical processors. The recorder samples it about once a second and exports it as `CPU_load_pct`.

1. Click **CPU temperature**. Hold **Ctrl** and click **CPU power** and **CPU usage** to overlay all three. You can also Ctrl+click a sensor name in the table to add a voltage or fan speed.
2. Hover over the chart to read all selected values at the same second. Click to pin that time. The translucent lines share the time axis and use independent vertical scales. Compare the timing of changes and use **Readings** for the values in their original units.
3. The last sensor you enable appears on top of the chart and first in **Readings**. Ctrl+click a selected sensor twice to bring it to the front.
4. Ctrl+click again or use **×** beside a reading to remove it. A regular click on a card or sensor name returns to a single chart with a labelled vertical axis.

![CPU temperature, package power and total CPU usage overlaid on the same timeline](docs/images/compare.png)


The overview uses orange for CPU temperature, cyan for CPU power, gray for total CPU usage, magenta for GPU temperature and blue for fan speed. The +12 V trace is purple. The small blue and red dots still mark minimum and maximum readings.

![Five synchronized readings with matching card borders, lines and values](docs/images/compare-all.png)

## Read a candle chart

Choose **Candles** above the graph. The **5 min**, **15 min** and **60 min** views group readings into 5-, 15- and 60-second periods. Each wick spans the minimum and maximum. The body starts at the first valid reading. Choose its other end from the dropdown.

| Mode | Body endpoint |
| --- | --- |
| **Median** (default) | The middle reading after sorting, or the mean of the two middle readings. Short spikes remain visible in the wick. |
| **Average** | The arithmetic mean of valid readings in the interval. |
| **Last** | The final valid reading, as in a conventional open-high-low-close chart. |

Hollow bodies rise, filled bodies fall and a dash indicates little or no change. Hover for the interval, sample count and values. In comparison mode, the tooltip describes the topmost sensor with readings in that interval. **Readings** still shows each sensor at the selected second.

Periods follow the clock. At the edges of a chart only the visible portion is included. Missing values are ignored and empty periods stay blank. Switching back to **Line** restores the trace. Recording and raw CSV export keep their original resolution.

![CPU temperature candles with a median body and low and high wicks](docs/images/candles.png)


## Rewind the timeline

Drag the **Timeline** handle below the chart or click a point on the graph. When both recordings are available, the left segment covers **Before restart** and the right segment covers **Current session**. Each has its own time scale. Drag across the break to skip the unrecorded interval. The chart, statistics and CSV export use the selected session. The cards and the **Selected** column show the readings for that second. Switch sensors to compare them at the same time. The 5- and 15-minute charts follow the selection, while the cards and table keep their one-hour ranges.

- Use the arrow buttons, **Left / Right** or the mouse wheel over the timeline to step one second. Hold **Shift** to move by a minute with the keyboard or wheel.
- Press **Home** for the earliest retained reading across both sessions and **End** for the newest. A single step across the break moves directly between the last pre-restart reading and the first post-restart reading.
- Select **Live** to leave history and return to the current session. Recording continues while you inspect earlier readings.

![Before restart with the timeline on a selected second and a five-minute voltage chart](docs/images/timeline.png)

## Investigate a reading

In **Min & Max**, select **5 min**, **15 min** or **60 min**. Blue dots mark the lowest reading and red dots mark the highest. Select a value or its timestamp to locate the first occurrence on the chart. Missing measurements appear as gaps and are excluded from calculations.

![Min and Max view with timestamps for the lowest and highest values across twelve sensors](docs/images/ranges.png)

| Action | What to look for |
| --- | --- |
| Select a card or sensor row | The chart follows the selected signal. The overview cards and sensor table summarize the available portion of the last hour. |
| Open **Event log** | Inspect high CPU temperature or power, missing temperature samples and the lowest estimated +12 V reading. The 100 °C and 253 W markers are fixed reference points. |
| Choose **Pause view** | Freeze the display while recording continues. Press **Ctrl+Space** to resume. |
| Choose **Export CSV** | Save the session readings or export interval extrema and their timestamps from **Min & Max**. Timestamps include the UTC offset. |
| Hover over the tray icon | Read the current CPU temperature and power alongside their one-hour minimums and maximums. Right-click for settings, pause and exit. |

Values marked **EST** are estimates. On the Gigabyte B760 DS3H DDR4 with an IT8689E chip, unlabelled voltage channels use estimated divider ratios. One-second samples can miss brief voltage drops. These readings alone cannot identify the cause of a reboot.

<details>
<summary>More screenshots</summary>

**Event log**

![Event log with a voltage minimum and coincident CPU temperature and power peaks](docs/images/events.png)

**Light theme**

![Light theme with the estimated +12 V line and its minimum and maximum markers](docs/images/light.png)

</details>

## Local storage and updates

The built-in recorder samples approximately once per second. It keeps up to an hour from the current boot and the last available hour from the preceding boot in `%LocalAppData%\StabilityChecker.Data\sensors.sqlite`. Settings and sensor data stay on the PC. Uninstalling the app leaves the recordings in place.

If you already use a compatible background recorder, **Settings → Data source → Choose file** opens its SQLite database read-only. **Auto** restores discovery. When the status bar shows **Background recorder**, that process manages recording, permissions and retention separately.

The app checks GitHub Releases only when you choose **Settings → Updates → Check for updates**. If a newer version is available, choose **Apply & restart** to download it and restart the app. Monitoring works offline. Update checks and the optional driver download require internet access.

## Build from source

Use Windows x64, the .NET 10 SDK and PowerShell 7. Run these commands from the repository root.

```powershell
dotnet restore StabilityChecker.slnx
dotnet build StabilityChecker.slnx -c Release --no-restore
dotnet run --project tests/StabilityChecker.Checks -c Release --no-build
dotnet run --project src/StabilityChecker.Desktop -c Release --no-build
```

To run the checks and build the self-contained Windows installer and update feed, use a fresh version number for each release.

```powershell
./scripts/Pack.ps1 -Version 1.0.9
```

Publish the three files from `artifacts/releases/<version>/` together in the same GitHub release. Users only need the setup EXE. Velopack reads `releases.win.json` and downloads the matching full `.nupkg` for in-app updates.

[MIT license](LICENSE) · [Third-party notices](docs/ThirdParty.md)
