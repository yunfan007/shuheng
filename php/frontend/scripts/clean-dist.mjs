// 构建前只清理前端产物，保留 public/index.php、router.php、.htaccess 等后端入口。
import { rmSync, existsSync } from 'node:fs'
import { resolve, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const publicDir = resolve(here, '../../public')
for (const target of ['assets', 'index.html']) {
  const path = resolve(publicDir, target)
  if (existsSync(path)) rmSync(path, { recursive: true, force: true })
}
