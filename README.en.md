# DiskLens Timeline · Windows disk space monitor

**Eight GiB disappeared from C: and came back before you could check. What happened?**

DiskLens records free space on C: from the Windows system tray. Click a dip on the timeline to inspect file changes recorded within two minutes on either side. If DiskLens caught a temporary file growing and disappearing, you can still see its path and observed peak size after deletion.

- **Investigate sudden drops.** DiskLens generates a report when free space changes by 3 GiB in either direction or disk usage grows by 500 MiB within five minutes.
- **Track gradual growth.** Rank folders by net growth, inspect individual files and compare changes in pagefile size, hibernation storage and NTFS reservations.
- **Keep records local.** Run from any writable local drive. DiskLens stores history in the adjacent `data/` folder. It requires no account and does not upload monitoring data.

[中文说明](README.md) · [Report an issue](../../issues/new/choose) · [MIT](LICENSE)

![Chinese dashboard with synthetic data showing a transient 8 GiB dump and 10 GiB of net growth](docs/overview.png)

The example uses synthetic data. At 20:18 a dump reached 8 GiB and disappeared seven minutes later. The left panel accounts for a separate 10 GiB of net growth. Adding transient peaks to net growth would overstate disk use.

## Analysis and manual cleanup in 2.6.0

Choose **空间去哪了？** on the overview and click **最近两次** to compare the last two snapshots. The free-space chart and tab indicator animate briefly on navigation when Windows menu animation is enabled. System files recorded at both endpoints are separated from the root. The view shows up to 500 largest absolute changes plus those system files. The unexplained difference uses all rows. **查看大文件夹** locates top-level Temp folders of at least 10 MiB from the ending snapshot. Folders are for inspection only.

In **哪些能清理？**, click **检查文件**, select individual files and choose **下一步 · 核对**. Close affected apps first. Review paths and keep any dumps or recovery files still needed. **Typing 清理 and clicking 永久删除 permanently removes the selected files, bypassing the Recycle Bin.** Nothing is preselected. Cancel or close to leave files intact. Monitoring never triggers cleanup.

Only direct files in fixed local user folders on C: qualify. Both creation and modification must be at least 14 days old for Temp .tmp files and process dumps in CrashDumps, 5 days for selected NVIDIA DXCache .nvph files, or 7 days for selected D3DSCache, Steam, default Chrome, Edge and Quark disk cache files and dated LCEDA-Pro debug logs in Documents. Rebuilding shaders may cause temporary stuttering. Checks are capped at 20,000 files per folder and 3,000 candidates overall. Links, protected files and failed rechecks are skipped. Cache files can return. Estimated savings use allocated bytes.

## Changes in 2.4.0

File notification loss now records its cause, count and time in `data/watch_health.tsv`. Queue overflow, watcher buffer errors, directory enumeration limits and access failures are summarized and request a rescan. Extra scans remain limited to one per 30 minutes. Routine scan frequency is unchanged.

Choose **近 48 小时** for a two-day view. Each sampling interval keeps both extremes and the last reading. **短时事件汇总** groups related transient files and estimates overlapping peaks. Double-click an event for individual paths.

**快照软件净变化** shows signed changes by application category. **快照增长排行** ranks direct folder growth between the displayed snapshots. Both use existing local data. Moved directories get a bounded metadata check of up to 4,096 entries per batch. Small deltas accumulate by folder. Paging and hibernation changes use system samples at interval boundaries. **系统变化** now records paged and nonpaged kernel pools. These measurements alone cannot identify a faulty driver.

## Build and run

Version 2.6.0 is a source preview with a **Chinese user interface**. Use a writable local folder on 64-bit Windows with the .NET Framework 4.x x64 C# compiler. Python is optional.

> An earlier test executable triggered a 360 heuristic detection. Its cause remains unresolved. This repository distributes source only. Review it before building. If a security product flags a build, stop and keep the detection details. Leave protection enabled.

Run from PowerShell in the project directory.

```powershell
.\test.ps1
.\build.ps1
.\DiskLens.exe
```

- **文件和设置 → 开机启动** enables startup at sign-in for the current user. To move the app, select **退出监控** in the tray and click **确认退出**, move the executable and its sibling `data\` folder together, then launch once from the new location. The monitored drive remains C:.
- **继续监控** is the default in the exit dialog. Pressing Enter with the default selected, pressing Esc or closing the dialog keeps monitoring active.
- **最近增长** ranks direct file growth by folder. **短时事件** lists observed peaks of at least 100 MiB followed by a decrease within ten minutes. **系统变化** shows system storage and memory metrics.
- Capacity checks and file notification batches run roughly every two seconds. Directory scans run on first use, during daily calibration, on request and after some poorly explained changes. Notification-loss reasons are recorded locally, and extra scans are rate-limited to one per 30 minutes.
- The optional Python tool uses 64-bit Python with Tk, psutil and Windows performance APIs. Run `python -m pip install -r requirements.txt`, then `python -B test_memory.py` and `python memory_watch.pyw`. It compares process and kernel pool trends, Windows Error Reporting events and game sessions. It inspects Java arguments for game markers without logging the arguments.

## Limits and privacy

DiskLens cannot recover unobserved file history. Sampling gaps, unavailable paths, event loss, hard links and compression can leave a difference between volume usage and file sizes. Path labels and memory counters cannot prove which process wrote a file or identify a faulty driver.

No telemetry or automatic cleanup of user files. Local records may include full paths, process names, IDs and report identifiers. Never post raw history, exports or unredacted screenshots. See [contribution notes](CONTRIBUTING.md).
