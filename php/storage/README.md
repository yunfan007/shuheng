# storage

运行时目录，不纳入版本库的具体数据：

- `shuheng.db`：SQLite 数据库，首次访问自动创建并种子化；
- `logs/`：应用与 PHP 错误日志；
- `uploads/`：文书与事项附件；
- `tmp/`：GPG 临时钥匙环；
- `app.key`：未设置 `SHUHENG_KEY` 时自动生成的主密钥。

部署时请确保 Web 进程对该目录及其子目录有写权限，并禁止 Web 直接访问本目录。
