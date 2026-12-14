# 使用与纠错

[返回首页](../README.md) · [详细字段与处理边界](../skills/autoshop-litest/references/native-project.md)

## 用中文描述工程

说明 PLC 型号、变量或 I/O、操作条件、初始化、掉电保持、故障及复位、希望得到的工程文件。使用已有项目时指明源文件和需要保留的部分。

> 给 H5U 写一个离线限幅例程。整数采样值默认为 125，上限为 100。FB 输出超限状态，FC 输出限幅值。MAIN 调用 ST 子程序，不绑定物理输出。生成工程并回读变量、接口和程序。

可对照 [H5U 规格](../examples/h5u/spec.json) 和 [实测报告](../examples/h5u/report.json)。新建流程由 Codex 编写规格，脚本执行原生编译和有明确条件的修正。脚本本身不调用外部大模型。

## 在命令行复现

完成[安装](INSTALL.md)后，从仓库根目录运行。每次运行使用不同的输出路径。

```powershell
$flow = ".\skills\autoshop-litest\scripts\project_flow.py"
python -B -X utf8 $flow build .\examples\h5u\spec.json .\runs\h5u-01 --name H5USample
python -B -X utf8 $flow build .\examples\easy521-hmi\error-spec.json .\runs\hmi-01 --name EasyHMI
```

第二个例子会读取同目录的 [sample.st](../examples/easy521-hmi/sample.st)，按诊断修正中文分号，导出两个 HMI 标签。原始文件保持不变。

### 需要结合业务判断的错误

```powershell
python -B -X utf8 $flow build .\examples\easy521-revised\error-spec.json .\runs\symbol-01 --name EasySymbol
if ($LASTEXITCODE -ne 2) { throw "本例应出现变量名编译错误" }
Get-Content -Raw -Encoding UTF8 .\runs\symbol-01\report.json
python -B -X utf8 $flow revise .\runs\symbol-01 .\examples\easy521-revised\patch.json .\runs\symbol-02
```

算例要求将输入乘二。错误写法 `g_InpuzValue` 有两个近似候选，只有 `g_InputValue` 符合输入角色。Codex 按声明和需求给出[带理由的精确补丁](../examples/easy521-revised/patch.json)。revise 检查上一轮状态、规格摘要、报错块和原文唯一匹配，修改后从新目录重编。

默认最多自动修正两处可确认的语句结尾，`--max-fixes 0` 仅编译，最高可设 3。同一问题的 revise 链累计最多 4 轮编译。未知符号、类型冲突、设备映射和保持属性需要额外依据，不能靠删除功能或放宽校验通过。

## 读懂结果

| 退出码 | 状态 | 处理 |
|---|---|---|
| 0 | verified | 核对 delivery/verification.json 的警告与 review 后使用工程包 |
| 1 | blocked | 检查运行环境、路径、机型及输入规格，输出目录冲突时换新路径 |
| 2 | compile_failed | 查看 report.json、next-spec.json 和最后一轮 build_project.json |
| 3 | readback_failed | 对照规格与 readback/inspect_project.json，定位读回不一致的字段 |

每轮请求和诊断位于 attempt-01、attempt-02 等目录。失败轮也可能存在 .hcpp 或 .prg，只交付 **delivery** 内的文件。编译成功并不能证明设备动作、联锁和时序正确。

## 已有工程

不要将已有工程交给新建命令覆盖。复制工程后使用 inspect_project 和 read_pou 确认源内容，在副本内更新指定程序并调用 compile_project。对照 [MCP 增量处理说明](../skills/autoshop-litest/references/native-project.md#已有工程) 进行复核。

仅检查两个版本的磁盘 FB 时可离线运行 `python -B -X utf8 .\skills\autoshop-litest\scripts\review.py diff 旧工程目录 新工程目录`。此检查只覆盖已识别的顶层 FB。
