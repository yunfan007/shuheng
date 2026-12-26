#Requires -Version 7.0
<#
.SYNOPSIS
    枢衡项目统一构建脚本。

.DESCRIPTION
    按需构建 ASP.NET Core 后端与前端、PHP 前端、两套 LaTeX 手册，
    并可生成 Windows x64 安装包。所有产物只保留在 release 目录，
    源码目录中的 node_modules、bin、obj 等构建缓存不会被当作交付物。

.PARAMETER Components
    要构建的组件，可多选：
      Aspnet   ASP.NET Core 解决方案与 Vue 前端
      Php      PHP 版 Vue 前端
      Manuals  两套 LaTeX 手册
      Package  Windows x64 安装包（默认框架依赖，可加 -SelfContained）
      All      全部组件
    省略该参数时进入键盘菜单；非交互环境则默认构建 All。
    示例：-Components Aspnet,Manuals

.PARAMETER Configuration
    .NET 构建配置，Debug 或 Release，默认 Release。

.PARAMETER OutputDir
    产物目录，默认项目根目录下的 release。
    可传相对路径（相对项目根目录）或绝对路径。

.PARAMETER Interactive
    强制打开键盘菜单，即使已经传入 -Components。

.PARAMETER Clean
    构建前清理 release\.build 临时目录，不删除最终安装包和 PDF。

.PARAMETER SelfContained
    生成自包含安装包，把 .NET 运行时一并打包。
    默认关闭，生成与正式发行版一致的框架依赖包，体积更小。

.PARAMETER ForceInstall
    即使 node_modules 已存在，也重新执行 npm ci。

.PARAMETER NoRestore
    跳过 dotnet restore，适用于依赖已还原的离线或快速构建场景。

.EXAMPLE
    .\build.ps1
    打开键盘菜单，用方向键选择组件，空格勾选，回车开始构建。

.EXAMPLE
    .\build.ps1 -Components All
    不经过菜单，直接构建全部组件并生成安装包。

.EXAMPLE
    .\build.ps1 -Components Aspnet,Manuals
    只构建 ASP.NET 版和两套手册。

.EXAMPLE
    .\build.ps1 -Components Package
    只生成 Windows x64 安装包；如尚未构建前端，会自动先构建。

.EXAMPLE
    .\build.ps1 -Components Package -SelfContained
    生成带 .NET 9 运行时的自包含安装包，体积更大，但目标机器无需预装运行时。

.EXAMPLE
    .\build.ps1 -Interactive
    打开交互式菜单，选择要构建的组件。

.EXAMPLE
    .\build.ps1 -Components All -Clean -ForceInstall
    清理临时目录、重新安装前端依赖，并完整构建全部组件。
#>
[CmdletBinding()]
param(
    [ValidateSet('Aspnet', 'Php', 'Manuals', 'Package', 'All')]
    [string[]]$Components = @(),

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$OutputDir = '',

    [switch]$SelfContained,

    [switch]$Interactive,

    [switch]$Clean,

    [switch]$ForceInstall,

    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Root = $PSScriptRoot
$script:NpmExe = $null
$script:AspnetPrepared = $false
$script:AspnetCompiled = $false

# ─────────────────────────────────────────────────────────────
# 基础输出与错误处理
# ─────────────────────────────────────────────────────────────

function Write-Step {
    param([string]$Message)
    Write-Host ""
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host "    $Message" -ForegroundColor Green
}

function Write-Note {
    param([string]$Message)
    Write-Host "    $Message" -ForegroundColor DarkGray
}

function Fail {
    param([string]$Message)
    throw $Message
}

function Assert-Command {
    param(
        [string]$Name,
        [string]$Hint
    )

    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        $message = "未找到命令：$Name"
        if (-not [string]::IsNullOrWhiteSpace($Hint)) {
            $message += "。$Hint"
        }
        Fail $message
    }
}

function Invoke-External {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [string]$Description
    )

    Push-Location -LiteralPath $WorkingDirectory
    try {
        & $FilePath @Arguments
        if ($LASTEXITCODE -ne 0) {
            Fail "$Description 失败，退出码 $LASTEXITCODE。"
        }
    }
    finally {
        Pop-Location
    }
}

# ─────────────────────────────────────────────────────────────
# 项目信息与目录
# ─────────────────────────────────────────────────────────────

function Get-ProjectVersion {
    $propsPath = Join-Path $Root 'aspnet\Directory.Build.props'
    if (Test-Path -LiteralPath $propsPath) {
        try {
            [xml]$props = Get-Content -LiteralPath $propsPath -Raw -Encoding UTF8
            $version = [string]$props.Project.PropertyGroup.Version
            if (-not [string]::IsNullOrWhiteSpace($version)) {
                return $version.Trim()
            }
        }
        catch {
            Write-Note "读取版本号失败，使用默认版本 1.1.0。"
        }
    }
    return '1.1.0'
}

function Resolve-OutputDirectory {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        return (Join-Path $Root 'release')
    }

    if ([System.IO.Path]::IsPathRooted($OutputDir)) {
        return [System.IO.Path]::GetFullPath($OutputDir)
    }

    return [System.IO.Path]::GetFullPath((Join-Path $Root $OutputDir))
}

# 禁用 MSBuild 常驻节点与编译服务器复用，避免节点被回收时偶发 MSB4166 导致整次构建失败。
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'

$Version = Get-ProjectVersion
$ReleaseDir = Resolve-OutputDirectory
$BuildRoot = Join-Path $ReleaseDir '.build'
$AspnetSln = Join-Path $Root 'aspnet\Shuheng.sln'
$AspnetApiProject = Join-Path $Root 'aspnet\src\Shuheng.Api\Shuheng.Api.csproj'
$AspnetWebDir = Join-Path $Root 'aspnet\src\Shuheng.Web'
$PhpFrontendDir = Join-Path $Root 'php\frontend'
$AspnetTexDir = Join-Path $Root 'aspnet\tex'
$PhpTexDir = Join-Path $Root 'php\tex'

# ─────────────────────────────────────────────────────────────
# 组件选择
# ─────────────────────────────────────────────────────────────

function Test-KeyboardMenuAvailable {
    if ([Console]::IsInputRedirected) {
        return $false
    }

    try {
        $null = [Console]::KeyAvailable
        return $true
    }
    catch {
        return $false
    }
}

function Show-BuildMenu {
    $items = @(
        [pscustomobject]@{
            Key         = 'Aspnet'
            Label       = 'ASP.NET Core 9'
            Description = '编译后端解决方案，并构建 Vue 前端'
        },
        [pscustomobject]@{
            Key         = 'Php'
            Label       = 'PHP 8.2'
            Description = '构建 PHP 版 Vue 前端，产物写入 php\public'
        },
        [pscustomobject]@{
            Key         = 'Manuals'
            Label       = 'LaTeX 手册'
            Description = '编译 ASP.NET 版与 PHP 版两本 PDF 手册'
        },
        [pscustomobject]@{
            Key         = 'Package'
            Label       = 'Windows x64 安装包'
            Description = '发布并压缩安装包；如未构建 ASP.NET 会自动补构建'
        }
    )

    $selected = New-Object 'System.Collections.Generic.HashSet[string]'
    $index = 0
    $status = ''
    $originalCursorVisible = $true
    $canClearScreen = -not [Console]::IsOutputRedirected

    try {
        try {
            $originalCursorVisible = [Console]::CursorVisible
            [Console]::CursorVisible = $false
        }
        catch {
            # 某些终端不支持隐藏光标，忽略即可。
        }

        while ($true) {
            if ($canClearScreen) {
                Clear-Host
            }
            else {
                Write-Host ""
                Write-Host ""
            }

            Write-Host ""
            Write-Host "  枢衡构建中心" -ForegroundColor White
            Write-Host "  $Version · $Configuration" -ForegroundColor DarkGray
            Write-Host ""
            Write-Host "  用方向键移动，空格勾选，回车开始。" -ForegroundColor Gray
            Write-Host ""

            for ($i = 0; $i -lt $items.Count; $i++) {
                $item = $items[$i]
                $pointer = if ($i -eq $index) { '>' } else { ' ' }
                $mark = if ($selected.Contains($item.Key)) { '[x]' } else { '[ ]' }
                $line = "  {0} {1}  {2}. {3}" -f $pointer, $mark, ($i + 1), $item.Label

                if ($i -eq $index) {
                    Write-Host $line -ForegroundColor Cyan
                    Write-Host ("        {0}" -f $item.Description) -ForegroundColor DarkCyan
                }
                else {
                    Write-Host $line -ForegroundColor Gray
                    Write-Host ("        {0}" -f $item.Description) -ForegroundColor DarkGray
                }
            }

            $selectedLabels = @($items | Where-Object { $selected.Contains($_.Key) } | ForEach-Object { $_.Label })
            Write-Host ""
            if ($selectedLabels.Count -eq 0) {
                Write-Host "  已选：未选择任何组件" -ForegroundColor DarkYellow
            }
            else {
                Write-Host ("  已选：{0}" -f ($selectedLabels -join '、')) -ForegroundColor Green
            }

            Write-Host ""
            Write-Host "  ↑/↓ 移动    空格 勾选    A 全选    N 清空    1-4 快速勾选" -ForegroundColor DarkGray
            Write-Host "  Enter 开始构建    Q 退出" -ForegroundColor DarkGray

            if (-not [string]::IsNullOrWhiteSpace($status)) {
                Write-Host ""
                Write-Host "  $status" -ForegroundColor Yellow
            }

            $key = [Console]::ReadKey($true)
            $status = ''

            switch ($key.Key.ToString()) {
                'UpArrow' {
                    $index = ($index - 1 + $items.Count) % $items.Count
                }
                'DownArrow' {
                    $index = ($index + 1) % $items.Count
                }
                'Spacebar' {
                    $keyName = $items[$index].Key
                    if ($selected.Contains($keyName)) {
                        [void]$selected.Remove($keyName)
                    }
                    else {
                        [void]$selected.Add($keyName)
                    }
                }
                'Enter' {
                    if ($selected.Count -gt 0) {
                        return @($items | Where-Object { $selected.Contains($_.Key) } | ForEach-Object { $_.Key })
                    }
                    $status = '请至少选择一个组件，再按回车。'
                }
                'A' {
                    foreach ($item in $items) {
                        [void]$selected.Add($item.Key)
                    }
                }
                'N' {
                    $selected.Clear()
                }
                'D1' {
                    $keyName = $items[0].Key
                    if ($selected.Contains($keyName)) { [void]$selected.Remove($keyName) } else { [void]$selected.Add($keyName) }
                }
                'D2' {
                    $keyName = $items[1].Key
                    if ($selected.Contains($keyName)) { [void]$selected.Remove($keyName) } else { [void]$selected.Add($keyName) }
                }
                'D3' {
                    $keyName = $items[2].Key
                    if ($selected.Contains($keyName)) { [void]$selected.Remove($keyName) } else { [void]$selected.Add($keyName) }
                }
                'D4' {
                    $keyName = $items[3].Key
                    if ($selected.Contains($keyName)) { [void]$selected.Remove($keyName) } else { [void]$selected.Add($keyName) }
                }
                'Q' {
                    exit 0
                }
                'Escape' {
                    exit 0
                }
            }
        }
    }
    finally {
        try {
            [Console]::CursorVisible = $originalCursorVisible
        }
        catch {
            # 恢复光标失败时不影响构建结果。
        }
    }
}

function Select-ComponentsByNumber {
    Write-Host ""
    Write-Host "键盘菜单不可用，改用编号输入。" -ForegroundColor Yellow
    Write-Host "枢衡构建菜单" -ForegroundColor White
    Write-Host "  1. ASP.NET Core 解决方案与前端"
    Write-Host "  2. PHP 前端"
    Write-Host "  3. 两套 LaTeX 手册"
    Write-Host "  4. Windows x64 安装包"
    Write-Host "  5. 全部组件"
    Write-Host "  0. 退出"
    Write-Host ""

    $map = @{
        '1' = 'Aspnet'
        '2' = 'Php'
        '3' = 'Manuals'
        '4' = 'Package'
        '5' = 'All'
    }

    while ($true) {
        $answer = Read-Host "请输入编号，可多选并用逗号分隔"
        if ($answer -eq '0') {
            exit 0
        }

        $numbers = @($answer -split '[,\s]+' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($numbers.Count -eq 0) {
            Write-Host "未输入编号，请重试。" -ForegroundColor Yellow
            continue
        }

        $selected = @()
        $valid = $true
        foreach ($number in $numbers) {
            if ($map.ContainsKey($number)) {
                $selected += $map[$number]
            }
            else {
                Write-Host "无法识别的编号：$number" -ForegroundColor Yellow
                $valid = $false
                break
            }
        }

        if ($valid -and $selected.Count -gt 0) {
            return @($selected | Select-Object -Unique)
        }
    }
}

function Expand-Components {
    param([string[]]$InputComponents)

    $order = @('Aspnet', 'Php', 'Manuals', 'Package')
    $set = @{}

    foreach ($component in $InputComponents) {
        if ($component -eq 'All') {
            foreach ($item in $order) {
                $set[$item] = $true
            }
        }
        else {
            $set[$component] = $true
        }
    }

    return @($order | Where-Object { $set.ContainsKey($_) })
}

function Test-BuildPrerequisites {
    param([string[]]$SelectedComponents)

    $problems = New-Object 'System.Collections.Generic.List[string]'
    $needDotnet = $SelectedComponents -contains 'Aspnet' -or $SelectedComponents -contains 'Package'
    $needNpm = $SelectedComponents -contains 'Aspnet' -or $SelectedComponents -contains 'Php' -or $SelectedComponents -contains 'Package'
    $needXeLatex = $SelectedComponents -contains 'Manuals'

    if ($needDotnet) {
        if (-not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
            $problems.Add('缺少 dotnet，请安装 .NET 9 SDK。')
        }
        else {
            $sdks = @(& dotnet --list-sdks 2>$null)
            if (-not ($sdks | Where-Object { $_ -match '^\s*9\.' })) {
                $problems.Add('未检测到 .NET 9 SDK，请安装或切换 SDK 版本。')
            }
        }

        if (-not (Test-Path -LiteralPath $AspnetSln)) {
            $problems.Add("缺少解决方案文件：$AspnetSln")
        }
        if (-not (Test-Path -LiteralPath $AspnetApiProject)) {
            $problems.Add("缺少 API 项目：$AspnetApiProject")
        }
    }

    if ($needNpm) {
        $npm = Get-Command 'npm.cmd' -ErrorAction SilentlyContinue
        if ($null -eq $npm) {
            $npm = Get-Command 'npm' -ErrorAction SilentlyContinue
        }
        if ($null -eq $npm) {
            $problems.Add('缺少 npm，请安装 Node.js 18+ 并加入 PATH。')
        }
    }

    if ($SelectedComponents -contains 'Aspnet' -and -not (Test-Path -LiteralPath (Join-Path $AspnetWebDir 'package.json'))) {
        $problems.Add("缺少 ASP.NET 前端项目：$AspnetWebDir")
    }
    if ($SelectedComponents -contains 'Php' -and -not (Test-Path -LiteralPath (Join-Path $PhpFrontendDir 'package.json'))) {
        $problems.Add("缺少 PHP 前端项目：$PhpFrontendDir")
    }

    if ($needXeLatex) {
        if (-not (Get-Command 'xelatex' -ErrorAction SilentlyContinue)) {
            $problems.Add('缺少 xelatex，请安装 TeX Live 或 MiKTeX 并加入 PATH。')
        }
        if (-not (Test-Path -LiteralPath (Join-Path $AspnetTexDir 'shuheng-manual.tex'))) {
            $problems.Add("缺少 ASP.NET 手册源文件：$AspnetTexDir")
        }
        if (-not (Test-Path -LiteralPath (Join-Path $PhpTexDir 'manual.tex'))) {
            $problems.Add("缺少 PHP 手册源文件：$PhpTexDir")
        }
    }

    if ($problems.Count -gt 0) {
        Write-Host ""
        Write-Host "构建环境检查未通过：" -ForegroundColor Red
        foreach ($problem in $problems) {
            Write-Host "  - $problem" -ForegroundColor Yellow
        }
        Fail "请先补齐上述依赖，或调整要构建的组件。"
    }

    Write-Ok "构建环境检查通过。"
}


# 没有显式传入 -Components 时进入键盘菜单；在重定向或无控制台环境中
# 自动退回 All，避免自动化流程因为等待按键而卡住。
$componentsSpecified = $PSBoundParameters.ContainsKey('Components')
if ($Interactive -or -not $componentsSpecified) {
    if (Test-KeyboardMenuAvailable) {
        $Components = Show-BuildMenu
    }
    elseif ($Interactive) {
        $Components = Select-ComponentsByNumber
    }
    else {
        $Components = @('All')
        Write-Note "未检测到可交互控制台，按全部组件构建。"
    }
}

$Selected = Expand-Components -InputComponents $Components
if ($Selected.Count -eq 0) {
    Fail "未选择任何构建组件。"
}

Test-BuildPrerequisites -SelectedComponents $Selected

Write-Host ""
Write-Host "枢衡 $Version 构建" -ForegroundColor White
Write-Host "配置：$Configuration" -ForegroundColor DarkGray
Write-Host "产物：$ReleaseDir" -ForegroundColor DarkGray
Write-Host "组件：$($Selected -join ', ')" -ForegroundColor DarkGray

New-Item -ItemType Directory -Path $ReleaseDir -Force | Out-Null
New-Item -ItemType Directory -Path $BuildRoot -Force | Out-Null

if ($Clean) {
    Write-Step "清理临时构建目录"
    if (Test-Path -LiteralPath $BuildRoot) {
        Remove-Item -LiteralPath $BuildRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $BuildRoot -Force | Out-Null
    Write-Ok "已清理 $BuildRoot"
}

# ─────────────────────────────────────────────────────────────
# 前端构建
# ─────────────────────────────────────────────────────────────

function Get-NpmCommand {
    if (-not [string]::IsNullOrWhiteSpace($script:NpmExe)) {
        return $script:NpmExe
    }

    $command = Get-Command 'npm.cmd' -ErrorAction SilentlyContinue
    if ($null -eq $command) {
        $command = Get-Command 'npm' -ErrorAction SilentlyContinue
    }
    if ($null -eq $command) {
        Fail "未找到 npm。请安装 Node.js 18+，并确保 npm 已加入 PATH。"
    }

    $script:NpmExe = $command.Source
    if ([string]::IsNullOrWhiteSpace($script:NpmExe)) {
        $script:NpmExe = $command.Path
    }
    if ([string]::IsNullOrWhiteSpace($script:NpmExe)) {
        Fail "无法解析 npm 可执行文件路径。"
    }

    return $script:NpmExe
}

function Invoke-NpmBuild {
    param(
        [string]$Directory,
        [string]$Label
    )

    if (-not (Test-Path -LiteralPath (Join-Path $Directory 'package.json'))) {
        Fail "未找到前端项目：$Directory"
    }

    $npm = Get-NpmCommand
    $nodeModules = Join-Path $Directory 'node_modules'

    # 仅判断目录存在不够：npm 安装中断或被部分清理时 node_modules 仍在，但 vite 可执行文件已缺失。
    $viteEntry = Join-Path $nodeModules '.bin\vite.cmd'
    if ($ForceInstall -or -not (Test-Path -LiteralPath $viteEntry)) {
        Write-Step "安装 $Label 前端依赖"
        Invoke-External -FilePath $npm -Arguments @('ci', '--no-audit', '--no-fund') `
            -WorkingDirectory $Directory -Description "$Label 前端依赖安装"
    }
    else {
        Write-Note "$Label 前端依赖已存在，跳过 npm ci；如需重装请加 -ForceInstall。"
    }

    Write-Step "构建 $Label 前端"
    Invoke-External -FilePath $npm -Arguments @('run', 'build') `
        -WorkingDirectory $Directory -Description "$Label 前端构建"
    Write-Ok "$Label 前端构建完成"
}

# ─────────────────────────────────────────────────────────────
# ASP.NET Core
# ─────────────────────────────────────────────────────────────

function Invoke-AspnetPrepare {
    if ($script:AspnetPrepared) {
        return
    }

    Assert-Command -Name 'dotnet' -Hint '请安装 .NET 9 SDK。'
    if (-not (Test-Path -LiteralPath $AspnetSln)) {
        Fail "未找到解决方案：$AspnetSln"
    }

    Invoke-NpmBuild -Directory $AspnetWebDir -Label 'ASP.NET'

    if (-not $NoRestore) {
        Write-Step "还原 ASP.NET 依赖"
        Invoke-External -FilePath 'dotnet' -Arguments @('restore', $AspnetSln, '--nologo') `
            -WorkingDirectory $Root -Description 'ASP.NET 依赖还原'
        Write-Ok "依赖还原完成"
    }
    else {
        Write-Note "已指定 -NoRestore，跳过 dotnet restore。"
    }

    $script:AspnetPrepared = $true
}

function Invoke-AspnetBuild {
    if ($script:AspnetCompiled) {
        return
    }

    Invoke-AspnetPrepare

    Write-Step "编译 ASP.NET 解决方案"
    $buildArgs = @('build', $AspnetSln, '-c', $Configuration, '-m:1', '--nologo', '--no-restore')
    Invoke-External -FilePath 'dotnet' -Arguments $buildArgs `
        -WorkingDirectory $Root -Description 'ASP.NET 编译'
    Write-Ok "ASP.NET 编译完成"

    $script:AspnetCompiled = $true
}

# ─────────────────────────────────────────────────────────────
# PHP 前端
# ─────────────────────────────────────────────────────────────

function Invoke-PhpBuild {
    if (-not (Test-Path -LiteralPath $PhpFrontendDir)) {
        Fail "未找到 PHP 前端目录：$PhpFrontendDir"
    }

    Invoke-NpmBuild -Directory $PhpFrontendDir -Label 'PHP'
    Write-Ok "PHP 前端构建完成，产物位于 php\public"
}

# ─────────────────────────────────────────────────────────────
# LaTeX 手册
# ─────────────────────────────────────────────────────────────

function Clear-LatexIntermediate {
    param(
        [string]$Directory,
        [string]$JobName
    )

    $extensions = @('.aux', '.log', '.out', '.toc', '.fls', '.fdb_latexmk', '.synctex.gz', '.xdv', '.pdf')
    foreach ($extension in $extensions) {
        $path = Join-Path $Directory ($JobName + $extension)
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Force
        }
    }
}

function Invoke-XeLatexPass {
    param(
        [string]$Directory,
        [string]$JobName,
        [int]$Pass,
        [string]$CaptureLog
    )

    Push-Location -LiteralPath $Directory
    try {
        & xelatex -interaction=nonstopmode -halt-on-error "$JobName.tex" *> $CaptureLog
        if ($LASTEXITCODE -ne 0) {
            Write-Host ""
            Write-Host "XeLaTeX 第 $Pass 遍失败，最近日志：" -ForegroundColor Red
            if (Test-Path -LiteralPath $CaptureLog) {
                Get-Content -LiteralPath $CaptureLog -Tail 60 | ForEach-Object {
                    Write-Host "    $_" -ForegroundColor DarkGray
                }
            }
            Fail "手册 $JobName 编译失败，退出码 $LASTEXITCODE。"
        }
    }
    finally {
        Pop-Location
    }
}

function Invoke-ManualBuild {
    param(
        [string]$Directory,
        [string]$JobName,
        [string]$OutputName
    )

    $texPath = Join-Path $Directory "$JobName.tex"
    if (-not (Test-Path -LiteralPath $texPath)) {
        Fail "未找到手册源文件：$texPath"
    }

    Assert-Command -Name 'xelatex' -Hint '请安装 TeX Live 或 MiKTeX，并确保 xelatex 已加入 PATH。'

    Clear-LatexIntermediate -Directory $Directory -JobName $JobName
    $captureLog = Join-Path $BuildRoot ("xelatex-" + $JobName + ".log")

    Write-Step "编译手册 $JobName（第一遍）"
    Invoke-XeLatexPass -Directory $Directory -JobName $JobName -Pass 1 -CaptureLog $captureLog

    Write-Step "编译手册 $JobName（第二遍）"
    Invoke-XeLatexPass -Directory $Directory -JobName $JobName -Pass 2 -CaptureLog $captureLog

    $pdfPath = Join-Path $Directory "$JobName.pdf"
    if (-not (Test-Path -LiteralPath $pdfPath)) {
        Fail "手册编译完成但未找到 PDF：$pdfPath"
    }

    $targetPath = Join-Path $ReleaseDir $OutputName
    Copy-Item -LiteralPath $pdfPath -Destination $targetPath -Force
    Clear-LatexIntermediate -Directory $Directory -JobName $JobName

    Write-Ok "已生成 $targetPath"
}

function Invoke-ManualsBuild {
    Invoke-ManualBuild -Directory $AspnetTexDir -JobName 'shuheng-manual' `
        -OutputName "Shuheng-Manual-$Version.pdf"
    Invoke-ManualBuild -Directory $PhpTexDir -JobName 'manual' `
        -OutputName "Shuheng-PHP-Manual-$Version.pdf"
}

# ─────────────────────────────────────────────────────────────
# Windows x64 安装包
# ─────────────────────────────────────────────────────────────

function Invoke-PackageBuild {
    # 只打安装包时不必先执行一次 dotnet build；publish 本身会完成编译。
    # 但仍需先构建前端并还原依赖，否则发布目录会缺少 wwwroot。
    if (-not $script:AspnetCompiled) {
        Invoke-AspnetPrepare
    }
    Assert-Command -Name 'dotnet' -Hint '请安装 .NET 9 SDK。'

    $publishDir = Join-Path $BuildRoot 'publish-win-x64'
    $zipName = "Shuheng-$Version-win-x64.zip"
    if ($SelfContained) {
        $publishDir = Join-Path $BuildRoot 'publish-win-x64-selfcontained'
        $zipName = "Shuheng-$Version-win-x64-selfcontained.zip"
    }
    $zipPath = Join-Path $ReleaseDir $zipName

    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }

    if ($SelfContained) {
        Write-Step "发布 ASP.NET Core Windows x64 自包含版本"
    }
    else {
        Write-Step "发布 ASP.NET Core Windows x64 框架依赖版本"
        Write-Note "目标机器需安装 .NET 9 运行时；如需免运行时部署，请加 -SelfContained。"
    }

    $selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }
    $publishArgs = @(
        'publish', $AspnetApiProject,
        '-c', $Configuration,
        '-m:1',
        '-r', 'win-x64',
        '--self-contained', $selfContainedValue,
        '-p:PublishSingleFile=false',
        '-p:PublishTrimmed=false',
        '-p:UseAppHost=true',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '--nologo',
        '-o', $publishDir
    )
    if ($NoRestore) {
        $publishArgs += '--no-restore'
    }
    Invoke-External -FilePath 'dotnet' -Arguments $publishArgs `
        -WorkingDirectory $Root -Description 'ASP.NET 发布'

    # 发布目录中的 PDB 只用于本地调试，不进入发行包。
    $pdbFiles = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File -Filter '*.pdb')
    foreach ($pdb in $pdbFiles) {
        Remove-Item -LiteralPath $pdb.FullName -Force
    }

    if (-not (Test-Path -LiteralPath (Join-Path $publishDir 'Shuheng.Api.exe'))) {
        Fail "发布目录中未找到 Shuheng.Api.exe，打包中止。"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $publishDir 'wwwroot\index.html'))) {
        Fail "发布目录中未找到前端文件 wwwroot\index.html，请先确认前端构建成功。"
    }

    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    Write-Step "生成安装包"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $publishDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false
    )

    $zip = Get-Item -LiteralPath $zipPath
    $sizeMb = [Math]::Round($zip.Length / 1MB, 2)
    Write-Ok "已生成 $zipPath（$sizeMb MB）"
}

# ─────────────────────────────────────────────────────────────
# 执行
# ─────────────────────────────────────────────────────────────

try {
    if ($Selected -contains 'Aspnet') {
        Invoke-AspnetBuild
    }

    if ($Selected -contains 'Php') {
        Invoke-PhpBuild
    }

    if ($Selected -contains 'Manuals') {
        Invoke-ManualsBuild
    }

    if ($Selected -contains 'Package') {
        Invoke-PackageBuild
    }

    Write-Host ""
    Write-Host "构建完成。" -ForegroundColor Green
    Write-Host "产物目录：$ReleaseDir" -ForegroundColor Gray

    $artifacts = @(Get-ChildItem -LiteralPath $ReleaseDir -File | Sort-Object Name)
    if ($artifacts.Count -gt 0) {
        Write-Host ""
        Write-Host "当前产物：" -ForegroundColor White
        foreach ($artifact in $artifacts) {
            $size = if ($artifact.Length -ge 1MB) {
                "{0:N2} MB" -f ($artifact.Length / 1MB)
            }
            else {
                "{0:N0} KB" -f ($artifact.Length / 1KB)
            }
            Write-Host ("  {0}  {1}" -f $artifact.Name, $size) -ForegroundColor Gray
        }
    }
}
catch {
    Write-Host ""
    Write-Host "构建失败：$($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
