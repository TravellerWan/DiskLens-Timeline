# 参与 DiskLens

欢迎用中文或英文反馈。描述一个具体的容量变化、怎样触发、预计看见什么，以及实际记录了什么。请注明 Windows 版本、DiskLens 版本、是否启用每日扫描和附加诊断。

请用模拟路径替换真实路径，移除用户名、进程标识、报告编号、启动参数和私人文件名。不要上传 `data/`、原始日志、转储、二进制文件或未打码截图。涉及安全问题时，请勿在公开问题中披露敏感细节。

## 本地验证

在 64 位 Windows 上运行以下命令。测试会创建临时文件，读取本机系统计数器和可用的 NTFS 事件，不执行全盘基准扫描。构建时加 `-Stage` 只生成 `build/DiskLens.exe`，避免替换当前目录里的应用。

```powershell
.\test.ps1
.\build.ps1 -Stage
python -m pip install -r requirements.txt
python -B -m unittest -v test_memory
```

改动归因逻辑时，请在 `checks.cs` 或 `test_memory.py` 添加能复现边界情况的小型用例。提交前检查 `git diff --cached`，确保没有个人数据。

Reports in English are welcome. Include your Windows and app versions, reproduction steps and expected versus observed changes. Use synthetic paths and redact all identifiers. Never upload raw logs, memory dumps, binaries or private screenshots. Run the checks above before opening a pull request.
