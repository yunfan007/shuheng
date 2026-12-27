# 枢衡 PHP 版 · 部署与运维指南

本文面向生产部署，覆盖环境要求、Nginx/Apache 配置、PHP-FPM、首次初始化、安全收口、备份恢复、升级回滚与故障排查。使用与业务说明见 [`manual.tex`](manual.tex) 与仓库根 README。

> **边界说明**：PHP 版是单节点应用，默认使用 SQLite。它适合私有部署、内网、轻量云主机和中小规模组织；不建议把 SQLite 放在 NFS/SMB 共享盘上做多机同时写入。需要多机水平扩展时，应先替换数据库并重新评估会话、文件存储与锁策略。

---

## 1. 部署拓扑

```text
浏览器
  │ HTTPS
  ▼
Nginx / Apache  ──静态资源──►  public/index.html、public/assets/
  │
  │ FastCGI
  ▼
PHP-FPM 8.2+  ──►  app/（业务代码）
  │
  ├─► storage/shuheng.db       SQLite（WAL）
  ├─► storage/uploads/         文书与附件
  ├─► storage/logs/            应用与 PHP 错误日志
   └─► storage/app.key          旧部署密钥（生产缺少显式 SHUHENG_KEY 时兼容读取）
```

**Web 根目录只能是 `public/`。** `app/`、`storage/`、`database/`、`frontend/`、`tex/`、`release/` 都不应被 Web 服务器直接暴露。

---

## 2. 环境要求

| 组件 | 建议版本 | 说明 |
| --- | --- | --- |
| PHP | 8.2 及以上 | 推荐 8.2 或 8.3；需要 `pdo_sqlite`、`sqlite3`、`mbstring`、`openssl`、`fileinfo`、`curl`、`zip`、`sodium` |
| Web 服务器 | Nginx 1.24+ / Apache 2.4+ | 二选一；必须支持 FastCGI |
| PHP-FPM | 随 PHP 安装 | 生产环境不要用 `php -S` 长期运行 |
| SQLite | 3.35+ | PHP 自带驱动即可；`sqlite3` 命令行工具用于在线备份 |
| GnuPG | 2.4+ | 仅 OpenPGP 功能需要；需能被 PHP-FPM 用户执行 |
| Node.js | 20+ | **仅构建前端时需要**，生产机可以不装 |
| npm | 10+ | 仅构建前端时需要 |

检查 PHP 扩展：

```bash
php -m | grep -E 'pdo_sqlite|sqlite3|mbstring|openssl|fileinfo|curl|zip|sodium'
php -v
gpg --version
```

如果使用 Windows 本机试运行，推荐 PHP 8.2 NTS；生产环境仍建议 Linux + Nginx/Apache + PHP-FPM。

---

## 3. 目录、用户与权限

假设代码放在 `/var/www/shuheng`，Web 进程用户为 `www-data`：

```bash
sudo mkdir -p /var/www/shuheng
sudo chown -R root:www-data /var/www/shuheng
sudo find /var/www/shuheng -type d -exec chmod 755 {} \;
sudo find /var/www/shuheng -type f -exec chmod 644 {} \;

# 只给运行时目录写权限
sudo chown -R www-data:www-data /var/www/shuheng/storage
sudo find /var/www/shuheng/storage -type d -exec chmod 2775 {} \;
sudo find /var/www/shuheng/storage -type f -exec chmod 660 {} \;
sudo chmod 600 /var/www/shuheng/storage/app.key 2>/dev/null || true
```

SELinux（Rocky/Alma/CentOS）：

```bash
sudo semanage fcontext -a -t httpd_sys_rw_content_t '/var/www/shuheng/storage(/.*)?'
sudo restorecon -Rv /var/www/shuheng/storage
```

Windows + phpstudy/IIS 本机试运行：

```powershell
icacls "F:\path\to\shuheng\storage" /grant "IIS_IUSRS:(OI)(CI)M" /T
```

要求：

- `storage/` 必须可写；`storage/uploads/`、`storage/logs/`、`storage/tmp/` 会自动创建。
- `public/` 只读即可；前端构建产物由部署人员写入。
- `storage/` 必须在 Web 根之外；如果通过 `SHUHENG_STORAGE` 移到别处，确保 PHP-FPM 用户可写。
- 不要把 `app.key`、数据库、日志放进 `public/`。

---

## 4. 配置项

PHP 版通过环境变量配置，不依赖 `.env` 文件：

| 变量 | 默认值 | 说明 |
| --- | --- | --- |
| `SHUHENG_ENV` | `production` | 只能是 `production` 或 `development`；默认按生产安全策略处理 |
| `SHUHENG_KEY` | 无（兼容读取旧 `storage/app.key`） | 32 字节随机数的 Base64；用于敏感字段与私钥寄存加密。生产建议显式注入并备份 |
| `SHUHENG_DB` | `storage/shuheng.db` | SQLite 文件绝对路径；可指向独立数据盘 |
| `SHUHENG_STORAGE` | `storage/` | 运行时目录；可指向 Web 根之外的数据盘 |
| `SHUHENG_FOUNDER_PASSWORD` | 无 | 首次初始化必填，至少 12 位独立强口令；仓库不提供默认口令 |
| `SHUHENG_SEED_DEMO` | `0` | 仅 `SHUHENG_ENV=development` 时可设为 `1`，写入演示会员与业务记录 |
| `SHUHENG_GPG` | `gpg`（PATH） | GnuPG 可执行文件绝对路径 |

生成主密钥：

```bash
openssl rand -base64 32
```

> **主密钥一旦用于寄存私钥就不能随意更换。** 更换后，已加密的私钥将无法解密。首次部署时就应确定密钥并纳入密钥管理；不要在已有 OpenPGP 数据后重新生成。

### PHP 配置建议

在 `php.ini` 或 PHP-FPM pool 中设置：

```ini
expose_php = Off
display_errors = Off
log_errors = On
error_log = /var/www/shuheng/storage/logs/php-error.log

upload_max_filesize = 52M
post_max_size = 60M
max_execution_time = 120
max_input_time = 120
memory_limit = 256M

session.use_strict_mode = 1
session.cookie_httponly = 1
session.cookie_samesite = Lax
session.gc_maxlifetime = 86400

opcache.enable = 1
opcache.validate_timestamps = 0
opcache.revalidate_freq = 0
```

> `opcache.validate_timestamps=0` 适合生产；每次发布代码后必须 reload PHP-FPM 或调用 `opcache_reset()`，否则仍会执行旧代码。

应用把时区固定为 `Asia/Shanghai`（见 `app/bootstrap.php`）。如果组织不在该时区，需要在源码中调整 `date_default_timezone_set()`，并同步检查日期边界业务。

---

## 5. Nginx + PHP-FPM 部署

### 5.1 PHP-FPM pool

`/etc/php/8.2/fpm/pool.d/shuheng.conf`：

```ini
[shuheng]
user = www-data
group = www-data

listen = /run/php/php8.2-fpm-shuheng.sock
listen.owner = www-data
listen.group = www-data
listen.mode = 0660

pm = dynamic
pm.max_children = 20
pm.start_servers = 4
pm.min_spare_servers = 2
pm.max_spare_servers = 8
pm.max_requests = 500

; 关键：把主密钥和路径传给 PHP-FPM
env[SHUHENG_KEY] = "替换为 openssl rand -base64 32 的输出"
env[SHUHENG_DB] = "/var/www/shuheng/storage/shuheng.db"
env[SHUHENG_STORAGE] = "/var/www/shuheng/storage"
env[SHUHENG_GPG] = "/usr/bin/gpg"

; 不要清空环境，否则上面的 env[] 不会进入 PHP
clear_env = no

; 防止单个请求无限占用
request_terminate_timeout = 120s

php_admin_value[upload_max_filesize] = 52M
php_admin_value[post_max_size] = 60M
php_admin_value[memory_limit] = 256M
php_admin_value[error_log] = /var/www/shuheng/storage/logs/php-error.log
php_admin_flag[log_errors] = On
php_admin_flag[display_errors] = Off
```

重载：

```bash
sudo systemctl reload php8.2-fpm
sudo systemctl status php8.2-fpm
```

### 5.2 Nginx server

```nginx
server {
    listen 80;
    server_name shuheng.example.org;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl http2;
    server_name shuheng.example.org;

    root /var/www/shuheng/public;
    index index.php index.html;

    ssl_certificate     /etc/letsencrypt/live/shuheng.example.org/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/shuheng.example.org/privkey.pem;

    client_max_body_size 60m;

    # 安全响应头；按需调整 CSP
    add_header X-Content-Type-Options nosniff always;
    add_header X-Frame-Options SAMEORIGIN always;
    add_header Referrer-Policy strict-origin-when-cross-origin always;
    add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;

    # 前端路由与 API 统一入口
    location / {
        try_files $uri $uri/ /index.php?$query_string;
    }

    location ~ \.php$ {
        try_files $uri =404;
        include fastcgi_params;
        fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;
        fastcgi_param HTTPS on;
        fastcgi_pass unix:/run/php/php8.2-fpm-shuheng.sock;
        fastcgi_read_timeout 120s;
    }

    # 静态资源缓存；文件名带哈希，可长缓存
    location ^~ /assets/ {
        expires 1y;
        add_header Cache-Control "public, immutable";
        access_log off;
    }

    # 文本类资源压缩；图片、字体通常已是压缩格式，不再重复压缩
    gzip on;
    gzip_min_length 1024;
    gzip_types text/css application/javascript application/json image/svg+xml;

    # 禁止访问隐藏文件、备份文件和敏感目录（纵深防御）
    location ~ /\.(?!well-known) { deny all; }
    location ~* \.(bak|old|orig|sql|db|key|log)$ { deny all; }
    location ^~ /storage/  { deny all; }
    location ^~ /app/      { deny all; }
    location ^~ /database/ { deny all; }
    location ^~ /frontend/ { deny all; }
    location ^~ /tex/     { deny all; }
    location ^~ /release/  { deny all; }
}
```

> Nginx 的 `location ~ \.php$` 放在静态资源规则之后；不要把 `storage/` 配成静态目录。附件下载由 PHP 控制器鉴权后输出。

### 5.3 健康检查

没有单独的健康检查接口。可用：

```bash
curl -I https://shuheng.example.org/
# 期望 200，返回前端 index.html

curl -i https://shuheng.example.org/api/me
# 未登录期望 401，而不是 502/500
```

---

## 6. Apache 2.4 部署

启用模块：

```bash
sudo a2enmod rewrite headers ssl proxy proxy_fcgi setenvif
sudo systemctl restart apache2
```

虚拟主机：

```apache
<VirtualHost *:80>
    ServerName shuheng.example.org
    Redirect permanent / https://shuheng.example.org/
</VirtualHost>

<VirtualHost *:443>
    ServerName shuheng.example.org
    DocumentRoot /var/www/shuheng/public

    SSLEngine on
    SSLCertificateFile      /etc/letsencrypt/live/shuheng.example.org/fullchain.pem
    SSLCertificateKeyFile   /etc/letsencrypt/live/shuheng.example.org/privkey.pem

    <Directory /var/www/shuheng/public>
        Options -Indexes +FollowSymLinks
        AllowOverride All
        Require all granted
    </Directory>

    # PHP 交给 PHP-FPM；环境变量仍建议放在 pool 中
    <FilesMatch \.php$>
        SetHandler "proxy:unix:/run/php/php8.2-fpm-shuheng.sock|fcgi://localhost"
    </FilesMatch>

    Header always set X-Content-Type-Options "nosniff"
    Header always set X-Frame-Options "SAMEORIGIN"
    Header always set Referrer-Policy "strict-origin-when-cross-origin"
    Header always set Strict-Transport-Security "max-age=31536000; includeSubDomains"

    # 纵深防御：这些目录本就在 DocumentRoot 之外
    <DirectoryMatch "/var/www/shuheng/(app|storage|database|frontend|docs|release)">
        Require all denied
    </DirectoryMatch>
</VirtualHost>
```

`public/.htaccess` 已包含前端路由回退规则；如果禁用 `.htaccess`，需把等价规则写入 VirtualHost：

```apache
RewriteEngine On
RewriteCond %{REQUEST_FILENAME} !-f
RewriteCond %{REQUEST_FILENAME} !-d
RewriteRule ^ index.php [QSA,L]
```

> Apache + PHP-FPM 时，`SetEnv` 不一定会传给 FPM。最稳妥的做法仍是在 PHP-FPM pool 中写 `env[SHUHENG_KEY]` 等变量。

---

## 7. 首次部署步骤

### 7.1 放置代码

```bash
sudo mkdir -p /var/www/shuheng
sudo rsync -a --delete ./php/ /var/www/shuheng/
```

如果直接克隆整个仓库：

```bash
git clone https://github.com/yunfan007/shuheng.git
cd shuheng/php
```

### 7.2 构建前端

生产机可以不装 Node.js：在构建机执行后，把 `public/index.html` 与 `public/assets/` 同步到生产机。

```bash
cd frontend
npm ci
npm run build
```

构建产物写入 `public/`；`vite.config.js` 设置了 `emptyOutDir: false`，不会删除 `index.php`、`router.php`、`.htaccess`。

检查：

```bash
ls public/index.html public/assets | head
```

### 7.3 初始化数据库

首次访问会自动建库、建目录并写入种子数据。建议在开放访问前用 CLI 显式初始化，便于立刻看到错误：

```bash
cd /var/www/shuheng

# 先导出已经确定并备份的主密钥
export SHUHENG_KEY="替换为 openssl rand -base64 32 的输出"

sudo -u www-data env SHUHENG_KEY="$SHUHENG_KEY" \
  php -r "require 'app/bootstrap.php'; echo \Shuheng\Db::val('SELECT COUNT(*) FROM members'), PHP_EOL;"
```

预期输出 `10`（种子会员数）。如果输出 `0` 或报错，先看 `storage/logs/php-error.log`。

> `database/schema.sql` 会在每次连接时执行，用于创建缺失表；同时会自动执行 `wallet.sql`、`charter.sql` 补建钱包、收费快照与纲要履办相关表，并补齐基础职务。它**不会自动给已有表补列**。跨版本升级前请阅读变更说明，必要时手工迁移。

### 7.4 首次登录与安全收口

演示账号（首次登录后必须立即改密）：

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

初始口令：仓库不内置任何默认口令。首次初始化前必须设置 `SHUHENG_FOUNDER_PASSWORD`（至少 12 位独立强口令），全部种子账号共用该初始口令；未设置或不足 12 位时初始化会明确报错。该变量只在首次种子写入时使用，初始化完成后可从环境配置中移除。

开放访问前至少完成：

1. 修改全部演示账号口令，尤其是 `founder`、`bureau`、`auditor`。
2. 停用不需要的演示账号，或改成真实人员后重置口令。
3. 确认 `SHUHENG_KEY` 来自环境变量而不是自动生成的 `app.key`；如果已经用自动密钥寄存过私钥，先备份 `app.key`，不要直接替换。
4. 确认 HTTPS 生效；应用会根据 `$_SERVER['HTTPS']` 给会话 Cookie 加 `Secure`。
5. 访问 `https://你的域名/storage/shuheng.db`、`/app/bootstrap.php`、`/database/schema.sql`，应全部 404/403。
6. 关闭目录列表，确认 `public/` 下没有 `.git`、备份文件、编辑器临时文件。
7. 设置备份任务并做一次恢复演练。
8. 明确充值卡面值、发行与作废审批流程，卡密明文只经受控渠道分发；应用已按会员限制兑换尝试为每分钟 20 次，如存在多实例或高并发入口，在 Nginx/网关层对 `POST /api/wallet/redeem` 追加限流。

---

## 8. 备份与恢复

### 8.1 备份内容

| 内容 | 路径 | 是否必须 |
| --- | --- | --- |
| SQLite 数据库 | `storage/shuheng.db` | 必须；含会员、钱包余额、卡密台账、事项收费快照与纲要履办记录 |
| 上传附件 | `storage/uploads/` | 必须 |
| 主密钥 | 环境变量或 `storage/app.key` | 必须；丢失后私钥密文不可恢复 |
| 应用日志 | `storage/logs/` | 建议，排障用 |
| 前端与代码 | 仓库版本/发布包 | 建议，便于回滚 |

### 8.2 在线备份 SQLite

不要直接 `cp` 正在写入的数据库。使用 SQLite 在线备份：

```bash
sudo mkdir -p /var/backups/shuheng
sudo chown www-data:www-data /var/backups/shuheng
sudo -u www-data sqlite3 /var/www/shuheng/storage/shuheng.db \
  ".backup '/var/backups/shuheng/shuheng-$(date +%F-%H%M).db'"
```

如果生产机没有 `sqlite3` CLI，可短暂停止写入（维护窗口）后复制数据库及 `-wal`、`-shm`：

```bash
sudo systemctl stop php8.2-fpm
sudo cp -a storage/shuheng.db storage/shuheng.db-wal storage/shuheng.db-shm /var/backups/shuheng/
sudo systemctl start php8.2-fpm
```

打包附件与密钥：

```bash
sudo tar -C /var/www/shuheng -czf /var/backups/shuheng/uploads-$(date +%F).tgz storage/uploads

# 仅在未使用 SHUHENG_KEY 环境变量、依赖 app.key 时执行
if [ -f /var/www/shuheng/storage/app.key ]; then
  sudo cp -a /var/www/shuheng/storage/app.key /var/backups/shuheng/app.key
  sudo chmod 600 /var/backups/shuheng/app.key
fi
```

> 如果使用 `SHUHENG_KEY` 环境变量，不要把密钥写进备份目录的明文脚本；使用组织现有的密钥管理系统。

### 8.3 恢复

```bash
sudo systemctl stop php8.2-fpm
sudo -u www-data cp /var/backups/shuheng/shuheng-2026-12-13.db /var/www/shuheng/storage/shuheng.db
sudo rm -f /var/www/shuheng/storage/shuheng.db-wal /var/www/shuheng/storage/shuheng.db-shm
sudo -u www-data rsync -a /var/backups/shuheng/uploads/ /var/www/shuheng/storage/uploads/
sudo chown -R www-data:www-data /var/www/shuheng/storage
sudo systemctl start php8.2-fpm
```

恢复后检查：登录、仪表盘、文书下载、附件上传、审计日志。建议每季度做一次完整恢复演练。

---

## 9. 升级与回滚

### 9.1 升级前

1. 阅读目标版本的提交说明与 Release Notes。
2. 备份数据库、`storage/uploads/`、主密钥。
3. 确认当前版本与目标版本的 `database/schema.sql` 差异；如涉及已有表字段变更，准备手工 SQL。
4. 选择维护窗口；SQLite 单节点部署不支持无停机滚动升级。

### 9.2 升级步骤

```bash
# 1. 备份（见上一节）

# 2. 保留运行时数据，替换代码
sudo rsync -a --delete ./php/ /var/www/shuheng/ \
  --exclude storage/ --exclude public/assets/ --exclude public/index.html

# 3. 重新构建/同步前端
cd /var/www/shuheng/frontend
npm ci && npm run build

# 4. 清 OPcache 并重载 FPM
sudo systemctl reload php8.2-fpm

# 5. 冒烟
curl -I https://shuheng.example.org/
curl -s https://shuheng.example.org/api/health
```

升级后至少抽查：管理员登录、钱包发卡与台账筛选、普通会员兑换卡密、事项钱包缴费、纲要目录与履办登记；若出现异常先查看 `storage/logs/app.log`，必要时按 9.3 回滚。

### 9.3 回滚

- 代码回滚：切回上一个发布目录或 Git 标签。
- 数据回滚：如果升级包含手工迁移，必须同时恢复升级前数据库备份；只回滚代码可能因列缺失/多余而报错。
- 回滚后 reload PHP-FPM，检查 `storage/logs/app.log` 与 `php-error.log`。

---

## 10. 运行监控与日志

| 项目 | 位置/命令 | 关注点 |
| --- | --- | --- |
| 应用日志 | `storage/logs/app.log` | 业务异常、权限拒绝、未捕获错误 |
| PHP 错误 | `storage/logs/php-error.log` | 扩展缺失、权限、内存、超时 |
| Nginx 访问/错误 | `/var/log/nginx/access.log`、`error.log` | 502、413、404 激增 |
| PHP-FPM | `systemctl status php8.2-fpm` | pool 是否运行、进程数 |
| 磁盘 | `df -h`、`du -sh storage` | SQLite/WAL、上传附件增长 |
| 备份 | `ls -lh /var/backups/shuheng` | 最近一次是否成功 |

日志轮转示例 `/etc/logrotate.d/shuheng`：

```text
/var/www/shuheng/storage/logs/*.log {
    weekly
    rotate 12
    compress
    missingok
    notifempty
    copytruncate
}
```

SQLite 监控：

```bash
sqlite3 storage/shuheng.db "PRAGMA quick_check;"
sqlite3 storage/shuheng.db "PRAGMA wal_checkpoint(TRUNCATE);"
```

> `wal_checkpoint(TRUNCATE)` 建议在低峰期执行；不要在高频写入时强制截断。

---

## 11. 故障排查

| 现象 | 常见原因 | 处理 |
| --- | --- | --- |
| 首页 500 / 白屏 | `storage` 不可写、PHP 扩展缺失、`database/schema.sql` 读取失败 | 看 `storage/logs/php-error.log`；确认 `pdo_sqlite`、`sqlite3`、`mbstring`、`openssl` 已启用 |
| 502 Bad Gateway | PHP-FPM 未启动、socket 路径不对、权限不匹配 | `systemctl status php8.2-fpm`；核对 `fastcgi_pass` 与 pool `listen` |
| 403 Forbidden | DocumentRoot 指到了项目根而不是 `public/`；`.htaccess` 未生效 | 改为 `public/`；Apache 开启 `AllowOverride All` 与 `mod_rewrite` |
| 404（除首页外全部） | Nginx 缺少 `try_files`；Apache 重写规则缺失 | 按第 5/6 节补 `try_files` 或 `.htaccess` |
| 写请求提示“安全令牌缺失” | CSRF Cookie 与 `X-CSRF` 头不一致；跨域/代理导致 Cookie 丢失 | 同域访问；检查 HTTPS、`SameSite=Lax`、反向代理是否改写 Host |
| 登录后立刻掉线 | `session.save_path` 不可写；多节点会话不共享 | 检查 PHP session 目录权限；单节点部署不要负载均衡到多台 |
| `database is locked` | 长事务、并发写入、NFS/SMB 共享盘 | 保持 `busy_timeout=5000`；避免 NFS；拆分长事务；低峰执行维护 |
| 上传失败/413 | `upload_max_filesize`、`post_max_size`、Nginx `client_max_body_size` 太小 | 三处同时调大并 reload |
| GPG 功能报错 | `gpg` 不在 PATH；FPM 用户无 home/权限 | 设置 `SHUHENG_GPG` 绝对路径；给 FPM 用户可用的 `GNUPGHOME` |
| 加密/私钥功能异常，或 `SHUHENG_KEY` 为空 | PHP-FPM 未传递环境变量，`clear_env=1` 清空了 env | 在 pool 中写 `env[SHUHENG_KEY]`，并设置 `clear_env = no`；重载 FPM |
| 前端空白/资源 404 | `public/assets/` 未同步；`base` 不是 `/`；Nginx 缓存旧 index | 重新 `npm run build`；检查 `public/index.html` 引用；清 CDN/浏览器缓存 |
| 时间差 8 小时/日期错 | 服务器时区与代码固定时区不一致 | 代码固定 `Asia/Shanghai`；如组织在其他时区，修改并测试日期边界 |
| PHP 8 启动报 `track_errors` | phpstudy/旧 `php.ini` 保留了 PHP 8 已移除的指令 | 删除 `php.ini` 中的 `track_errors` 行，重启 PHP |
| 修改代码不生效 | OPcache 未刷新 | `systemctl reload php8.2-fpm` 或重置 OPcache |

---

## 12. Windows / phpstudy 本机试运行

仅用于开发与验收，不作为生产方案。

1. 使用 PHP 8.2 NTS，启用 `pdo_sqlite`、`sqlite3`、`mbstring`、`openssl`、`fileinfo`、`curl`、`zip`、`sodium`。
2. 站点根目录指向 `php/public`，不要指向仓库根。
3. 配置 URL 重写（phpstudy 可直接用项目自带 `.htaccess`，需 Apache 开启 `mod_rewrite`）。
4. 设置环境变量后启动：

```powershell
$env:SHUHENG_KEY = "替换为 openssl rand -base64 32 的输出"
$env:SHUHENG_GPG = "C:\Program Files\GnuPG\bin\gpg.exe"
php -S 127.0.0.1:8080 -t public public/router.php
```

5. 验收完成后立即停止进程；不要长期用 `php -S` 对外服务。
6. 如果 `php -v` 报 `track_errors` 相关错误，删除 `php.ini` 中该行。

---

## 13. 容器部署要点

如果使用 Docker/Kubernetes：

- 多阶段构建：Node 阶段执行 `npm ci && npm run build`，运行阶段只保留 PHP-FPM + `public/` + `app/`。
- `storage/` 必须挂持久卷；不要放在容器可写层。
- 通过 Secret 注入 `SHUHENG_KEY`；不要写进镜像。
- 只暴露 Nginx 的 443；PHP-FPM 不对外。
- 单副本部署；SQLite 不适合多副本同时写。需要多副本时先替换数据库与共享存储方案。
- 健康检查用 `GET /`（200）或 `GET /api/me`（401），并设置足够的 `start_period`。

---

## 14. 上线检查清单

- [ ] Web 根目录指向 `public/`，项目其他目录不可直接访问
- [ ] PHP 8.2+，扩展齐全，`display_errors=Off`
- [ ] `storage/` 可写，`public/` 只读，`app.key` 权限 600
- [ ] `SHUHENG_KEY` 已通过环境变量/Secret 注入并备份
- [ ] 前端已构建，`public/index.html` 与 `public/assets/` 存在
- [ ] 数据库已初始化，种子会员数为 10
- [ ] 全部演示账号口令已修改，无用账号已停用
- [ ] HTTPS 生效，HSTS/安全响应头已配置
- [ ] 登录、提案、表决、文书上传、附件下载、审计日志各走一遍
- [ ] 数据库、上传目录、主密钥备份任务已配置并验证
- [ ] 日志轮转、磁盘监控、FPM 进程监控已配置
- [ ] 升级/回滚步骤已演练，上一版本代码与数据库备份可取得

---

## 15. 相关文档

- 使用、业务、接口与数据模型：[`manual.tex`](manual.tex) / GitHub Releases 中的 PHP 手册 PDF
- 架构图：[`architecture.png`](architecture.png)
- 仓库总览：[`../../README.md`](../../README.md)
- ASP.NET 版部署手册：[`../../aspnet/tex/shuheng-manual.tex`](../../aspnet/tex/shuheng-manual.tex)


