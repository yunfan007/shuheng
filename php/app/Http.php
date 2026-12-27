<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 请求对象。CLI 测试可直接构造，不依赖 Web 服务器。
 */
final class Request
{
    public function __construct(
        public string $method,
        public string $path,
        public array $query = [],
        public array $body = [],
        public array $cookies = [],
        public array $headers = [],
        public array $files = [],
    ) {
        $this->method = strtoupper($method);
        $this->path = '/' . trim(parse_url($path, PHP_URL_PATH) ?: '/', '/');
        if ($this->path === '//') $this->path = '/';
    }

    public static function fromGlobals(): self
    {
        $raw = file_get_contents('php://input') ?: '';
        $body = $_POST;
        $contentType = $_SERVER['CONTENT_TYPE'] ?? '';
        if (str_contains($contentType, 'application/json') && $raw !== '') {
            $decoded = json_decode($raw, true);
            if (is_array($decoded)) $body = $decoded;
        }
        $headers = [];
        foreach ($_SERVER as $key => $value) {
            if (str_starts_with($key, 'HTTP_')) {
                $headers[strtolower(str_replace('_', '-', substr($key, 5)))] = $value;
            }
        }
        if (isset($_SERVER['CONTENT_TYPE'])) $headers['content-type'] = $_SERVER['CONTENT_TYPE'];
        return new self(
            $_SERVER['REQUEST_METHOD'] ?? 'GET',
            $_SERVER['REQUEST_URI'] ?? '/',
            $_GET,
            $body,
            $_COOKIE,
            $headers,
            $_FILES
        );
    }

    public function input(string $key, mixed $default = null): mixed
    {
        return $this->body[$key] ?? $this->query[$key] ?? $default;
    }

    public function query(string $key, mixed $default = null): mixed
    {
        return $this->query[$key] ?? $default;
    }

    public function header(string $name): string
    {
        return (string) ($this->headers[strtolower($name)] ?? '');
    }

    public function bool(string $key, bool $default = false): bool
    {
        $value = $this->input($key, null);
        return $value === null ? $default : Support::bool($value);
    }

    public function int(string $key, int $default = 0): int
    {
        return Support::int($this->input($key, null), $default);
    }
}

/**
 * 响应对象。body 为数组时输出 JSON，为字符串时按 text/html 输出，文件下载走 file()。
 */
final class Response
{
    public function __construct(
        public int $status = 200,
        public mixed $body = null,
        public array $headers = [],
        public array $cookies = [],
    ) {}

    public static function json(mixed $data, int $status = 200): self
    {
        return new self($status, $data, ['Content-Type' => 'application/json; charset=utf-8']);
    }

    public static function text(string $text, int $status = 200, string $type = 'text/plain; charset=utf-8'): self
    {
        return new self($status, $text, ['Content-Type' => $type]);
    }

    public static function html(string $html, int $status = 200): self
    {
        return new self($status, $html, ['Content-Type' => 'text/html; charset=utf-8']);
    }

    public static function file(string $path, string $downloadName, string $mime = 'application/octet-stream'): self
    {
        $response = new self(200, $path, [
            'Content-Type' => $mime,
            'Content-Length' => (string) filesize($path),
            'Content-Disposition' => 'attachment; filename="' . rawurlencode($downloadName) . '"',
        ]);
        return $response;
    }

    public function cookie(string $name, string $value, int $expires = 0, bool $httpOnly = true, string $sameSite = 'Lax'): self
    {
        $this->cookies[] = compact('name', 'value', 'expires', 'httpOnly', 'sameSite');
        return $this;
    }

    public function header(string $name, string $value): self
    {
        $this->headers[$name] = $value;
        return $this;
    }

    public function send(bool $sendBody = true): void
    {
        if (!headers_sent()) {
            http_response_code($this->status);
            // 基础安全响应头：禁止 MIME 嗅探、限制框架嵌套、避免 Referer 泄露内部路径。
            header('X-Content-Type-Options: nosniff');
            header('X-Frame-Options: SAMEORIGIN');
            header('Referrer-Policy: same-origin');
            header('Permissions-Policy: geolocation=(), microphone=(), camera=()');
            foreach ($this->headers as $name => $value) header("{$name}: {$value}");
            foreach ($this->cookies as $cookie) {
                setcookie($cookie['name'], $cookie['value'], [
                    'expires' => $cookie['expires'] ?: 0,
                    'path' => '/',
                    'secure' => !empty($_SERVER['HTTPS']) && $_SERVER['HTTPS'] !== 'off',
                    'httponly' => $cookie['httpOnly'],
                    'samesite' => $cookie['sameSite'],
                ]);
            }
        }
        // HEAD 只返回与 GET 相同的响应头，不应发送响应体。
        if (!$sendBody) return;
        if (is_array($this->body)) {
            echo json_encode(Support::camelize($this->body), JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
        } elseif (is_string($this->body) && isset($this->headers['Content-Disposition'])) {
            readfile($this->body);
        } else {
            echo (string) $this->body;
        }
    }
}

/**
 * 应用入口：会话、CSRF、路由、异常映射与静态文件回退。
 */
final class App
{
    public static ?self $current = null;
    public Request $request;
    public ?array $member = null;
    public ?string $csrf = null;

    public function __construct(?Request $request = null)
    {
        if ($request) $this->request = $request;
        self::$current = $this;
    }

    public function handle(?Request $request = null): Response
    {
        $this->request = $request ?? Request::fromGlobals();
        $path = $this->request->path;

        try {
            $this->startSession();
            $this->member = Auth::member();
            $this->csrf = $this->ensureCsrf();

            if (str_starts_with($path, '/api')) {
                $this->verifyCsrf();
                $this->guardAccess($path);
                return $this->dispatch($path);
            }

            return $this->serveStatic($path);
        } catch (DomainException $e) {
            return $this->problem(400, '请求不符合规则', $e->getMessage());
        } catch (UnauthorizedException $e) {
            return $this->problem(401, '请先登录', $e->getMessage());
        } catch (ForbiddenException $e) {
            return $this->problem(403, '无权办理', $e->getMessage());
        } catch (NotFoundException $e) {
            return $this->problem(404, '对象不存在', $e->getMessage());
        } catch (RateLimitException $e) {
            $response = $this->problem(429, '请求过于频繁', $e->getMessage());
            $response->headers['Retry-After'] = (string) max(1, $e->retryAfter);
            return $response;
        } catch (\Throwable $e) {
            $this->logError($e);
            return $this->problem(500, '服务器内部错误', '服务器内部错误，请稍后重试或联系管理员。');
        }
    }

    public function run(): void
    {
        $this->handle()->send($this->request->method !== 'HEAD');
    }

    private function startSession(): void
    {
        if (session_status() === PHP_SESSION_ACTIVE) return;
        // 只接受应用生成的会话 ID，避免攻击者把自有 ID 塞进 Cookie 造成会话固定。
        ini_set('session.use_strict_mode', '1');
        ini_set('session.use_only_cookies', '1');
        ini_set('session.use_trans_sid', '0');
        $sessionDir = SHUHENG_STORAGE . '/sessions';
        if (!is_dir($sessionDir) && !@mkdir($sessionDir, 0700, true) && !is_dir($sessionDir)) {
            throw new \RuntimeException('无法创建会话目录。');
        }
        ini_set('session.save_path', $sessionDir);
        session_name('shuheng_sid');
        $sid = $this->request->cookies['shuheng_sid'] ?? '';
        // 没有有效会话 Cookie 时必须显式创建全新 SID，不能依赖 session_id('')；
        // 某些 SAPI 下空值不会清掉残留 ID，会把上一个访客的会话错误地交给新访客。
        session_id($sid && preg_match('/^[A-Za-z0-9]{16,128}$/', $sid) ? $sid : session_create_id());
        session_set_cookie_params([
            'lifetime' => 0, 'path' => '/',
            'secure' => !empty($_SERVER['HTTPS']) && $_SERVER['HTTPS'] !== 'off',
            'httponly' => true, 'samesite' => 'Lax',
        ]);
        @session_start();
    }

    private function ensureCsrf(): string
    {
        $token = $this->request->cookies['shuheng_csrf'] ?? '';
        if (!preg_match('/^[a-f0-9]{48}$/', $token)) $token = Support::randomToken(24);
        return $token;
    }

    private function verifyCsrf(): void
    {
        $method = $this->request->method;
        $path = $this->request->path;
        $exempt = in_array($path, ['/api/auth/login', '/api/auth/logout'], true);
        if (in_array($method, ['GET', 'HEAD', 'OPTIONS', 'TRACE'], true) || $exempt) return;
        $header = $this->request->header('x-csrf');
        $cookie = $this->request->cookies['shuheng_csrf'] ?? '';
        if ($header === '' || $cookie === '' || !hash_equals($cookie, $header)) {
            throw new DomainException('安全令牌缺失或不匹配，请刷新页面后重试。');
        }
    }

    private function guardAccess(string $path): void
    {
        if (!$this->member) return;
        $allow = static fn (array $prefixes): bool => array_reduce(
            $prefixes,
            fn (bool $carry, string $prefix) => $carry || str_starts_with($path, $prefix),
            false
        );
        if ($this->member['status'] === 'Pending' && !$allow(['/api/auth', '/api/applications'])) {
            throw new UnauthorizedException('入会申请审批中，仅可查看申请进度。');
        }
        if ($this->member['status'] === 'Banned' && !$allow(['/api/auth', '/api/applications', '/api/discipline', '/api/notifications', '/api/dashboard'])) {
            throw new UnauthorizedException('账号处于封禁待表决状态，仅可查看通知与提起申诉。');
        }
        if (!empty($this->member['force_password_change'])
            && !in_array($path, ['/api/auth/me', '/api/auth/change-password', '/api/auth/logout'], true)) {
            throw new UnauthorizedException('请先修改初始口令，再使用其他功能。');
        }
    }

    public function dispatch(string $path): Response
    {
        $path = '/' . trim(substr($path, 4), '/');
        if ($path === '/') $path = '/';
        $routes = require SHUHENG_ROOT . '/app/routes.php';
        // HEAD 按 GET 路由匹配，响应体在 send() 阶段统一丢弃。
        $requestMethod = $this->request->method === 'HEAD' ? 'GET' : $this->request->method;
        foreach ($routes as $route) {
            [$method, $pattern, $handler] = $route;
            if ($method !== '*' && $method !== $requestMethod) continue;
            $regex = '#^' . preg_replace('#\{[a-zA-Z_]+\}#', '([^/]+)', $pattern) . '$#';
            if (!preg_match($regex, $path, $matches)) continue;
            array_shift($matches);
            [$class, $action] = $handler;
            $controller = new $class($this);
            $response = $controller->{$action}(...$matches);
            if (!$response instanceof Response) $response = Response::json($response);
            return $this->withSecurityCookies($response);
        }
        return $this->problem(404, '接口不存在', '接口不存在。');
    }

    private function withSecurityCookies(Response $response): Response
    {
        // API 含有会话、卡密、电子票据等个人信息，代理和浏览器均不得复用响应。
        if (str_starts_with($this->request->path, '/api/')) $response->header('Cache-Control', 'no-store');
        if ($this->csrf) $response->cookie('shuheng_csrf', $this->csrf, time() + 7 * 86400, false);
        // 会话 Cookie 由 session_start() 按 session_set_cookie_params() 统一下发，
        // 这里不再重复 setcookie，避免同一响应出现两条 shuheng_sid。
        return $this->withSecurityHeaders($response);
    }

    private function withSecurityHeaders(Response $response): Response
    {
        $response->header('X-Content-Type-Options', 'nosniff');
        $response->header('X-Frame-Options', 'SAMEORIGIN');
        $response->header('Referrer-Policy', 'same-origin');
        $response->header('Permissions-Policy', 'geolocation=(), microphone=(), camera=()');
        return $response;
    }

    private function problem(int $status, string $title, string $detail): Response
    {
        return $this->withSecurityCookies(Response::json([
            'type' => 'about:blank', 'title' => $title, 'status' => $status, 'detail' => $detail,
        ], $status));
    }

    private function serveStatic(string $path): Response
    {
        $public = SHUHENG_ROOT . '/public';
        $root = realpath($public);
        $candidate = realpath($public . $path);
        // 必须带目录分隔符比较，否则 /public 与同级的 /public-backup 会被误判为同一目录。
        if ($candidate && $root && str_starts_with($candidate, $root . DIRECTORY_SEPARATOR) && is_file($candidate)) {
            $mime = Support::detectMime($candidate);
            $mtime = (int) filemtime($candidate);
            $size = (int) filesize($candidate);
            $etag = '"' . sha1($mtime . '-' . $size) . '"';
            $isHashedAsset = str_starts_with($path, '/assets/');
            $cacheControl = $isHashedAsset
                ? 'public, max-age=31536000, immutable'
                : 'no-cache, no-store';

            // 带哈希的静态资源可用 ETag 做条件请求；命中时直接 304，
            // 既省流量，也避免每次回源都把整份 JS 读进内存。
            if (trim($this->request->header('if-none-match')) === $etag) {
                $notModified = new Response(304, '', [
                    'ETag' => $etag,
                    'Cache-Control' => $cacheControl,
                ]);
                return $this->withSecurityHeaders($notModified);
            }

            $response = new Response(200, $this->request->method === 'HEAD' ? '' : file_get_contents($candidate), [
                'Content-Type' => $mime,
                'Content-Length' => (string) $size,
                'ETag' => $etag,
                'Last-Modified' => gmdate('D, d M Y H:i:s', $mtime) . ' GMT',
                'Cache-Control' => $cacheControl,
            ]);
            // 静态资源不写会话 Cookie，避免 CDN/浏览器缓存被 Set-Cookie 破坏；
            // 但 index.html 例外——首次访问必须落下 CSRF Cookie，后续写请求才能通过校验。
            if (!$isHashedAsset && basename($candidate) === 'index.html') {
                return $this->withSecurityCookies($response);
            }
            return $this->withSecurityHeaders($response);
        }

        $index = $public . '/index.html';
        if (!is_file($index)) {
            return Response::text('前端尚未构建：请在 php/frontend 执行 npm ci && npm run build。', 503);
        }
        $response = Response::html(file_get_contents($index));
        $response->header('Cache-Control', 'no-cache, no-store');
        return $this->withSecurityCookies($response);
    }

    private function logError(\Throwable $e): void
    {
        $dir = SHUHENG_STORAGE . '/logs';
        if (!is_dir($dir) && !@mkdir($dir, 0775, true) && !is_dir($dir)) return;
        @file_put_contents($dir . '/app.log', sprintf(
            "[%s] %s: %s in %s:%d\n%s\n",
            Support::now(), get_class($e), $e->getMessage(), $e->getFile(), $e->getLine(), $e->getTraceAsString()
        ), FILE_APPEND);
    }

    public function requireMember(): array
    {
        if (!$this->member) throw new UnauthorizedException('请先登录。');
        return $this->member;
    }

    public function requireAdmin(): array
    {
        $member = $this->requireMember();
        if ($member['status'] !== 'Active') throw new ForbiddenException('停权或封禁期间不得行使管理职权。');
        if (!Auth::isAdmin((int) $member['id'])) throw new ForbiddenException('此操作须由管理员办理。');
        return $member;
    }

    public function requireFounder(): array
    {
        $member = $this->requireMember();
        if ($member['status'] !== 'Active') throw new ForbiddenException('停权或封禁期间不得行使会长职权。');
        if (!Auth::isFounder((int) $member['id'])) throw new ForbiddenException('此操作依纲要属会长职权。');
        return $member;
    }

    public function requireOversight(): array
    {
        $member = $this->requireMember();
        if ($member['status'] !== 'Active') throw new ForbiddenException('停权或封禁期间不得行使监督职权。');
        if (!Auth::isOversight((int) $member['id'])) throw new ForbiddenException('此操作须由管理员、审计员或常务机构成员办理。');
        return $member;
    }

    public function requireManage(int $orgUnitId): array
    {
        $member = $this->requireMember();
        if (!Auth::canManage((int) $member['id'], $orgUnitId)) throw new ForbiddenException('超出您的管辖范围。');
        return $member;
    }

    public function audit(string $action, string $category, string $detail = '', ?int $memberId = null): void
    {
        Db::insert('audit_logs', [
            'member_id' => $memberId ?? ($this->member['id'] ?? null),
            'action' => $action, 'category' => $category, 'detail' => $detail,
            'ip_address' => Support::clientIp(), 'user_agent' => Support::userAgent(),
            'created_at' => Support::now(),
        ]);
    }

    public function notify(int $memberId, string $title, string $content, string $type = 'System', string $relatedType = '', ?int $relatedId = null): void
    {
        Db::insert('notifications', [
            'member_id' => $memberId, 'title' => $title, 'content' => $content,
            'type' => $type, 'related_type' => $relatedType, 'related_id' => $relatedId,
            'is_read' => 0, 'created_at' => Support::now(),
        ]);
    }

    public function notifyOrgAdmins(int $orgUnitId, string $title, string $content, string $type = 'System', string $relatedType = '', ?int $relatedId = null): void
    {
        $now = Support::now();
        Db::run("INSERT INTO notifications(member_id, title, content, type, related_type, related_id, is_read, created_at)
             SELECT DISTINCT a.member_id, ?, ?, ?, ?, ?, 0, ? FROM appointments a JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             JOIN org_units u ON u.id = a.org_unit_id AND u.is_active = 1
             WHERE a.org_unit_id = ? AND a.revoked_at IS NULL AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) AND r.is_administrative = 1",
            [$title, $content, $type, $relatedType, $relatedId, $now, $orgUnitId, $now, $now]);
    }
}
