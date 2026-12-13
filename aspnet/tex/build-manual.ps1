param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $job = 'shuheng-manual'
    if ($Clean) {
        Remove-Item "$job.aux","$job.log","$job.out","$job.toc","$job.fls","$job.fdb_latexmk" -Force -ErrorAction SilentlyContinue
        exit 0
    }

    # 不依赖 latexmk/perl：XeLaTeX 跑两遍即可生成目录与页码。
    xelatex -interaction=nonstopmode -halt-on-error "$job.tex" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "手册第一遍编译失败，退出码 $LASTEXITCODE" }
    xelatex -interaction=nonstopmode -halt-on-error "$job.tex" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "手册第二遍编译失败，退出码 $LASTEXITCODE" }

    Write-Host "已生成 $PSScriptRoot\$job.pdf" -ForegroundColor Green
}
finally {
    Pop-Location
}
