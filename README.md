# Windows A 股跑马灯

在 Windows 屏幕顶部滚动显示 A 股行情和当日分时曲线。托盘菜单可隐藏窗口、管理证券或退出。自定义证券在本地配置保存。

## 离线演示

Windows x64 需要 .NET Framework 4.8。从仓库目录打开 PowerShell，执行：

```powershell
.\build.ps1 -Check
.\build\stock-ticker.exe --demo
```

检查流程使用虚构报价、持仓和一笔买入记录。预期校验通过，未计新增交易的年度模拟盈亏为 250.00 元，计入交易后为 256.00 元。演示模式也会显示这些虚构证券的分时走势。

## 实时行情

执行 `.\build\stock-ticker.exe`，默认查看上证指数和深证成指。可在 `build/ticker-config.json` 修改证券列表。实时模式读取腾讯财经网页行情，刷新失败时会显示行情已过期。

年度估算需要本地的 `ticker-performance.json`、`ticker-auto-basis.json` 和可选的 `ticker-trades.json`。这些文件的样例在 `examples/demo`，默认实时配置只显示行情。实际年收益请以券商账户为准。

用托盘菜单退出，也可以执行 `.\build\stock-ticker.exe --stop`。
