<div align="center">

# 枢衡

### 让组织运行有章可循，也有迹可循

**组织治理与协同平台 · Organization Governance & Collaboration Platform**

[![ASP.NET](https://img.shields.io/badge/ASP.NET%20Core-9.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![PHP](https://img.shields.io/badge/PHP-8.2-777BB4?logo=php&logoColor=white)](https://www.php.net/)
[![Vue](https://img.shields.io/badge/Vue-3.5-42B883?logo=vue.js&logoColor=white)](https://vuejs.org/)
[![Bootstrap](https://img.shields.io/badge/Bootstrap-5.3-7952B3?logo=bootstrap&logoColor=white)](https://getbootstrap.com/)
[![License](https://img.shields.io/badge/License-DOCA-C9A227)](LICENSE.md)
[![Release](https://img.shields.io/badge/Release-1.1.0-1F4E79)](https://github.com/yunfan007/shuheng/releases/latest)

[系统能做什么](#系统能做什么) · [两套实现](#一个平台两套实现) · [快速开始](#快速开始) · [目录结构](#目录结构) · [文档](#文档与手册) · [参与共建](#参与共建)

</div>

---

## 一个平台，两套实现

枢衡以同一套治理模型、同一组业务规则提供 ASP.NET Core 9 与 PHP 8.2 两种实现。两套实现的领域概念、接口契约与权限边界一致，可以分别独立部署，数据库不共享。

| 目录 | 技术栈 | 适合什么部署 | 详细说明 |
| --- | --- | --- | --- |
| [`aspnet/`](aspnet/README.md) | ASP.NET Core 9 + EF Core + Vue 3 + Bootstrap 5 | Windows / Linux 服务器，SQLite 开箱即用，可切 MySQL；提供 Windows x64 发行包 | [ASP.NET 版说明](aspnet/README.md) |
| [`php/`](php/README.md) | PHP 8.2 + 原生 PDO + Vue 3 + Bootstrap 5 | 虚拟主机、PHP-FPM、内网或轻量云主机；零 Composer 依赖，默认 SQLite | [PHP 版说明](php/README.md) |

两套实现都覆盖：入会审批、机关与席位、提案与表决、选举与继承、会议、事项、工单、文书与用印、认证考试、书籍号、护航任务、资金、司法、审计与 OpenPGP。选择哪一套，取决于你的运行环境与运维习惯，而不是功能多少。

## 这不是又一个“后台管理系统”

多数组织并不缺一张表单，缺的是**从提议、审议、表决、执行到归档的完整闭环**。

枢衡把组织运行拆成三类能力：

- **可配置的事务引擎**：入会、证明、用印、预算、备案、合作、事故处理……新增一类事务，不必改代码。
- **带规则的状态机**：表决、选举、继承、除名、考试、资金、司法，每一步都有前置条件、权限边界与留痕。
- **可追溯的治理档案**：谁提出、谁审批、谁表决、谁用印、何时归档，全部落在同一条时间线上。

它不预置任何组织的制度全文，也不把平台绑死在某个特定组织上。制度由使用者在“制度库”中上传，流程由管理员在“事项类型”中配置，机关、席位、职务与管辖范围全部是数据。

> **把制度要求变成可执行流程，而不是把制度文本搬进数据库。**

## 为什么是枢衡

| 常见困境 | 枢衡的做法 |
| --- | --- |
| 每来一类申请就要开发一次 | 事项类型由表单 schema、审批链、时限、收费、出证、归档规则组成，管理端即可新增 |
| 表决、选举、任免各用一套表格 | 统一的选民资格、法定人数、门槛、票箱与结果回写，普通会员同样一人一票 |
| 固定席位被“顺手”扩编 | 席位上限、产生方式、任期、连任上限与职务白名单写进机关模型，越权任免直接拒绝 |
| 文件散落、版本失控 | 文书版本、密级、可见范围、用印、归档与访问日志集中管理 |
| 审批人既当运动员又当裁判 | 申请人回避、逐级审批、越级拦截、终态冻结，关键动作全部留痕 |
| 换一个组织就要重写 | 机关树、职务、事项类型、制度文本均为数据，平台保持通用 |
| 换一门语言就要重做业务 | 两套实现共享同一套领域规则与接口契约，按部署环境选择，不锁死技术栈 |

## 系统能做什么

如果你只想知道“打开这个系统能办成哪些事”，可以按下面这些真实任务来理解：

| 你要办的事 | 在枢衡里的完整路径 | 最终得到什么 |
| --- | --- | --- |
| 按纲要查找业务 | 会务 → 纲要与履办 → 选章或检索条号 → 进入业务模块，登记各阶段凭证 | 条款对应的业务入口与履办记录 |
| 用卡密缴费 | 会务 → 卡密与钱包 → 兑换到本人钱包 → 在已批准的收费事项中核对依据并确认扣款 | 本人余额、收支流水和事项票据 |
| 招募一名新成员 | 提交入会申请 → 中央工作委员会审批 → 通过后转为在册会员；机构成员再落入意向机关 | 可登录的会员账号、会籍时间、机关归属与完整审批记录 |
| 开一张证明、办一次备案 | 选择事项类型 → 填表 → 按机关树逐级审批 → 缴费开票 → 办结出证 | 带编号的证明/证书、票据、审批链与归档号 |
| 对重大事项作决定 | 提出提案 → 附议/审议 → 设定范围与门槛 → 全员或机关表决 → 自动开票 | 表决结果、通过率、法定人数与后续执行动作 |
| 改选常委会或审计席 | 设立选举 → 登记候选人 → 全体会员投票 → 按得票顺序当选 | 自动写入任职、任期、届次与连任计数 |
| 会长/副会长交接 | 原任者指定候选人 → 全员投票产生继承人 → 发出继承命令 | 新会长就任；撤销继承可恢复原任者 |
| 发一份正式文件 | 上传文书 → 定密级与可见范围 → 用印 → 公布/生效 → 归档 | 可追溯版本、用印坐标、下载权限与访问日志 |
| 处理会员诉求 | 提交工单 → 机关受理 → 办理/答复 → 关闭 | 限期办理记录、逾期提醒、双方通知 |
| 组织一次考试认证 | 建题库/试卷 → 开考场 → 报名 → 在线答题 → 自动评分/人工评阅 → 核发证书 | 准考证、成绩、证书编号与持有人记录 |
| 发布护航任务 | 发布任务 → 小单直接接单；中/大单报名 → 委员会或派单人确认 → 验收 | 任务编号、接单资质复核、过程事件与争议记录 |
| 申请一笔资金 | 填申请与明细 → 机关初审 → 工委会审议 → 工作局核准 → 出纳付款 | 金额大写、票据、四级审批与付款留痕 |
| 办一起司法案件 | 检举/自诉/公诉立案 → 分级受理 → 组成审判组织 → 公诉送达 → 证据质证 → 听证 → 审判 → 公示 → 上诉/再审 → 执行 → 结案 | 程序级别、审判组织、审判书、执行记录与全流程日志 |
| 给一本书编印 | 登记语种/内容代码 → 分配书籍号 → 打印 → 作废/归档 | 九位书籍号、工作日时限与不可复用流水 |

这些能力不是彼此孤立的页面，而是共享同一套会员、机关、职务、管辖、通知、审计和编号体系。一次审批的结果可以触发任职、出证、收费、归档或后续表决；一次表决的结果也可以回写提案、处分或预算状态。

### 纲要与履办

在册会员从“会务 → 纲要与履办”进入 `/charter`。目录收录 **73 章、1,322 条**的条号和条名，不是正式制度全文。输入 `1292`、`第42章` 或 `回避` 可跨章检索。点击业务名称前往办理，点击“登记”记录主题、必要摘要和凭证编号；“我的登记”可跟踪进展、补充材料。经办人按有效职务获得“待我经办”和“经办台账”，不能推进本人的登记。遇到并发修改冲突时，核对最新环节后再提交。

履办登记不代替正式审批、表决、裁判或资金操作。第 71 章事故登记还需填写事故等级和本地知悉时间，不能以此代替及时报告；第 42 章的业务入口是“卡密与钱包”。请勿把卡密或敏感原件写入履办记录。

### 卡密与钱包

1. **发卡**：具备有效发卡任职的在册会员（会长、副会长、财务或系统管理员）在“发卡与台账”输入面值、数量和有效期。面值 0.01–1,000,000 元，最多两位小数，每批 1–100 张，有效期 1–3,650 天。卡密只在发行成功时返回一次，须在离开或刷新前安全保存并分发。若响应中断，先按批次核对台账，必要时重试**原批次**，不要直接另发；页面会把待确认批次记在当前标签页的会话存储中（不含卡密明文），意外刷新后仍可继续核对原批次。已发行但明文丢失时，先作废仍可兑换的卡。台账支持按批次号前缀与状态筛选，并显示全部卡片的状态张数汇总。
2. **充值**：在册会员进入 `/wallet`，输入 32 位十六进制卡密（可带分隔横线，忽略大小写）。每张仅能兑换一次，只进入本人钱包；充值不会自动支付事项。页面不提供代充、转账、提现或外部支付。兑换接口按会员限流，每分钟最多尝试 20 次，超限返回 429 与 `Retry-After`。
3. **缴费**：管理员设置收费事项类型时应公示收费依据。事项获批后，申请人在详情核对收费项目、金额、收款机关和依据，点击“本人钱包缴费”并确认。余额不足时可从详情前往充值，再返回原事项。办理机关有权人员可登记实际收到的线下款项，但不能代扣钱包，申请人不能给自己登记线下收款。付款后可在详情查看并打印票据信息，钱包扣款也可从个人流水回查。发生网络中断时，先核对详情和流水再操作。

**双端接口约定**：均以 `/api` 为前缀，写操作随会话提交 `X-CSRF`。`amountCents` 和 `balanceCents` 均用整数分，`feeAmount` 按元。

| 接口 | 参数或返回值 |
| --- | --- |
| `GET /wallet` | 返回 `balanceCents`、`canIssue` |
| `GET /wallet/entries`、`GET /wallet/cards` | 分别为本人流水和授权发卡台账，使用 `page`、`pageSize` 分页；发卡台账另支持 `batch`（4–32 位十六进制前缀）与 `status`（`Available`/`Redeemed`/`Voided`/`Expired`）筛选，并在分页外返回 `counts`（各状态全量张数） |
| `POST /wallet/cards` | `{ amount, count, validDays, requestId }`，`amount` 按元，`requestId` 为每批唯一的 32 位十六进制编号 |
| `POST /wallet/redeem`、`POST /wallet/cards/{id}/void` | 兑换只在请求体提交 `{ code }`，按会员限流（每分钟 20 次，超限 429 + `Retry-After`）；作废按卡号操作 |
| `GET /matters/{id}`、`POST /matters/{id}/pay` | 详情返回 `charge`、`canPayWithWallet`、`canPay`；本人支付传 `{ "method": "wallet" }`，线下登记传 `{}` |

## 功能全景

### 治理与议事

- **机关树与席位模型**：大会、常委会、工作局、委员会、秘书处、审计席、工作团、公署、部门、分支；支持固定席位、上限席位、选举产生、继承产生、任期与连任限制。
- **会员与会籍**：普通会员、护航人员、机构成员；前两类不强制加入机关；入会审批、停权、封禁、除名、申诉全流程。
- **表决**：全员、指定机关、机关树、指定职务四种范围；过半、三分之二、全体一致三档门槛；法定人数、实名/匿名、自动开票与结果摘要。
- **提案与选举**：修正案、创制、罢免、处分、预算等提案；常委会、审计席及其他选举机构；会长/副会长继承选举、继承命令与撤销继承。
- **会议**：召集、签到、发言、禁言、闭会、纪要；离开会议后不能继续发言，停权/封禁期间不能参会。

### 事务与协同

- **事项中心**：表单定义、逐级审批、职务审批、受理即办、时限、收费开票、办结出证、自动归档、留言、附件、CSV 导出、类型复制。
- **文书与印章**：上传校验、版本、密级、指定人员可见、用印坐标、归档、撤销、下载与访问日志。
- **工单**：限期办理、逾期标记、受理/办理/答复/关闭状态机、提交人撤回、双方通知。
- **护航任务**：小单直接接单，中单/大单报名后由委员会或派单人确认；接单与派单双重资质复核；验收、争议、过期处理。
- **资金与司法**：资金申请四级审批、明细校验、金额大写、申请人回避、出纳拨付；司法案件按简单/一般/复杂三级程序运行，支持独任、合议、会员裁决团、公诉、证据质证、听证、公示、上诉/复核/再审、执行异议、赦免与不受欢迎名单。除名仍采用“先封禁、再全员表决”的两阶段程序。

### 专业能力

- **认证与考试**：认证项目、级别、前置关系；题库、试卷、考场、报名、准考证、在线答题、客观题自动评分、主观题人工评阅、证书核发。
- **书籍号**：语种 + 内容分类 + 年度 + 流水，固定长度、代码表校验、工作日时限、作废不复用。
- **OpenPGP**：会员与机关公钥、加密私钥寄存、挑战签名与验签；公钥/私钥指纹一致性校验。
- **安全底座**：两套实现均使用 Argon2id 口令散列或等价强度方案、TOTP 双因素、AES-256-GCM 敏感字段加密、CSRF 双提交令牌、登录限流、上传白名单、细粒度管辖授权。
- **审计与设置**：关键动作审计日志、日志留存清理、系统参数在线配置、仪表盘待办与统计。

## 技术架构

### ASP.NET 版

<p align="center">
  <img src="aspnet/tex/architecture.png" alt="枢衡 ASP.NET 版技术架构" width="100%">
</p>

- `Shuheng.Web`：Vue 3 + Vite + Bootstrap 5 单页前端。
- `Shuheng.Api`：HTTP 边界、认证、CSRF、静态站点与控制器。
- `Shuheng.Infrastructure`：EF Core（SQLite 默认 / MySQL 可切）、密码学、OpenPGP、流水号与文件存储。
- `Shuheng.Domain`：实体、枚举、计票、评分、编号、审批链等纯规则。

### PHP 版

<p align="center">
  <img src="php/tex/architecture.png" alt="枢衡 PHP 版技术架构" width="100%">
</p>

- `php/app`：入口、路由、控制器、领域服务与中间件。
- `php/public`：Web 根目录，前端构建产物与 PHP 入口。
- `php/frontend`：Vue 3 + Vite + Bootstrap 5 前端源码。
- `php/database`、`php/storage`：schema、种子数据、SQLite 与运行时文件。

## 快速开始

### ASP.NET 版

从 [Releases](https://github.com/yunfan007/shuheng/releases/latest) 下载 `Shuheng-1.1.0-win-x64.zip`，解压后：

```powershell
$env:SHUHENG_MASTER_KEY = "请替换为至少 32 字节的随机串"
$env:Platform__FounderPassword = "请替换为至少 12 位独立强口令"
dotnet .\Shuheng.Api.dll --urls http://127.0.0.1:5080
```

从源码运行：

```powershell
git clone https://github.com/yunfan007/shuheng.git
cd shuheng/aspnet

cd src/Shuheng.Web
npm ci
npm run build
cd ../..

$env:SHUHENG_MASTER_KEY = "请替换为至少 32 字节的随机串"
$env:Platform__FounderPassword = "请替换为至少 12 位独立强口令"
dotnet run --project src/Shuheng.Api --urls http://127.0.0.1:5080
```

### PHP 版

```bash
git clone https://github.com/yunfan007/shuheng.git
cd shuheng/php

# 仅构建前端时需要 Node.js
cd frontend && npm install && npm run build && cd ..

# 首次初始化必须提供独立初始口令（至少 12 位），仓库不内置默认口令
export SHUHENG_FOUNDER_PASSWORD='请替换为至少 12 位独立强口令'

# 本机试运行（生产环境请用 Apache/Nginx + PHP-FPM）
php -S 127.0.0.1:8080 -t public public/router.php
```

首次启动会自动建库、建目录并写入种子数据；仓库不内置任何默认口令，首次初始化必须提供独立初始口令。**首次登录后请立即修改全部初始口令。** PHP 版在首次初始化前设置环境变量 `SHUHENG_FOUNDER_PASSWORD`（演示账号共用该初始口令）；ASP.NET 版在首次初始化前设置 `Platform__FounderPassword` 或 `SHUHENG_FOUNDER_PASSWORD` 均不少于 12 位，开发环境写入的演示账号共用该口令，正式库只创建会长账号。

## 统一构建

项目根目录提供 `build.ps1`，可一次构建两套实现、两本手册和 Windows 安装包，也可只构建其中一项。

```powershell
# 打开键盘菜单：方向键移动，空格勾选，A 全选，回车开始
.\build.ps1

# 直接构建指定组件
.\build.ps1 -Components Aspnet,Manuals
.\build.ps1 -Components All

# 只打安装包；如前端尚未构建会自动补齐
.\build.ps1 -Components Package

# 生成带 .NET 运行时的自包含包
.\build.ps1 -Components Package -SelfContained
```

构建前会统一检查 .NET 9 SDK、Node.js/npm、XeLaTeX 和源文件是否齐全，缺项会一次列出，不会构建到一半才失败。最终交付物只写入 `release/`，LaTeX 中间文件和源码目录中的 PDF 会被清理；默认安装包为框架依赖版本，目标机器需安装 .NET 9 运行时。

## 目录结构

```text
shuheng/
├─ aspnet/                 ASP.NET Core 9 实现
│  ├─ src/                 Domain / Infrastructure / Api / Web
│  ├─ tex/                 手册 LaTeX、架构图与编译脚本
│  ├─ Shuheng.sln
│  ├─ Directory.Build.props
│  ├─ LICENSE.md
│  └─ README.md
├─ php/                    PHP 8.2 实现
│  ├─ app/                 入口、路由、控制器、领域服务
│  ├─ frontend/            Vue 3 + Vite 前端源码
│  ├─ public/              Web 根目录与前端构建产物
│  ├─ database/            schema 与种子数据
│  ├─ tex/                 手册 LaTeX、部署指南与架构图
│  ├─ LICENSE.md
│  └─ README.md
├─ build.ps1               统一构建脚本（键盘菜单 / 命令行参数）
├─ LICENSE.md              仓库级许可证（原样保留）
└─ README.md
```

## 文档与手册

- **ASP.NET 版手册**：`aspnet/tex/shuheng-manual.tex`；编译版随 [Releases](https://github.com/yunfan007/shuheng/releases/latest) 发布。
- **PHP 版手册**：`php/tex/manual.tex`；编译版随 Releases 发布。
- **PHP 生产部署指南**：`php/tex/DEPLOYMENT.md`，覆盖 Nginx/Apache、PHP-FPM、权限、备份、升级回滚与故障排查。
- **架构图**：`aspnet/tex/architecture.png` 与 `php/tex/architecture.png`。
- **接口与实现细节**：以源码中的 XML 注释、控制器路由和各实现 README 为准。

## 参与共建

欢迎提交 Issue 与 Pull Request。提交前请确保：

- 不引入特定组织的专有名称、真实人员信息或生产凭据；
- 新增状态迁移时同时说明前置条件、权限边界与失败路径；
- 新增配置项时补充默认值、环境变量映射与部署影响；
- 涉及安全、权限、计费、选举的改动，请在 PR 描述中写明威胁模型与回滚方式；
- 两套实现共享规则时，尽量同步修改 `aspnet/` 与 `php/`，避免行为漂移。

## 许可

本项目采用 **Dfrisc Open Content Agreement（DOCA）**，全文见 [LICENSE.md](LICENSE.md)，原文未作改写。该协议为授权人自订条款，不属于 MIT、Apache、GPL 等公开许可证体系；使用、分发与修改前请完整阅读。

---

<div align="center">

**枢衡** · 让每一次决定都有依据，让每一道流程都有回声

</div>

