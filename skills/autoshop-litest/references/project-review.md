# 工程检查

使用 Python 3.9+ 标准库。从技能目录运行，PowerShell 示例中的变量换成实际绝对路径。只做磁盘读取，不要求启动或关闭 AutoShop。打开中的工程可能还有未保存内容。

```powershell
python -B -X utf8 scripts/review.py audit "$project" --globals "$csv"
python -B -X utf8 scripts/review.py inspect "$project\FB_Main.FB"
python -B -X utf8 scripts/review.py extract "$project\FB_Main.FB" "$newFolder"
python -B -X utf8 scripts/review.py diff "$beforeDir" "$afterDir"
python -B -X utf8 scripts/review.py tables "$intendedCsv" "$exportedCsv"
```

- `audit` 接受目录、单个 .FB 或已有 .hcp 路径。传 .hcp 只定位父目录。按顶层文件扫描，避免把备份、模拟器和上传副本混入。没有验证 .hcp 节点登记、执行顺序或整个工程的覆盖率。查看 `other_program_files` 与 `skipped_fb`。遇到无 .FB 的目录，切换到匹配的项目工具。
- `--globals` 可以重复。只检查 `::名称` 引用的根符号，忽略常见字符串和注释，给出一基行号。未提供表时只列引用。缺失表示在指定表中未找到，可能还有别的表。不能据此判断成员路径、下标、类型、未加前缀的全局名或 LD 调用正确。嵌套注释等复杂语法请对照源码。
- `inspect` 显示源码、变量、类别、类型代码、标志和哈希。类型代码 256 的实例是声明线索。磁盘 FB 的类别 3 依据同名变量清单中两个 INOUT 结构数组记录识别。该证据只用于磁盘读取。支持已观察的 217 字节头、标志 256、ASCII 标识符、UTF-8 注释和源码。未解析保存的行元数据，不回写工程文件。
- `extract` 在新目录写 UTF-8 .st 和 .variables.csv，后者是接口清单，不能作为全局变量表导入。核对源码可对 .st 使用 `Get-FileHash -Algorithm SHA256` 并比对 `source_sha256`。
- `diff` 按同名文件比较。看 `body_changed`、变量增删、顺序和逐字段变化，分开报告接口、局部量与仅文件字节不同。文件更名表现为增删。无法读取的块不参与比较。
- `tables` 仅支持[原生全局表](global-variable-tables.md)的 GB18030 逗号版与 UTF-16LE BOM 制表版。检查表头、尾空列、重复名称、序号、父子关系、保持和网络属性。按变量路径比较各列与行序，`equal_rows` 忽略编码和空行，保留数字的文本差异。相同起始地址只作提示，不推算寄存器宽度。EasyMonitor、结构体成员表、VarNameAndAddr.csv、监视值文件不能混用。
- 退出码 0 表示完成，仍需看差异。1 表示输入或处理失败。2 表示有跳过的 FB、显式引用缺失或表间重名，读取 JSON 后再判断。所有输出均为离线证据。

比较接口时，只有内部标志不同的记录计入 `flags_only_count`。用 `diff "$beforeDir" "$afterDir" --verbose` 查看这些记录。不推断未知标志的业务含义。

## MCP

1. 本机使用 `inovance-autoshop`，整工程优先走 [原生工程流程](native-project.md)。按 `autoshop_doctor`、`autoshop_list_models` 的实际返回判断机型和编译能力。没有任务需要时只做文件解析。
2. 旧的 H3U 专用 `autoshop` 0.4.0 已移除，不要因会话缓存还列出同名工具就默认它可用。当前自动生成流程面向 H530。H3U 另核对工具与实测边界。
3. 对 .hcpp 单文件包，只使用明确支持该机型和格式的工具，或使用已展开的对应工程。不要改扩展名。若需生成完整工程，先核对机型、依赖与节点登记。只放置独立文件不能证明登记成功。
4. 本地工程修改优先在新副本中完成，避免向编辑器打开的原工程写盘。做同义转换时核对回读和可用的编译产物一致性。功能变更时检查差异是否符合目标。
5. 编译验收记录具体工程与机型、编译方式、本次完成信息、错误数和警告。原生后端检查其成功字段和新生成的非空产物。GUI 方式核对本次 F7 日志，排除旧结果。只有旧日志、缓存、退出码或按键成功时保留为未证实。
