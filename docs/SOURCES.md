# 代码来源、版本与本地改动

[返回首页](../README.md)

## MCP

本仓库的 [mcp](../mcp/) 来自 [jkdodin2003/inovance-autoshop-mcp 固定提交](https://github.com/jkdodin2003/inovance-autoshop-mcp/tree/4d66a09672400d1234964ebcb222e57a8ba64a12)。保留 [原始 MIT 许可](../mcp/LICENSE)、上游 README、测试、技能和四份示例规格。这里的源码已集成[本机修正](patches/local-fixes.patch)，无需再次应用补丁。

| 文件 | 已合入的修改 |
|---|---|
| [AutoshopEngine.cs](../mcp/src/InovanceAutoshop.Worker/AutoshopEngine.cs) | 同时导出 HMI 时让顶层 ok 反映实际编译结果 |
| [HcppContainer.cs](../mcp/src/InovanceAutoshop.Worker/HcppContainer.cs) | 新建时检查已有目标和非空目录，解包冲突时使用独立路径，避免递归删除原目录 |

对已有工程的编辑仍可能写盘。每次处理使用独立副本。多次读取同名 .hcpp 可能留下多个工作目录，后续编辑应明确选择正确的 .hcp。

## Skill 与参考项目

[autoshop-litest](../skills/autoshop-litest/SKILL.md) 是本项目的 Codex 入口，包含原生工程流程、诊断与定点修复、回读校验、FB/FC 剪贴板、FE 模板和全局表检查。另参考了以下项目的流程设计。

- [cnxieyong/autoshop-direct-mcp](https://github.com/cnxieyong/autoshop-direct-mcp) 的离线测试与编译反馈。
- [Winterwind2017/NSA-toolchain](https://github.com/Winterwind2017/NSA-toolchain) 的工具能力核对与验证判据。
- [Ryder109/AutoshopCtrl_MCP](https://github.com/Ryder109/AutoshopCtrl_MCP) 的工程依赖顺序和离线回读。
- [JonathanChan-geek/autoshop-mcp](https://github.com/JonathanChan-geek/autoshop-mcp) 的工程副本、编译证据与覆盖范围检查。

## 私有归档范围

- 仓库保留本机技能随附的 H5U & Easy V4.12 指令手册和 552 节索引，用于个人查阅。手册及厂商商标归各自权利人所有，MCP 的 MIT 许可不覆盖这些资料。仓库转为公开或对外分发前需另行清理和核对授权，并检查提交历史。
- 9 个剪贴板样本保留原始接口、正文和正文后的 32 字节，随后区域清零。原始分析笔记中的哈希和尾部差异描述的是清理前的本机采样。相应的单样本校验脚本已适配。
- examples 中的 4 个工程只用于离线演示。报告保留编译结果、诊断、修正依据及哈希，省略生成机器上的路径。input_sha256 对应原始请求，包含当时的路径，重新生成时可以不同。
- 不收录用户现场工程、账号配置、原始内存尾部、备份 ZIP、厂商安装程序及 DLL、.NET SDK、构建缓存和其他工作区项目。
