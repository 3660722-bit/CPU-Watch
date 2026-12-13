# CPU Watch

**Windows froze yesterday. Which process was busy?** Click a spike to see CPU, GPU and memory use for each process at that moment. CPU Watch keeps up to 30 days of recorded history on your PC.

[Download the free Windows x64 ZIP](https://github.com/3660722-bit/CPU-Watch/releases/download/v2.2.3/CPU-Watch-2.2.3-x64.zip) · [По-русски](README.ru.md) · [Privacy](PRIVACY.md) · [Report an issue](https://github.com/3660722-bit/CPU-Watch/issues)

CPU Watch runs in the system tray. Open **Anomalies** to see repeating crashes, service failures, hangs and resource growth. Select an event to compare it with CPU, GPU and memory use within two minutes on either side.

![CPU Watch diagnostics showing a cluster of crashes and nearby processes on sample data](media/en/anomalies.png)

## What triggers an alert?

| Signal | What to check |
| --- | --- |
| A process keeps using at least 0.85 of one logical CPU for five minutes | A stuck worker can hide behind a small total CPU percentage. On a 24-thread PC, one busy thread accounts for just over 4%. |
| An app or service fails repeatedly within five minutes | Look at the event IDs, faulting modules and the timing of restarts. |
| Memory, video memory or handle counts keep climbing | Follow the same process instance over time. Check whether usage drops when its work finishes. |

These are diagnostic clues. A render, a game or a build can also trigger them. CPU Watch does not detect malware, stop processes or restart services.

## Investigate a process

Right-click a process in either view or press Shift+F10. Copy its name, PID or executable path, reveal the file in Explorer, or open its graph. Paths are queried only when you open the menu. Windows must confirm that the PID still belongs to the same running process. Protected, exited and event-only entries may have no path.

Choose **Review with AI** to preview the selected sample or period summary. The process name and PID are hidden by default. Paths are never included. **Ask Ollama** sends the preview to your configured local service on request. **Copy for AI** prepares a prompt for manual pasting into an assistant of your choice.

## Go back to the moment it happened

Click a peak to see the processes observed at that time. Double-click a process in the compact view to follow its history. Use **Yesterday** to investigate an earlier slowdown, or mark a freeze so you can find the time later.

![Process history with sample data](media/en/history.png)

- Up to 30 days of local history. Sampling starts when the app runs. Sleep and gaps in collection remain gaps.
- CPU and GPU in the same table, plus RAM, video memory, I/O and handles where available. Separate launches are identified by PID and start time.
- Windows events, error reports and optional timestamped text logs in one view. Review a report before exporting it. Local Ollama integration is optional.
- Ten-second process sampling can miss short jobs and spikes. Individual GPU counters depend on Windows and the driver. Shared allocations can be counted multiple times.

## See which cores and GPU engines are busy

![Core and GPU map with sample processes](media/en/hardware.png)

Open the hardware map in compact mode. Change its averaging window from 1 to 300 seconds to reuse recent samples. The core cells keep their size as you resize the window. Compact mode has a fixed width and remembers the height separately with the map open or closed. Closing the map stops detailed core and GPU polling. Process history continues in the tray.

## Run it

1. Extract the release ZIP on Windows 10 or 11 x64 with .NET Framework 4.8. Run `CpuWatch.exe`. The portable build is unsigned.
2. Right-click the tray icon to switch between English and Russian, manage startup, open the log or exit. Closing the main window keeps monitoring active.
3. Launch with `--tray` to start hidden, `--diagnose` to open diagnostics, or `--en` / `--ru` to override the language for a new instance.

The portable version can request administrator approval for three optional tools: short-lived process events, a timed per-process network measurement and access to a restricted Lenovo CPU sensor. The Microsoft Store build omits those elevated features and uses Windows startup settings. The screenshots use sample data.

## Build on Windows

Run `.\build.ps1 -Stage` in PowerShell for a tested portable build named `CpuWatch.next.exe`. The script uses the x64 .NET Framework compiler included with Windows and tests live counters as well as sample data. For the unsigned Store package, install the Windows SDK and run `.\build.ps1 -Store`. Publishing under a different account requires your own package identity.

[Privacy and local data](PRIVACY.md) · Please remove personal information before posting screenshots or reports in public issues.
