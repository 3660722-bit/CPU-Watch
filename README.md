# CPU Watch

**A process showing just 4% CPU can keep an entire logical core busy.** On a 24-thread PC, that was enough to hide a runaway background service. It’s why we built CPU Watch.

Click a spike from yesterday to see which processes were running, how much CPU, GPU and RAM they used, and what Windows logged around that time. CPU Watch keeps up to **30 days of history on your PC**, including processes that have already exited.

[Download the free Windows x64 ZIP](https://github.com/3660722-bit/CPU-Watch/releases/download/v2.4.8/CPU-Watch-2.4.8-x64.zip) · [Microsoft Store](https://apps.microsoft.com/detail/9N5JK1HR2C4L) · [По-русски](README.ru.md) · [Privacy](PRIVACY.md) · [Report an issue](https://github.com/3660722-bit/CPU-Watch/issues)

## Two busy cores. Six waiting. Can Windows spread the work?

![Simulated weekly averages for eight performance cores and sixteen efficiency cores. The two examples have the same 27% P-core average.](media/en/core-balance.png)

**Same 27% average across eight P-cores. Two very different weeks.** On the left, two cores carry most of the work. On the right, the same total load is shared more evenly. Both maps use illustrative data to show the goal. Actual results depend on the workload and Windows scheduling.

Switch on **Auto** beside **Core optimization** in Compact. CPU Watch compares core loads over an hour, a day or a week. At a scheduled check it can suggest a less busy core for one eligible background thread, keeping P-cores with P-cores and E-cores with E-cores. Windows keeps control. CPU Watch checks the result and restores the original preference if the change falls short. [How the trial works](#core-optimization)

## What we caught in testing

### Why did a keyboard wrist rest show up in a CPU investigation?

CPU Watch showed **13 RazerAppEngine processes using 13.12% CPU together** on a 24-thread PC. That's the equivalent of just over three logical cores. The Synapse log supplied the clue. It reported the BlackWidow V4 Pro wrist rest connecting and disconnecting about **31 times per second**.

We detached the wrist rest and compared two five-minute windows in CPU Watch.

| RazerAppEngine, all 13 processes | Before | After |
| --- | ---: | ---: |
| Average CPU | 13.12% | 0.28% |
| Average Write I/O | 37.1 MB/s | 38.6 KB/s |

We reattached the wrist rest during the second window. The loop didn't return, and CPU averaged **0.42%** over a later five-minute window. Whether the contacts, firmware or Synapse caused the loop on this PC remains open. Write I/O includes device and network traffic.

**In 2.4.4**, CPU Watch checks for this pattern and suggests the same test when it finds fresh evidence. The check leaves Synapse running.

### Other findings

| Clue | What we found |
| --- | --- |
| **One logical processor stayed near 100%** | In the investigation that started this project, NVIDIA Display Container accounted for 4.16% of total CPU. After a targeted service restart, a later 60-second sample measured 0.024%. We saw another brief spike, so the underlying cause remains open. |
| **13,962 extra handles in under an hour** | CPU Watch showed a Razer background process climbing from 129,663 to 143,625 open handles. A steady climb across samples made it a candidate for leak investigation. |
| **Memory pressure in 41 minutes** | A helper process reached about 28 GiB of private commit on a 32 GiB PC. Its resident memory told only part of the story. CPU Watch now checks for fast commit growth while available RAM is low. |

These are individual observations from development. A warning gives you a process and a time range to investigate. It cannot establish the cause on its own.

## Start with the event

**Anomalies** shows repeating crashes, service failures, hangs and resource growth over the last 24 hours by default. You can switch to 7 or 30 days. Select an event to compare it with CPU, GPU and memory use within two minutes on either side.

![CPU Watch diagnostics showing a cluster of crashes and nearby processes on sample data](media/en/anomalies.png)

## What changed after a restart? · 2.4.8

**CPU and GPU at a glance.** In Compact and Snapshot, the graph behind each percentage shows up to two minutes of samples. Each cell scales to its own peak with a 1% minimum range. Compare the numbers for absolute load. Group rows sum CPU and show the highest GPU reading among their members. A historical snapshot ends at the selected sample.

**Cycles · 2 h** in Anomalies looks for evenly spaced bursts of CPU, I/O reads or writes in the last two hours. It reports the strongest repeating pattern per process instance, including the number of peaks and their spacing. Regular jobs can be healthy. Process I/O can include network and device traffic.

**After restart** checks up to 64 recent likely handoffs in the selected interval. It compares the last ten minutes before the change with minutes 2–12 and 20–30 of the next run. For Handles it compares growth per hour. An early result is provisional. Matching names, timing and available parent and exit data help exclude concurrent instances, but do not prove a restart or its effect.

Both checks run locally on diagnostics refresh. They use existing samples, skip gaps and do not issue new popups or restart anything.

## Disk & network in 2.4.7

Open **Tasks → Disk & network**. Each chart holds up to five minutes of samples while the page is visible. Pick a physical disk or an active network adapter above its chart. Summing adapters can count traffic twice when a VPN or virtual switch is active.

The process table covers all devices. It starts with the largest combined disk read and write rates. Click a column heading to sort by CPU, disk Read or Write, IOPS (reads plus writes per second), RAM or Handles. Search by name or PID. Double-click a row for its history. Historical Read and Write include general I/O and can differ from the live disk counters.

The portable build offers **PID traffic · 60 s**. With Windows permission, RX and TX show average TCP and UDP bytes per second since capture began, including local connections. The final average stays on this page. A dash means no reliable sample, including processes created after capture started. Leaving the page or hiding the window clears the readings and stops the capture. This feature does not save a report.

## Tasks in 2.4.6

Open **Tasks** at the bottom of either view or in the tray menu. **Ctrl+N** opens an EXE picker. The Windows Task Manager shortcut is at the top right of Tasks.

- **Performance** shows five minutes of CPU, GPU, RAM and VRAM. Combined physical disk read and write rates appear after two samples on this page and are cleared when you leave.
- **Startup apps** lists Run entries and startup folders. A dash means the state is unknown. Double-click for file properties. Use Windows Settings to enable or disable entries.
- **Services** supports search by name, description or PID. Double-click to view the host process graph, which may cover several services. Right-click to start, stop or restart eligible third-party services with confirmation and existing permissions.

In a process table, expand a group and right-click an individual process. Available actions depend on the window, permissions and exact running instance. Priority changes apply to this run only. Restart launches without arguments. Force quitting can lose unsaved work.

## CPU Watch 2.4.5

**Auto** is now the default. CPU Watch samples every 10 seconds in the tray and every 2 seconds with the window open. An alert starts five minutes of faster sampling. Detected full-screen apps and foreground 3D workloads keep Auto at 10 seconds. Choose **Eco** or **Active** next to the language selector to lock the interval.

In two separate two-minute tray tests on one 24-thread PC, CPU Watch averaged 1.59% of one logical core in 2.4.4 and 0.26% in 2.4.5. These are short measurements on one system. The monitor now reads Windows counters directly when available and uses less temporary memory when compressing history.

## CPU Watch 2.4.4

**Distributed background load** now shows up in Anomalies. CPU Watch adds up CPU use and disk writes across a parent and its same-name children, even when each process stays below the alert threshold. Expand the group in Snapshot to see which processes are contributing.

**Right-click a CPU core** in Compact and choose **Measure 5 s**. The portable edition requests administrator access for a short-lived, read-only collector. The results window stays at CPU Watch’s normal privilege level. Select a process to see its time on other cores during those same five seconds. Percentages are relative to each physical core, including its SMT siblings. Idle and unknown time are separate. Interrupts can affect the figures. A single Windows processor group and a known core layout are required.

**Right-click a process → Suggest another core** to set a Windows scheduler preference for its busiest thread on the selected core. Targets in the same package and core class are ordered by measured load. The scheduler can still use all available cores. This is for accessible background workers without windows or custom CPU restrictions. Undo via the same menu or **Undo all** in Core optimization. CPU Watch restores its manual hints on normal exit.

**Restart…** in Anomalies checks that the selected process is still the same instance. Review the target and confirm before it takes action. For a supported service, the prompt identifies the service being restarted.

![Compact monitor with optional automatic core optimization, sample data](media/en/compact.png)

Table columns fit the window automatically. Freeze analysis distributes the available width across its three charts and gives extra vertical space to the event table.

Use the flag next to **CPU WATCH** to select English, Spanish or Russian. CPU Watch remembers the choice and restarts. CPU, GPU, RAM, VRAM, Threads and Handles keep the same labels.

Use Ctrl+1 through Ctrl+4 to open **Monitoring**, **Anomalies**, **Hardware** and **Settings**. Ctrl+Tab and Ctrl+Shift+Tab move between tabs. Esc goes back.

Double-click an individual process in either monitoring view to see its Handles chart and controls. In Anomalies, select an event to open **Report and AI** or select a hang to review the preceding two minutes. Use **← Back** to return to the same event.

**Snapshot** lists processes in the latest or selected sample. **Statistics** includes runs observed in the time range above the table. **Starts** lists start and exit events in that range. CPU + GPU includes idle processes. CPU > 0 or GPU > 0 shows runs with activity in the sample or at least once within the selected range.

**Status** compares PID, creation time and name with the latest sample. Running means present in that sample. Archived means seen only in history or observed exiting. A group showing 2/5 has two running instances out of five. A dash means unknown. The **!** column shows current warnings. Click the header to sort by priority.

Expand a name to see individual PIDs. For a snapshot, CPU and memory are summed across matching processes. GPU shows the highest measured value among those processes. For a period, averages are weighted by sample count and peaks belong to individual runs. Only an individual run has controls. **Parent** shows the creating process in the snapshot table. In Compact mode, hover over a name for this information. If Windows only supplied a parent PID, only that number appears. Earlier samples without this data remain readable.

Click an alert while CPU Watch is running to open the recorded process and metric. For a crash, Diagnostics searches by name and selects the event. Back restores your previous search.

## What triggers an alert?

| Signal | What to check |
| --- | --- |
| A process keeps using at least 0.85 of one logical CPU for 60 minutes | A stuck worker can hide behind a small total CPU percentage. On a 24-thread PC, one busy thread accounts for just over 4%. |
| An app or service fails repeatedly within five minutes | Look at the event IDs, faulting modules and the timing of restarts. |
| Memory, video memory or handle counts keep climbing | Follow the same process instance over time. Check whether usage drops when its work finishes. |

These are diagnostic clues. A render, a game or a build can also trigger them. CPU Watch does not detect malware. Stopping a process or restarting a service requires your explicit confirmation.

## Investigate handle growth

Right-click a process and select **Handles and controls…**, or open **Handles…** under its growth chart in Diagnostics. Check whether the count returns to its previous range or the lower values keep climbing. A gap over 25 seconds starts a new segment. The daily estimate requires at least 15 minutes of consistent growth and assumes the rate continues.

After restarting an app, wait for a sample, refresh and select the new run. The 24-hour view separates runs by PID and creation time. The comparison matches non-overlapping runs by name, which cannot guarantee identical files.

Save your work before confirming **Stop** or **Restart**. Desktop apps receive a close request and reopen without arguments. Some service actions in the portable version request administrator rights. Controlling the parent Razer service may leave its child running. Startup settings do not change.

**Force quit** is available for windowed apps and the RzDLLService background process in your session when Windows allows termination without elevation. Verify the name, path and PID in the warning. After confirmation, CPU Watch rechecks the creation time and path and ends only that instance. Unsaved work may be lost and some Razer device features may temporarily stop working.

In Diagnostics, right-click a group on the left for its latest event or a specific event on the right. Copy the name, PID, path or event, locate the file, open properties, view a graph or report, or adjust alerts. **Handles and controls** requires an exact process creation time. Nearby events can belong to other processes.

## Notifications (Ctrl+4)

Choose Off, In app only or In app + Windows separately for each category. Starts and hangs have in-app indicators only. Windows defaults to Critical only. Choose By category to restore ordinary pop-ups or Off to silence all pop-ups while keeping history.

CPU Watch also totals CPU and disk writes across a parent and its same-name descendants. It verifies PID and creation time along each link. Unrelated instances stay separate. Foreground activity in the group, a new root or a sampling gap over 25 seconds resets group tracking. Games and muted apps skip group checks. Sustained distributed load of at least 0.85 cores triggers an in-app alert after an hour by default.

When background RazerAppEngine processes use at least 0.85 cores and show at least 1 MiB/s Write for a minute, CPU Watch checks for rapid BlackWidow V4 Pro wrist rest toggles in recent Synapse logs. Diagnostics can suggest a detachable wrist rest test. This requires both CPU and disk write checks, respects the app threshold multiplier and never restarts Synapse.

Critical notices at defaults require two hours of sustained background CPU (at least 90% of one logical core in every ten-minute block, each sample capped at one core), an established trend of at least 8,000 additional Handles, or sustained background disk writes. Disk writes require at least 1 MiB/s or 50 write operations per second for 90% of each ten-minute block, using minute deltas. Only per-process disk counters qualify. Missing counters suppress alerts. The regular Write chart also includes network and device I/O. Gaps above 25 seconds break continuity. Critical alerts are limited to one per app name and reason per 24 hours of the current monitoring session. Restart settings are independent.

Default triggers are 60 minutes at 0.85 cores or more, a five-minute increase of 2,000 handles or 2 GiB of private RAM or VRAM, and 50 starts in five minutes. The repeated failure threshold stays at three in five minutes.

Auto · Games and 3D is on by default. During full-screen use or after two consecutive samples of at least 20% GPU 3D or Compute activity in the foreground process, resource alerts stay in the app. Detection uses the active window and the current sampling interval. It can miss background render workers or classify a non-game full-screen window as active. Resource pop-ups resume after switching out. Crash settings stay in effect.

**Low RAM exception.** A background process must grow by at least 2 GiB of private commit within ten minutes at default sensitivity. For at least a minute, it must hold at least a quarter of physical RAM in private commit (minimum 2 GiB) while available RAM stays at or below 10% of total RAM (capped at 2 GiB). These checks reuse existing samples. The Private RAM graph shows resident pages. Commit can also include paged-out memory. The alert only warns you.

### Per-process rules

**Auto-restart at idle** defaults to on. The per-process check mark appears only when CPU Watch verifies the supported Razer service and restart access. The global switch is in Settings. CPU Watch requires two hours of sustained growth in one process lifetime (at least +8,000 handles at the default sensitivity) and ten minutes of idle time. It can attempt one normal restart per 24 hours for the verified Razer service if the current token has the required access. The log records the result and whether a new child process appears. For other processes or insufficient access, the log recommends reviewing a restart.

Right-click a process or a group in Diagnostics and choose **Alerts**. The ×2 and ×4 options extend the sustained CPU window from the default 60 to 120 or 240 minutes and raise the crash threshold from 3 to 6 or 12 in five minutes. They also scale thresholds for memory and handle growth and the priority of frequent starts. **Muted** stops alerts and moves the group to the bottom. Measurements and recorded events remain available.

Rules match all processes with the same name across restarts, regardless of PID or folder. Services have separate rules. Choose **Alert rules** in the tray and select **Default threshold** to remove a rule.

Select **Alerts → Game** manually for a game. CPU Watch checks the foreground PID at the normal sampling interval during load, without reading window titles. Foreground play stays in history. Sustained CPU alerts require the configured duration in the background. Resource alerts stay in the app during foreground play. RAM, VRAM and handle growth must persist across two separate five-minute windows in the same run. A confirmed rise of at least 2 GiB or 2,000 handles can alert on the first window. Crash thresholds are unchanged. Diagnostics can still show shorter trends.

Starting with 2.3.4, VRAM and shared GPU totals come from adapter counters. Older totals summed process counters and may double-count shared allocations. A process value exceeding the corresponding system total is shown as unavailable.

In Compact, a blue, yellow or red **!** indicates low, medium or high priority over the last five minutes of monitoring. Hover for the reason or click the header to sort. Crashes, hangs and frequent starts apply to an app name. Resource growth and CPU load apply to a specific process instance.

In Diagnostics, bars beside each name show priority for the selected period. Buttons next to the heading copy the full name and open Windows file properties when the file can be identified. Click **ⓘ** to search Google in your default browser for the process or service named in the heading. The query excludes the file path, PID and event details.

## Investigate a process

Right-click a process in either view or press Shift+F10. Copy its name, PID or executable path, reveal the file in Explorer, or open its graph. Windows must confirm that the PID still belongs to the same running process. Protected, exited and event-only entries may have no path.

Choose **Review with AI** to preview the selected sample or period summary. The process name and PID are hidden by default. Paths are never included. **Ask Ollama** sends the preview to your configured local service on request. **Copy for AI** prepares a prompt for manual pasting into an assistant of your choice.

## Go back to the moment it happened

Click a peak to see the processes observed at that time. Double-click a process in either view to open **Handles and controls** for that instance. Enter or the context menu opens its graph. Use **Yesterday** to investigate an earlier slowdown. When Windows records an unresponsive app, CPU Watch lists the event under the app name. Select the event and open **Freeze analysis** to review the preceding two minutes of CPU, GPU, I/O, process activity and Windows events. I/O may include network traffic. “Gone” means a process was absent at the next sample. Short freezes can fall between samples.

Use **Back** or Esc to return to the app’s event in Diagnostics. Older manual markers remain in the original text log.

CPU Watch writes timer delays to its own text log for troubleshooting. Windows hang events identify the app that stopped responding when Windows has that information.

![Process history with sample data](media/en/history.png)

- Up to 30 days of local history. Sampling starts when the app runs. Sleep and gaps in collection remain gaps.
- CPU and GPU in the same table, plus RAM, video memory, I/O and handles where available. Separate launches are identified by PID and start time.
- Windows events, error reports and optional timestamped text logs in one view. Review a report before exporting it. Local Ollama integration is optional.
- Periodic sampling can miss short jobs and spikes. Individual GPU counters depend on Windows and the driver. Shared allocations can be counted multiple times.

## Core optimization

Open **Core optimization** in Compact or under **Hardware**. Choose 1 hour, 24 hours or 7 days and select **Refresh now**. Refresh is manual by default. Optional 1, 6 and 24 hour intervals work while CPU Watch runs, including in the tray. Missed runs are combined into one on resume. Manual refresh preserves the schedule. The history window, interval, next run time and Auto preference are stored in `balance.txt`. Reports stay in memory until exit.

Mean CPU includes all instances with the same name. Each core is compared with the average of its P or E group over the selected period. The duration next to the average shows actual sample coverage. Pauses and long intervals after sleep are excluded. Refresh after the first minute of samples to see the averages.

CPU Watch checks the preferred core of an active worker in a small set of known background applications. This does not identify the core on which the thread actually ran. Suggestions stay within each core type. The source must be above its group mean and the target below, with a gap of at least five percentage points across the period. Current samples must show at least 15% source load and an eight-point gap. Parked and reserved cores are excluded. With **Auto** off (the default), scheduled refresh only updates recommendations.

Enable **Auto** beside **Core optimization** to try one eligible thread hint on a scheduled check when no other trial is active. If no schedule exists, enabling Auto sets hourly checks. Existing schedules keep their interval. Turning Auto off restores its active hint and keeps the refresh schedule. Selecting Manual disables Auto. Manual refresh never applies a suggestion by itself.

**Apply all** starts a check for the suggested processes. Double-click a row to apply or undo a hint for a single instance. CPU Watch verifies the PID, creation time, executable name, session, access to cores and foreground state. During three 10-second intervals it looks for an active background worker without windows. It supplies Windows with a preferred core for that thread, preserving affinity and priority. After three more intervals, compare process CPU and average busiest-core load across the two windows. The hint is undone unless the standard deviation of the core averages in the same group decreases, the busier of the two cores drops by at least two points and the average busiest-core load increases by at most one point. Workload changes can affect the result. The comparison cannot establish a speedup.

**Undo all** and the tray action restore prior preferences. Normal exit, sampling interruptions and foreground use also trigger undo. Overload protection triggers after three consecutive readings of at least 85% on the target core, or three consecutive readings of process CPU exceeding its baseline by both 50% and 0.5 percentage points. CPU Watch leaves externally changed preferences alone. If CPU Watch is forcibly terminated, a preference can remain until the affected thread exits. It is not reapplied on restart.

## See which cores and GPU engines are busy

![Core and GPU map with sample processes](media/en/hardware.png)

Open the hardware map in compact mode. Change its averaging window from 1 to 300 seconds to reuse recent samples. The core cells keep their size as you resize the window. Compact mode has a fixed width and remembers the height separately with the map open or closed. Closing the map stops detailed core and GPU polling. Process history continues in the tray.

## Monitoring mode (2.4.5)

Use the button next to the language selector or right-click the tray icon and choose **Monitoring mode**. CPU Watch remembers your choice and keeps recording local history in all three modes.

- **Auto** (default) samples every 2 seconds with the window open and every 10 seconds when minimized or in the tray. After an alert it uses 2 seconds for five minutes. A detected full-screen app or foreground 3D workload takes precedence and keeps the interval at 10 seconds.
- **Eco** samples every 10 seconds, even with the window open.
- **Active** samples every 2 seconds, including in the tray. Use it for a closer look at brief spikes.

## Run it

1. Extract the release ZIP on Windows 10 or 11 x64 with .NET Framework 4.8. Run `CpuWatch.exe`. The portable build is unsigned.
2. Right-click the tray icon to switch between English, Spanish and Russian, manage startup, open the log or exit. Closing the main window keeps monitoring active.
3. Launch with `--tray` to start hidden, `--diagnose` to open diagnostics, or `--en` / `--es` / `--ru` to override the language for a new instance.

The portable version can request administrator approval for three optional tools: short-lived process events, a timed per-process network measurement and access to a restricted Lenovo CPU sensor. The Microsoft Store build omits those elevated features and uses Windows startup settings. The screenshots use sample data.

## Build on Windows

Run `.\build.ps1 -Stage` in PowerShell for a tested portable build named `CpuWatch.next.exe`. The script uses the x64 .NET Framework compiler included with Windows and tests live counters as well as sample data. For the unsigned Store package, install the Windows SDK and run `.\build.ps1 -Store`. Publishing under a different account requires your own package identity.

[Privacy and local data](PRIVACY.md) · Please remove personal information before posting screenshots or reports in public issues.
