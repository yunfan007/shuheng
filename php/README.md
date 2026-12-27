# 枢衡 · Shuheng

> 让章程运行起来，让每一次议事、表决、审批与交付都有据可查。

枢衡是一套面向会员制组织的**协同治理与业务中台**。它不把制度停留在文档里，而是把会员、机关、职务、提案、选举、会议、事项、工单、文书、认证、考试、资金、司法与审计放进同一套身份、权限和审计体系，让组织真正“按规则运转”。

本目录是枢衡的 **PHP 版**：后端使用 PHP 8.2 + 原生 PDO，默认 SQLite，零 Composer 依赖；前端使用 Vue 3 + Bootstrap 5，Vite 构建。它适合私有部署、内网部署与轻量云主机部署，也适合作为组织数字化底座的二次开发起点。

同一平台的 **ASP.NET Core 9 版**见 [`aspnet/`](../aspnet/README.md)。两种实现共享领域模型、接口契约与治理规则，按部署环境选择。

---

## 为什么是枢衡

很多组织并不缺“表单”，缺的是一套能承接治理结构的业务底座：

- 入会申请应该进入谁的审批链？
- 常委会、审计席、会长继承分别该怎么产生？
- 普通会员和护航人员能不能进入机关？
- 全体会员大会如何以线上全员投票运行？
- 事项审批、资金拨付、司法程序如何做到岗位分离与全程留痕？
- 文书、证书、书籍号、护航任务如何统一编号、统一归档？

枢衡把这些问题的答案写进了数据模型、状态机与权限判断，而不是留给管理员凭记忆操作。

---

## 能力全景

| 域 | 能做什么 |
| --- | --- |
| 纲要与履办 | 73 章、1,322 条索引，条号及标题检索，业务跳转、按章登记、分阶段留痕、本人回避 |
| 卡密与钱包 | 在册会员本人充值、余额、收支流水、事项缴费与票据；授权人员发卡、台账与作废 |
| 身份与会籍 | 注册申请、审批链、登录、强制改密、TOTP 双因素、停权/封禁/除名状态 |
| 会员与机关 | 会员档案、会员类别、机关树、职务任命/撤销、席位上限、特设机构保护 |
| 提案与表决 | 会员提案、全员/机关/机关树/职务范围投票、法定人数、三种门槛、开票自动落地 |
| 选举与继承 | 常委会与审计席选举、会长/副会长继承、继承命令、撤销继承、任期与连任限制 |
| 会议 | 召集、签到、开会、闭会、发言、禁言、纪要、增量消息轮询 |
| 事项 | 动态表单、审批链、办结、收费公示版本、缴费与票据、复核/减免/退费与原路冲正、出证、归档、留言、附件、CSV 导出 |
| 工单 | 提交、受理、办理、解决、关闭、撤回、超时、全量处理记录 |
| 文书与印章 | 上传、版本、密级、可见范围、用印、归档、撤销、下载审计 |
| 认证与考试 | 认证项目/等级/科目、证书核发/换发/暂停/撤销/公开验真；试卷、题库、考场、报名、准考证、答卷、评分、补考 |
| 书籍号 | 语言/内容分类、号码编定、登记编印、作废、工作日时限 |
| 护航任务 | 小单直接接单、中/大单报名派单、资质复核、开工、验收、争议、中止、退回 |
| 资金 | 申请、机关初审、工委会审议、工作局核准、拨付、撤回、金额大写、岗位分离 |
| 纪律 | 检举/自诉/公诉立案、调查、听证、决定、申诉、复审、除名全员表决、结案 |
| 审计与设置 | 只读审计日志、分类检索、按保留期清理；系统参数与只读安装时间 |
| OpenPGP | 公钥登记、私钥加密寄存、质询、分离签名、验签、机关公钥 |

---

## 治理规则如何落地

枢衡不把章程原文塞进数据库，而是把章程要求的**动作**做成功能：

- **按条款办理**：在“会务 → 纲要与履办”输入 `第42章` 可进入钱包，输入 `1292` 可定位事故报告条款。履办登记用于核验凭证，不代替实际审批、裁判或付款。
- **卡密缴费与收费救济**：有权人员在“会务 → 卡密与钱包 → 发卡与台账”发卡，卡密仅显示一次，响应中断须先按批次核对；台账可按批次前缀和状态筛选并汇总张数。在册会员兑换到本人钱包后，在已批准的收费事项详情核对依据并确认扣款；也可提交收费复核、减免或退费申请，由有权人员在事项详情处理，退费按原支付路径冲回钱包或登记线下凭证。收费标准按规则提前公示，收费快照与票据不可改写。兑换接口按会员限流（每分钟 20 次，超限返回 429 与 `Retry-After`）。办理机关登记线下收款不得代扣钱包。详见[使用步骤和接口约定](../README.md#卡密与钱包)和[业务覆盖与限制](../docs/BUSINESS_COVERAGE.md)。
- **普通会员、护航人员不进入机关**：非机构成员不能被任命机关职务；会员类别切换为机构成员时必须选择可入会机关。
- **全体会员大会是非常设的线上全员投票**：大会不作为入会目标，不承办日常事项；相关议案走“提案 → 全员表决 → 开票落地”。
- **常委会与审计席选举产生**：候选人须在册满六个月、近六个月无停权/除名记录；常委会不超过 5 席、任期 3 个月、最多连任 4 届；审计席 2 席、任期 12 个月、最多连任 2 届。
- **中央工作局固定两席**：会长、副会长二人，不得增补、裁撤或普通任命；继承选举至少 3 名候选人，原任者发出继承命令后生效，可随时撤销并复职。
- **岗位分离**：资金申请人不得审批或付款；纪律复审排除原调查人；选举/继承席位不能走普通免职。
- **全程留痕**：关键动作写审计；文书下载写访问日志；选举保留候选人得票与任职届次。

---

## 技术栈

- **后端**：PHP 8.2+、原生 PDO、无 Composer、无框架
- **数据库**：SQLite（默认，零配置）；`Db` 层集中，可替换 MySQL/PostgreSQL
- **前端**：Vue 3、Vue Router、Bootstrap 5、Bootstrap Icons、Vite
- **会话与安全**：原生 Session、CSRF 双提交 Cookie、AES-256-GCM 私钥寄存
- **外部工具**：GnuPG 2.x（OpenPGP 解析、分离签名、验签）

<p align="center">
  <img src="tex/architecture.png" alt="枢衡 PHP 版技术架构" width="100%">
</p>

> 架构图源文件：[tex/architecture.mmd](tex/architecture.mmd)。

---

## 目录结构

```text
php/
├─ app/                 后端应用（入口、路由、控制器、领域服务）
├─ database/            schema.sql、wallet.sql、charter.sql、目录数据与种子
├─ public/              Web 根目录（index.php、前端构建产物）
├─ frontend/            Vue 3 源码与 Vite 配置
├─ storage/             SQLite、上传、日志、临时钥匙环
├─ tex/                 LaTeX 手册、部署指南与架构图源码
├─ LICENSE.md           许可证（原样保留）
└─ README.md
```

---

## 快速开始

### 1. 环境

- PHP 8.2+，启用 `pdo_sqlite`、`sqlite3`、`mbstring`、`openssl`、`fileinfo`、`curl`、`zip`、`sodium`
- Node.js 20+、npm 10+（仅构建前端）
- GnuPG 2.4+（仅 OpenPGP 功能）

### 2. 启动后端

把 Web 根指向 `public/`。首次访问会自动建库、建目录并写入演示数据；之后每次连接会自动执行 `schema.sql`、`wallet.sql`、`charter.sql` 补建缺失表，不会重复写入种子或改写历史数据。

本机试运行可用一次性命令：

```bash
php -S 127.0.0.1:8080 -t public public/router.php
```

> 生产环境请使用 Apache/Nginx + PHP-FPM，不要使用内置服务器长期运行。

### 3. 构建前端

```bash
cd frontend
npm install
npm run build
```

构建产物直接写入 `public/`，不会覆盖 `index.php`、`router.php`、`.htaccess`。

### 4. 登录

仅在 `SHUHENG_ENV=development` 且显式设置 `SHUHENG_SEED_DEMO=1` 时写入以下演示账号（首次登录后请立即改密）；生产初始化只建立会长账号：

| 账号 | 角色 |
| --- | --- |
| `founder` | 会长 |
| `vice` | 副会长 |
| `bureau` | 工作局秘书 |
| `judge` | 工委会委员 |
| `secretary` | 秘书处秘书 |
| `arts` | 文工团 |
| `tech` | 科工团 |
| `auditor` | 审计员 |
| `member` | 普通会员 |
| `escort` | 护航人员 |

### 接口提示

钱包与纲要接口位于 `/api/wallet` 与 `/api/charter`：`GET /wallet/cards` 支持 `batch`（4–32 位十六进制前缀）与 `status` 筛选并返回 `counts`；`POST /wallet/redeem` 只从请求体读取卡密并按会员限流；`GET /charter` 返回章条目录，`/charter/records` 用于履办登记与办理。完整接口表见仓库根 README。

初始口令：仓库不内置任何默认口令。首次初始化前必须设置环境变量 `SHUHENG_FOUNDER_PASSWORD`（至少 12 位独立强口令）；会长首登必须改用新的至少 12 位口令。演示数据只在开发模式显式开启时写入，并沿用该环境注入口令，不在代码中保存口令。

---

## 部署要点

> 生产部署请优先阅读 [`tex/DEPLOYMENT.md`](tex/DEPLOYMENT.md)：包含 PHP-FPM 环境变量、目录权限、备份恢复、升级回滚、监控与故障排查。下面是快速参考。

### Apache

```apache
<VirtualHost *:443>
    ServerName shuheng.example.org
    DocumentRoot /var/www/shuheng/public
    <Directory /var/www/shuheng/public>
        AllowOverride All
        Require all granted
    </Directory>
</VirtualHost>
```

### Nginx + PHP-FPM

```nginx
server {
    listen 443 ssl http2;
    server_name shuheng.example.org;
    root /var/www/shuheng/public;
    index index.php index.html;

    location / { try_files $uri $uri/ /index.php?$query_string; }
    location ~ \.php$ {
        include fastcgi_params;
        fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;
        fastcgi_pass unix:/run/php/php8.2-fpm.sock;
    }
    location ~ /\.(?!well-known) { deny all; }
}
```

### 主密钥

```bash
export SHUHENG_KEY="$(openssl rand -base64 32)"
```

生产必须显式设置 `SHUHENG_KEY`；若旧部署已有合法的 `storage/app.key`，未设置环境变量时会继续读取以保护既有密文。只有显式开发环境才会安全生成该文件。主密钥丢失后，已寄存私钥无法解密。

### 权限

```bash
chown -R www-data:www-data storage
chmod -R 775 storage
```

`storage/` 必须位于 Web 根之外；本项目 Web 根是 `public/`，因此数据库、上传与日志不会被直接访问。

---

## 接口约定

- 所有业务接口以 `/api` 为前缀。
- 登录后设置 `shuheng_sid` 会话 Cookie 与 `shuheng_csrf` CSRF Cookie。
- 非 GET 请求必须带 `X-CSRF` 请求头，值与 CSRF Cookie 一致。
- 错误统一为 Problem Details：

```json
{
  "type": "about:blank",
  "title": "无权办理",
  "status": 403,
  "detail": "具体原因"
}
```

列表统一返回 `items / total / page / pageSize / pages`。

---

## 文档

- `tex/DEPLOYMENT.md`：生产部署与运维指南（Nginx/Apache、PHP-FPM、权限、备份、升级回滚、故障排查与上线清单）
- `tex/manual.tex`：LaTeX 源文件，包含使用、部署、编译与技术说明
- `../docs/BUSINESS_COVERAGE.md`：纲要 73 章业务覆盖、人工事项与剩余限制
- PDF 随 GitHub Releases 发布

构建：

```bash
cd tex
xelatex manual.tex
xelatex manual.tex
```

---

## 设计取舍

- **不用框架**：减少部署依赖与版本冲突，控制器与 SQL 行为可预测；代价是需要自己维护路由、会话与错误映射。
- **默认 SQLite**：单文件、易备份、零配置，适合中小规模私有部署；高并发场景建议切换 MySQL/PostgreSQL。
- **配置化事项引擎**：事项类型、表单 schema、审批链、编号、费用、证书前缀都在后台配置，新增业务不必改核心代码。
- **审计优先**：关键动作先写事实记录，再谈展示；删除与撤销保留历史，不物理抹除业务痕迹。
- **治理与业务分离**：提案/表决/选举处理“谁来决定”，事项/工单/任务处理“决定之后怎么做”。

---

## 许可证

本项目采用仓库根目录 `LICENSE.md` 所载许可协议，原文未作改写。使用、分发与修改前请完整阅读。

---

**枢衡** —— 让组织规则成为可运行的软件。



