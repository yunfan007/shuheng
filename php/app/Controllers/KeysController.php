<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Response;
use Shuheng\Support;

/**
 * OpenPGP 身份密钥。公钥用于验签与对外公布；私钥以 AES-256-GCM 加密寄存，
 * 仅在本人发起的一次性质询签名时于临时 GNUPGHOME 中解密使用，不落地明文。
 * 依赖本机 GnuPG（gpg）；缺少时给出明确配置提示，而不是静默失败。
 */
final class KeysController extends Controller
{
    public function mine(): Response
    {
        $member = $this->app->requireMember();
        $keys = Db::all(
            "SELECT id, key_type, fingerprint, key_id, algorithm, created_at, updated_at FROM gpg_keys
             WHERE owner_type = 'Member' AND owner_id = ? ORDER BY id DESC",
            [$member['id']]
        );
        foreach ($keys as &$key) $key['keyType'] = $key['key_type'];
        return $this->ok($keys);
    }

    private const MAX_ARMORED_KEY_LENGTH = 200000;

    public function publicKey(): Response
    {
        $member = $this->app->requireMember();
        $armored = trim((string) $this->app->request->input('armoredKey', ''));
        if ($armored === '') throw new DomainException('公钥内容不可为空。');
        if (strlen($armored) > self::MAX_ARMORED_KEY_LENGTH) throw new DomainException('公钥内容过大。');
        $info = $this->inspect($armored, 'PUBLIC KEY BLOCK');
        // 与 ASP.NET 对齐：已寄存配套私钥时不允许换成另一把公钥，否则密钥对会失配。
        $storedPrivate = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Private'", [$member['id']]);
        if ($storedPrivate && strtoupper((string) $storedPrivate['fingerprint']) !== strtoupper($info['fingerprint'])) {
            throw new DomainException('已寄存其他公钥之私钥，请先删除旧私钥，再更换公钥。');
        }
        $existing = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Public'", [$member['id']]);
        $now = Support::now();
        if ($existing) {
            Db::update('gpg_keys', ['key_data' => $armored, 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now], 'id = ?', [$existing['id']]);
        } else {
            Db::insert('gpg_keys', ['owner_type' => 'Member', 'owner_id' => $member['id'], 'key_type' => 'Public', 'key_data' => $armored, 'encrypted_key_data' => '', 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now, 'created_at' => $now]);
        }
        $this->app->audit('登记公钥', 'key', $info['fingerprint']);
        return $this->ok(['fingerprint' => $info['fingerprint'], 'keyId' => $info['key_id']]);
    }

    public function privateKey(): Response
    {
        $member = $this->app->requireMember();
        $armored = trim((string) $this->app->request->input('armoredKey', ''));
        $passphrase = (string) $this->app->request->input('passphrase', '');
        if ($armored === '') throw new DomainException('私钥内容不可为空。');
        if (strlen($armored) > self::MAX_ARMORED_KEY_LENGTH) throw new DomainException('私钥内容过大。');
        $info = $this->inspect($armored, 'PRIVATE KEY BLOCK');
        $public = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Public'", [$member['id']]);
        if (!$public) throw new DomainException('请先登记与私钥配套之公钥，再寄存私钥。');
        if (strtoupper($public['fingerprint']) !== strtoupper($info['fingerprint'])) {
            throw new DomainException('私钥与已登记公钥不配套（指纹不一致），请核对后重试。');
        }
        $encrypted = $this->encrypt($armored, $passphrase);
        $existing = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Private'", [$member['id']]);
        $now = Support::now();
        if ($existing) {
            Db::update('gpg_keys', ['encrypted_key_data' => $encrypted, 'key_data' => '', 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now], 'id = ?', [$existing['id']]);
        } else {
            Db::insert('gpg_keys', ['owner_type' => 'Member', 'owner_id' => $member['id'], 'key_type' => 'Private', 'key_data' => '', 'encrypted_key_data' => $encrypted, 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now, 'created_at' => $now]);
        }
        $this->app->audit('寄存私钥', 'key', $info['fingerprint']);
        return $this->ok(['fingerprint' => $info['fingerprint']]);
    }

    public function orgKey(string $id): Response
    {
        $this->app->requireAdmin();
        $org = $this->requireOrg((int) $id);
        $armored = trim((string) $this->app->request->input('armoredKey', ''));
        if ($armored === '') throw new DomainException('公钥内容不可为空。');
        if (strlen($armored) > self::MAX_ARMORED_KEY_LENGTH) throw new DomainException('公钥内容过大。');
        $info = $this->inspect($armored, 'PUBLIC KEY BLOCK');
        $existing = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'OrgUnit' AND owner_id = ? AND key_type = 'Public'", [$org['id']]);
        $now = Support::now();
        if ($existing) {
            Db::update('gpg_keys', ['key_data' => $armored, 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now], 'id = ?', [$existing['id']]);
        } else {
            Db::insert('gpg_keys', ['owner_type' => 'OrgUnit', 'owner_id' => $org['id'], 'key_type' => 'Public', 'key_data' => $armored, 'encrypted_key_data' => '', 'fingerprint' => $info['fingerprint'], 'key_id' => $info['key_id'], 'algorithm' => $info['algorithm'], 'updated_at' => $now, 'created_at' => $now]);
        }
        return $this->ok(['fingerprint' => $info['fingerprint']]);
    }

    /**
     * 读取机关已登记的公钥元数据。
     * 只返回编号、指纹、Key ID 与算法，不暴露私钥或任何加密材料。
     */
    public function orgKeys(string $id): Response
    {
        $this->app->requireMember();
        $org = $this->requireOrg((int) $id);
        $keys = Db::all(
            "SELECT id, fingerprint, key_id, algorithm FROM gpg_keys
             WHERE owner_type = 'OrgUnit' AND owner_id = ? AND key_type = 'Public' ORDER BY id DESC",
            [$org['id']]
        );
        return $this->ok($keys);
    }

    public function destroy(string $id): Response
    {
        $member = $this->app->requireMember();
        $key = $this->find('gpg_keys', (int) $id, '密钥不存在。');
        $isOwner = $key['owner_type'] === 'Member' && (int) $key['owner_id'] === (int) $member['id'];
        if (!$isOwner && !Auth::isAdmin((int) $member['id'])) throw new \Shuheng\ForbiddenException('无权删除该密钥。');
        if ($key['key_type'] === 'Public' && $key['owner_type'] === 'Member'
            && Db::exists('gpg_keys', "owner_type = 'Member' AND owner_id = ? AND key_type = 'Private'", [$key['owner_id']])) {
            throw new DomainException('请先删除配套私钥，再删除公钥。');
        }
        Db::delete('gpg_keys', 'id = ?', [$key['id']]);
        return $this->ok(['ok' => true]);
    }

    public function challenge(): Response
    {
        $member = $this->app->requireMember();
        $value = bin2hex(random_bytes(32));
        $expires = Support::afterMinutes(10);
        $id = Db::insert('challenges', ['member_id' => $member['id'], 'purpose' => 'GpgProof', 'value' => $value, 'expires_at' => $expires, 'consumed_at' => '', 'created_at' => Support::now()]);
        return $this->ok(['id' => $id, 'value' => $value, 'expiresAt' => $expires], 201);
    }

    public function sign(): Response
    {
        $member = $this->app->requireMember();
        $payload = (string) $this->app->request->input('payload', '');
        $passphrase = (string) $this->app->request->input('passphrase', '');
        if ($payload === '') throw new DomainException('待签名内容不能为空。');
        if (mb_strlen($payload) > 20000) throw new DomainException('待签内容不应超过二万字符。');
        $private = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Private'", [$member['id']]);
        if (!$private) throw new DomainException('尚未寄存私钥。');
        $armored = $this->decrypt((string) $private['encrypted_key_data']);
        $signature = $this->detachSign($armored, $passphrase, $payload);
        return $this->ok(['signature' => $signature]);
    }

    public function verify(): Response
    {
        $member = $this->app->requireMember();
        $challengeId = Support::int($this->app->request->input('challengeId', 0));
        $signature = trim((string) $this->app->request->input('signature', ''));
        $challenge = $this->find('challenges', $challengeId, '质询不存在。');
        if ((int) $challenge['member_id'] !== (int) $member['id'] || $challenge['purpose'] !== 'GpgProof') throw new \Shuheng\ForbiddenException('无权使用该质询。');
        if ($challenge['consumed_at'] !== '' || $challenge['expires_at'] < Support::now()) throw new DomainException('质询已使用或已过期。');
        $public = Db::one("SELECT * FROM gpg_keys WHERE owner_type = 'Member' AND owner_id = ? AND key_type = 'Public'", [$member['id']]);
        if (!$public) throw new DomainException('请先登记公钥。');
        $ok = $this->verifySignature((string) $public['key_data'], $signature, (string) $challenge['value']);
        if (!$ok) throw new DomainException('签名校验失败。');
        Db::update('challenges', ['consumed_at' => Support::now()], 'id = ?', [$challenge['id']]);
        return $this->ok(['ok' => true]);
    }

    private function inspect(string $armored, string $marker): array
    {
        if (!str_contains($armored, '-----BEGIN PGP ' . $marker . '-----')) throw new DomainException('不是有效的 PGP 密钥块。');
        $dir = $this->tempHome();
        try {
            $file = $dir . '/key.asc';
            file_put_contents($file, $armored);
            $result = $this->gpg($dir, ['--batch', '--with-colons', '--import-options', 'show-only', '--import', $file]);
            if ($result['code'] !== 0 && !str_contains($result['out'], 'fpr')) {
                throw new DomainException('GnuPG 无法解析该密钥：' . mb_substr(trim($result['err']), 0, 200));
            }
            $fingerprint = '';
            $algo = '';
            foreach (explode("\n", $result['out']) as $line) {
                $cols = explode(':', $line);
                if (($cols[0] ?? '') === 'fpr' && $fingerprint === '') $fingerprint = strtoupper(trim($cols[9] ?? ''));
                if (($cols[0] ?? '') === 'pub' && $algo === '') $algo = trim($cols[3] ?? '');
            }
            if ($fingerprint === '') throw new DomainException('未能从密钥中解析出指纹。');
            return ['fingerprint' => $fingerprint, 'key_id' => substr($fingerprint, -16), 'algorithm' => $algo];
        } finally {
            // 无论解析成功、失败还是 GnuPG 启动异常，都清理临时钥匙环与其中的密钥材料。
            $this->removeDir($dir);
        }
    }

    private function detachSign(string $privateArmored, string $passphrase, string $payload): string
    {
        $dir = $this->tempHome();
        try {
            $keyFile = $dir . '/private.asc';
            $payloadFile = $dir . '/payload.txt';
            $sigFile = $dir . '/payload.sig';
            file_put_contents($keyFile, $privateArmored);
            file_put_contents($payloadFile, $payload);
            $import = $this->gpg($dir, ['--batch', '--import', $keyFile]);
            if ($import['code'] !== 0) throw new DomainException('私钥导入临时钥匙环失败。');
            $args = ['--batch', '--yes', '--pinentry-mode', 'loopback'];
            if ($passphrase !== '') $args[] = '--passphrase';
            if ($passphrase !== '') $args[] = $passphrase;
            array_push($args, '--armor', '--detach-sign', '--output', $sigFile, $payloadFile);
            $sign = $this->gpg($dir, $args);
            $signature = is_file($sigFile) ? (string) file_get_contents($sigFile) : '';
            if ($sign['code'] !== 0 || $signature === '') throw new DomainException('签名失败，请检查私钥口令。');
            return $signature;
        } finally {
            $this->removeDir($dir);
        }
    }

    private function verifySignature(string $publicArmored, string $signature, string $payload): bool
    {
        if (!str_contains($signature, '-----BEGIN PGP SIGNATURE-----')) return false;
        $dir = $this->tempHome();
        try {
            file_put_contents($dir . '/public.asc', $publicArmored);
            file_put_contents($dir . '/payload.txt', $payload);
            file_put_contents($dir . '/payload.sig', $signature);
            $import = $this->gpg($dir, ['--batch', '--import', $dir . '/public.asc']);
            if ($import['code'] !== 0) return false;
            $verify = $this->gpg($dir, ['--batch', '--verify', $dir . '/payload.sig', $dir . '/payload.txt']);
            return $verify['code'] === 0;
        } finally {
            $this->removeDir($dir);
        }
    }

    private function gpg(string $home, array $args): array
    {
        $binary = getenv('SHUHENG_GPG') ?: 'gpg';
        $cmd = array_merge([$binary, '--homedir', $home, '--no-tty', '--status-fd', '1'], $args);
        $descriptors = [1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $process = @proc_open($cmd, $descriptors, $pipes);
        if (!is_resource($process)) throw new DomainException('无法启动 GnuPG，请确认已安装 gpg 并加入 PATH。');
        $out = stream_get_contents($pipes[1]); fclose($pipes[1]);
        $err = stream_get_contents($pipes[2]); fclose($pipes[2]);
        $code = proc_close($process);
        return ['code' => $code, 'out' => $out, 'err' => $err];
    }

    private function tempHome(): string
    {
        $dir = SHUHENG_STORAGE . '/tmp/gpg-' . bin2hex(random_bytes(8));
        if (!mkdir($dir, 0700, true) && !is_dir($dir)) throw new DomainException('无法创建临时钥匙环目录。');
        @chmod($dir, 0700);
        return $dir;
    }

    private function removeDir(string $dir): void
    {
        if (!is_dir($dir) || is_link($dir)) return;
        // GnuPG 会在临时钥匙环下创建 private-keys-v1.d 等子目录，必须递归清理；
        // 原实现只删顶层文件，rmdir 失败会让导入过的私钥材料残留在存储目录中。
        $entries = @scandir($dir);
        foreach ($entries ?: [] as $entry) {
            if ($entry === '.' || $entry === '..') continue;
            $path = $dir . DIRECTORY_SEPARATOR . $entry;
            if (is_dir($path) && !is_link($path)) $this->removeDir($path);
            else @unlink($path);
        }
        @rmdir($dir);
    }

    private function encrypt(string $plain, string $passphrase): string
    {
        $key = $this->dataKey();
        $nonce = random_bytes(12);
        $tag = '';
        $cipher = openssl_encrypt($passphrase . "\0" . $plain, 'aes-256-gcm', $key, OPENSSL_RAW_DATA, $nonce, $tag);
        if ($cipher === false) throw new DomainException('私钥加密失败。');
        return base64_encode($nonce . $tag . $cipher);
    }

    private function decrypt(string $payload): string
    {
        $raw = base64_decode($payload, true);
        if ($raw === false || strlen($raw) < 29) throw new DomainException('私钥寄存数据损坏。');
        $nonce = substr($raw, 0, 12); $tag = substr($raw, 12, 16); $cipher = substr($raw, 28);
        $plain = openssl_decrypt($cipher, 'aes-256-gcm', $this->dataKey(), OPENSSL_RAW_DATA, $nonce, $tag);
        if ($plain === false || !str_contains($plain, "\0")) throw new DomainException('私钥解密失败，主密钥可能已更换。');
        [, $armored] = explode("\0", $plain, 2);
        return $armored;
    }

    private function dataKey(): string
    {
        $raw = base64_decode((string) SHUHENG_KEY, true);
        if ($raw === false || strlen($raw) !== 32) throw new DomainException('SHUHENG_KEY 未配置为 32 字节 base64 主密钥。');
        return $raw;
    }
}
