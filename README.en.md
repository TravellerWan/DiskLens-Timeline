# DiskLens Timeline · Windows disk space monitor

**Eight GiB disappeared from C: and came back before you could check. What happened?**

DiskLens records free space on C: from the Windows system tray. Click a dip on the timeline to inspect file changes recorded within two minutes on either side. If DiskLens caught a temporary file growing and disappearing, you can still see its path and observed peak size after deletion.

- **Investigate sudden drops.** DiskLens generates a report when free space changes by 3 GiB in either direction or disk usage grows by 500 MiB within five minutes.
- **Track gradual growth.** Rank folders by net growth, inspect individual files and compare changes in pagefile size, hibernation storage and NTFS reservations.
- **Keep records local.** Run from any writable local drive. DiskLens stores history in the adjacent `data/` folder. It requires no account and does not upload monitoring data.

[中文说明](README.md) · [Report an issue](../../issues/new/choose) · [MIT](LICENSE)

![Chinese dashboard with synthetic data showing a transient 8 GiB dump and 10 GiB of net growth](docs/overview.png)

The example uses synthetic data. At 20:18 a dump reached 8 GiB and disappeared seven minutes later. The left panel accounts for a separate 10 GiB of net growth. Adding transient peaks to net growth would overstate disk use.

## Build and run

Version 2.2.1 is a source preview with a **Chinese user interface**. Use a writable local folder on 64-bit Windows with the .NET Framework 4.x x64 C# compiler. Python is optional.

> An earlier test executable triggered a 360 heuristic detection. Its cause remains unresolved. This repository distributes source only. Review it before building. If a security product flags a build, stop and keep the detection details. Leave protection enabled.

Run from PowerShell in the project directory.

```powershell
.\test.ps1
.\build.ps1
.\DiskLens.exe
```

- **目录明细 → 开机启动** enables startup at sign-in for the current user. To move the app, select **退出监控** in the tray and click **确认退出**, move the executable and its sibling `data\` folder together, then launch once from the new location. The monitored drive remains C:.
- **继续监控** is the default in the exit dialog. Pressing Enter with the default selected, pressing Esc or closing the dialog keeps monitoring active.
- **最近增长** ranks direct file growth by folder. **短时大文件** lists observed peaks of at least 100 MiB followed by a decrease within ten minutes. **系统变化** shows system storage and memory metrics.
- Capacity checks and file notification batches run roughly every two seconds. Directory scans run on first use, during daily calibration, on request and after some poorly explained changes.
- The optional Python tool uses 64-bit Python with Tk, psutil and Windows performance APIs. Run `python -m pip install -r requirements.txt`, then `python -B test_memory.py` and `python memory_watch.pyw`. It compares process and kernel pool trends, Windows Error Reporting events and game sessions. It inspects Java arguments for game markers without logging the arguments.

## Limits and privacy

DiskLens cannot recover unobserved file history. Sampling gaps, unavailable paths, event loss, hard links and compression can leave a difference between volume usage and file sizes. Path labels and memory counters cannot prove which process wrote a file or identify a faulty driver.

No telemetry or automatic cleanup of user files. Local records may include full paths, process names, IDs and report identifiers. Never post raw history, exports or unredacted screenshots. See [contribution notes](CONTRIBUTING.md).
