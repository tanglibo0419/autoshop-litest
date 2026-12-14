# AutoShop LiteST

在 Windows 上用中文描述汇川 **Easy521 / H5U** 控制需求，让 Codex 生成原生 AutoShop 工程、调用本机编译器、定位报错并从工程包独立回读。可交付 `.hcpp`、可重建的 JSON 规格、校验结果和可选的 HMI 标签表。

[安装与迁移](docs/INSTALL.md) · [使用与纠错](docs/WORKFLOW.md) · [测试与已知限制](docs/VALIDATION.md) · [来源与版本](docs/SOURCES.md)

> 离线工程工具。没有连接 PLC、下载程序或执行设备动作。验证通过表示通过了文档列出的编译和回读检查。现场工艺、动作时序、联锁及硬件配置仍需工程审核。

## 从一个可复现的例子开始

完成[安装](docs/INSTALL.md)后，在 Codex 中输入下面的需求。

> 用 autoshop-litest 给 Easy521 新建离线工程。A、B 是无地址 INT 全局变量，初值为 12、0。MAIN 周期调用 SBR_Add，把 A 加 5 赋给 B。生成 .hcpp，编译并修正错误，核对变量、调用和源码，给我工程和报告。

也可以从仓库根目录运行以下 PowerShell 命令，体验一次自动修复。示例在第 2 行故意漏写分号。

```powershell
$flow = ".\skills\autoshop-litest\scripts\project_flow.py"
python -B -X utf8 $flow doctor Easy521
python -B -X utf8 $flow build .\examples\easy521\error-spec.json .\runs\EasyCalc-01 --name EasyCalc
```

首次编译定位到 `SBR_Calc` 第 2 行，第二次编译通过后，脚本把工程包复制到空目录，用新进程独立解包并核对。成功时只从 `runs\EasyCalc-01\delivery\` 取文件。重复运行请更换输出目录。

## 工作流程

```mermaid
flowchart TD
  A[中文需求与接口约束] --> B[生成 JSON 规格]
  B --> C[检查模型与本机编译环境]
  C --> D[在新目录建工程并原生编译]
  D -->|有错误| E{有明确修复依据且未超限}
  E -->|是| F[保存诊断和修正记录]
  F --> D
  E -->|否| G[停止交付并报告原因]
  D -->|零错误| H{解包与回读符合规格}
  H -->|否| G
  H -->|是| I[交付工程、规格和校验结果]
```

## 四个实测工程

| 示例 | 内容 | 工程与证据 |
|---|---|---|
| [Easy521 算术](examples/easy521/) | 自动补齐缺失的分号 | [EasyCalc.hcpp](examples/easy521/EasyCalc.hcpp) · [两轮记录](examples/easy521/report.json) |
| [Easy521 变量修正](examples/easy521-revised/) | 根据声明和需求定点修复变量名 | [EasySymbol.hcpp](examples/easy521-revised/EasySymbol.hcpp) · [修正依据](examples/easy521-revised/patch.json) |
| [Easy521 与 HMI](examples/easy521-hmi/) | 外部 ST 文件、中文分号、D100 和 D101 | [EasyHMI.hcpp](examples/easy521-hmi/EasyHMI.hcpp) · [标签 CSV](examples/easy521-hmi/HMI.csv) |
| [H5U 限幅](examples/h5u/) | MAIN、SBR、FB、FC、实例与全局量 | [H5USample.hcpp](examples/h5u/H5USample.hcpp) · [校验结果](examples/h5u/verification.json) |

这些是独立的离线小工程，均通过本机 AutoShop 4.12.0.3 原生编译与工程包回读。重建时哈希可能变化，应结合规格及本次结果判断。

## 工程结构

| 目录 | 用途 |
|---|---|
| [skills/autoshop-litest](skills/autoshop-litest/SKILL.md) | Codex 技能入口、Python 流程、Node.js 和 PowerShell 工具、样本及手册索引 |
| [mcp](mcp/) | 配套 .NET 8 服务端和 x86 工作进程源码、原始测试及上游示例规格 |
| [examples](examples/) | 本地验收过的可复现样例、错误输入、工程和结果 |
| [docs](docs/) | 安装、流程、测试范围和上游改动说明 |

## 其他能力

- [磁盘 FB 提取及差异分析](skills/autoshop-litest/references/project-review.md) 和 [全局变量表核对](skills/autoshop-litest/references/global-variable-tables.md)
- [单块 FE 导出文件](skills/autoshop-litest/references/fe-archives.md) 和 [FB、FC 原生剪贴板](skills/autoshop-litest/references/clipboard-workflow.md)
- [H5U 与 Easy 指令索引](skills/autoshop-litest/references/instruction-guide.md) 和 [完整工程编译流程](skills/autoshop-litest/references/native-project.md)

## 使用边界

自动流程面向 H530 系列，实测机型为 Easy521 和 H5U。旧工程先复制并采用增量修改。上游 H3U 删除变量曾导致进程退出，H5U 多轴示例曾出现掉电保持读回不一致，详见[测试记录](docs/VALIDATION.md)。

MCP 基于 [jkdodin2003/inovance-autoshop-mcp](https://github.com/jkdodin2003/inovance-autoshop-mcp)，保留其 [MIT 许可](mcp/LICENSE)。本仓库是个人私有项目，厂商安装文件需在本机提供。公开发布前应单独复核随附资料及授权范围。
