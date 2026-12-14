# 验收记录与已知限制

[返回首页](../README.md) · [复现实例](WORKFLOW.md)

## 2026-12-14 本机验证

Windows、AutoShop 4.12.0.3、.NET 8 SDK 8.0.428、Python 3.12、Node.js 22。通过 stdio 枚举 22 个 MCP 工具。Easy521 对应 H6UA8，H5U 对应 H5U。

| 工况 | 本机结果 | 证据 |
|---|---|---|
| Easy521 缺分号 | 首次在 SBR_Calc 第 2 行报错，修正后 28 步，0 错误、0 警告 | [报告](../examples/easy521/report.json) |
| Easy521 外部 ST 与 HMI | 修正全角分号，28 步，0 错误、0 警告，导出 D100 和 D101 | [报告](../examples/easy521-hmi/report.json) |
| Easy521 变量拼写错误 | 首轮拦截，定点修订后 28 步，0 错误、0 警告 | [原始诊断](../examples/easy521-revised/diagnosis.json) · [修订结果](../examples/easy521-revised/report.json) |
| H5U 限幅工程 | MAIN、SBR、FB、FC 共 4 个块，3 个全局变量及 1 个实例，28 步，0 错误、0 警告 | [校验结果](../examples/h5u/verification.json) |

上传前从仓库副本重新构建 MCP，在临时 Codex 配置中注册该副本，运行 Easy521 缺分号用例，完成编译、修正、独立回读和交付。四份示例工程的 SHA-256 可分别与相应 verification.json 对照。

## 离线回归

从仓库根目录执行，使用自带样本和临时文件，不启动 AutoShop。

```powershell
python -B -X utf8 .\skills\autoshop-litest\scripts\selftest.py
python -B -X utf8 .\skills\autoshop-litest\scripts\test_project_flow.py
```

本次为 12 项文件与剪贴板测试、11 项工程流程测试，全部通过。覆盖模板回读、错误类型、数值范围、CSV、源码引用、修复边界、状态误报、重试次数和保持属性等。

## 原生测试为何单列

上游 .NET 测试可用 `dotnet test .\mcp\InovanceAutoshopMcp.sln -c Release` 运行。部分测试在 doctor 启动失败时会提前返回，不能仅凭测试总数判断本机是否执行了编译。此前把这类提前返回临时改为失败断言后，15 项中通过 14 项，H3U 删除变量时工作进程退出。仓库保留上游测试源码。

- 上游 H5U 多轴示例曾编译为 222 步、零错误，但 `hmi_diCycleCount` 要求保持，读回为 false。集成流程拒绝交付。尚未确认是地址规则、写入还是回读引起。
- 编译和导出 HMI 同时进行时，原版可能出现内层编译失败、外层仍成功。仓库内已修正，曾用故意写错的 ST 验证顶层也会失败。
- 多个简单算例的 .prg 哈希可能相同，ST 编译对象及工程包却不同。流程还记录 ST 对象哈希，并检查重新解包后的源码与接口。
- 部分 LD 会被重排，需复核读取出的 IL。没有在生产设备上测试，无现场下载、仿真、HMI 导入或功能安全结论。

## 复核工程包

```powershell
Get-ChildItem .\examples\*\*.hcpp | ForEach-Object {
    $record = Get-Content (Join-Path $_.DirectoryName "verification.json") -Raw -Encoding UTF8 | ConvertFrom-Json
    if ((Get-FileHash $_.FullName -Algorithm SHA256).Hash -ne $record.sha256) {
        throw "工程包校验失败 $($_.Name)"
    }
    Write-Output "通过 $($_.Name)"
}
```
