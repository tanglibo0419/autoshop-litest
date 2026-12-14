# H530 FB / FC 剪贴板

需要 Node.js 18+。在技能目录下运行，使用新的输出路径。Windows PowerShell 脚本带 `-NoClipboard` 只生成文件，省略该选项会替换系统剪贴板。只需文件时也可直接用 Node 的 `build-block`。先确认用户要的是整块粘贴，再写剪贴板。

## 按规格新建

- FB 使用 `H530 FB ST Clip Format`。仅支持局部 BOOL、INT、DINT，类别可省略或为 VAR。初值是字符串，缺省为空，BOOL 用 TRUE、FALSE、1 或 0，整型用对应有符号范围内的十进制数。详见 [FB 格式与编译反馈](findings.md)。
- FC 使用 `H530 FC ST Clip Format`。仅支持 INT 和 IN、OUT、VAR，不带初值或注释。详见 [FC 编译反馈](fc-findings.md) 与手册第 55–56 页。
- JSON 用 UTF-8，名称和正文用 ASCII。保持 LF 换行和可读缩进，条件分支和 END_IF 各占一行。规格中的未支持字段会报错。以下为离线格式示例。

```json
{"name":"FB_Count","variables":[{"name":"Count","type":"DINT","initialValue":"0"}],"body":"Count := 0;"}
```

```json
{"name":"FC_MaxInt","variables":[{"name":"A","type":"INT","category":"IN"},{"name":"B","type":"INT","category":"IN"},{"name":"Result","type":"INT","category":"OUT"}],"body":"IF A >= B THEN\n  Result := A;\nELSE\n  Result := B;\nEND_IF;"}
```

```powershell
.\scripts\generate.ps1 -SpecPath "$fbJson" -OutputPath "$fbBin" -NoClipboard
.\scripts\generate-fc.ps1 -SpecPath "$fcJson" -OutputPath "$fcBin" -NoClipboard
node scripts/clipboard.js inspect "$fbBin"
node scripts/fc-clipboard.js inspect "$fcBin"
```

## 保留原接口改正文

从 AutoShop 复制整个节点后，用 `capture.ps1` 读取剪贴板。可加 `-WaitSeconds 30` 等待复制。FB 比较用 `node scripts/clipboard.js compare "$left" "$right"`。

```powershell
.\scripts\capture.ps1 -Kind FB -OutputPath "$capturedFB"
node scripts/clipboard.js inspect "$capturedFB"
node scripts/clipboard.js build "$capturedFB" "$asciiST" "$fbBin"

.\scripts\capture.ps1 -Kind FC -OutputPath "$capturedFC"
node scripts/fc-clipboard.js inspect "$capturedFC"
node scripts/fc-clipboard.js build "$capturedFC" "$asciiST" "$fcBin"
```

核对变量名、类别、类型与数组长度。FB 的 IN/OUT、REAL、REAL[10] 有匹配模板的粘贴编译反馈，见 [FB_MultiSegComp 样本](../assets/fb-multisegcomp-inout-real.bin)。不从零构造这些接口。模板不匹配时另选样本或先在 AutoShop 修正并重新复制。FC 的 build 最后可追加等长 ASCII 新名称。正文替换不会更新变量表。

## 校验与交付

```powershell
.\scripts\write-clipboard.ps1 -Kind FB -InputPath "$fbBin" -ValidateOnly
.\scripts\write-clipboard.ps1 -Kind FC -InputPath "$fcBin" -ValidateOnly
```

按目标选择一条。检查正文与接口，再按需要去掉 `-ValidateOnly` 执行写入和字节回读。写入器只接受经校验的 8192 字节载荷。超限、中文正文或未验证的接口可单独交付源码和变量清单，避免截断或替换类型。整块粘贴到对应节点，纯文本只进源码编辑器。使用离线测试副本确认粘贴和本次编译。
