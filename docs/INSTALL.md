# 安装与迁移

[返回首页](../README.md) · [使用示例](WORKFLOW.md) · [验收说明](VALIDATION.md)

## 运行环境

| 组件 | 要求和用途 |
|---|---|
| Windows | 建议使用 Windows 10/11 x64，以下命令在 PowerShell 运行 |
| 汇川 AutoShop | 本机安装，验证版本 V4.12.0.3。其他版本先在隔离目录测试 |
| .NET | 构建用 .NET 8 SDK x64。运行需要 .NET 8 x64 和 x86 运行库，工作进程为 32 位 |
| Python | 工程流程需要 3.11+，使用标准库，测试版本 3.12 |
| Node.js | 剪贴板编码、手册搜索和完整离线自测使用 18+ |
| Git、Codex CLI | 克隆私有仓库并注册本地 stdio MCP |

## 获取源码并构建

使用有仓库读取权限的 GitHub 账号。选择长期保留的本地目录，注册后服务将从这个位置启动。

```powershell
git clone https://github.com/tanglibo0419/autoshop-litest.git
Set-Location .\autoshop-litest
$root = (Get-Location).Path
$asDir = "C:\Inovance Control\AutoShop"
if (-not (Test-Path -LiteralPath "$asDir\AutoShop.exe")) { throw "请设置实际 AutoShop 安装目录" }

python --version
node --version
dotnet --list-sdks
dotnet --list-runtimes
& "${env:ProgramFiles(x86)}\dotnet\dotnet.exe" --list-runtimes
dotnet build .\mcp\InovanceAutoshopMcp.sln -c Release
if ($LASTEXITCODE) { throw "MCP 构建失败" }
```

首次构建解决方案需要从 NuGet 还原测试依赖。如果只部署服务，可分别执行以下两条命令。构建后要保留两个项目的目录结构。

```powershell
dotnet build .\mcp\src\InovanceAutoshop.McpServer -c Release
dotnet build .\mcp\src\InovanceAutoshop.Worker -c Release
```

原开发机使用独立 SDK。若系统命令找不到已安装的私有 SDK，可用 `& "$HOME\.codex\mcp\dotnet8\x64\dotnet.exe" build .\mcp\InovanceAutoshopMcp.sln -c Release`。新机器可用标准安装的 dotnet。

## 注册 MCP

先运行 `codex mcp get inovance-autoshop`。如果该服务已经存在且可用，可保留现有配置。仅在首次安装或确认要切换到此副本时运行注册命令。

```powershell
$exe = Join-Path $root "mcp\src\InovanceAutoshop.McpServer\bin\Release\net8.0\inovance-autoshop-mcp.exe"
$worker = Join-Path $root "mcp\src\InovanceAutoshop.Worker\bin\Release\net8.0-windows\InovanceAutoshop.Worker.exe"
if (!(Test-Path $exe) -or !(Test-Path $worker)) { throw "请先构建两个项目" }
codex mcp add inovance-autoshop --env "AUTOSHOP_DIR=$asDir" -- "$exe" serve
codex mcp get inovance-autoshop
```

`project_flow.py` 读取 CODEX_HOME 或用户目录下 .codex 中的 config.toml，查找上述服务名、绝对路径和 serve 参数。无需把本机配置上传到 GitHub。

## 安装技能

只需复制仓库的 [skills/autoshop-litest](../skills/autoshop-litest/SKILL.md)。下列脚本遇到已安装的同名目录会停止，避免覆盖自己的修改。

```powershell
$homeDir = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $HOME ".codex" }
$parent = Join-Path $homeDir "skills"
$dest = Join-Path $parent "autoshop-litest"
if (Test-Path -LiteralPath $dest) { throw "目标技能已存在，请先比较版本并备份" }
New-Item -ItemType Directory -Force -Path $parent | Out-Null
Copy-Item -LiteralPath "$root\skills\autoshop-litest" -Destination $dest -Recurse
```

## 验证

在仓库根目录执行以下命令。首次生成约需几十秒，取决于机器。已有 runs 目录不影响运行，具体任务目录必须是新路径。

```powershell
$flow = ".\skills\autoshop-litest\scripts\project_flow.py"
python -B -X utf8 $flow doctor Easy521
python -B -X utf8 $flow build .\examples\easy521\error-spec.json .\runs\check-01 --name EasyCalc
if ($LASTEXITCODE) { throw "请查看 runs\check-01\report.json" }
Get-Content -Raw -Encoding UTF8 .\runs\check-01\delivery\verification.json
```

确认 `status` 为 `verified`，目标为 Easy521，生成 `delivery\EasyCalc.hcpp`。如果 MCP 启动失败，检查 x86 运行库、Worker 构建产物和 AUTOSHOP_DIR。若 Codex 暂时没有列出已安装的技能，可在新会话中检查。

## 迁移与卸载

迁移前保留自己的规格、工程和技能修改。移动仓库后，检查服务注册路径并重新注册。仅取消 MCP 注册可运行 `codex mcp remove inovance-autoshop`，不会移除工程或技能。
