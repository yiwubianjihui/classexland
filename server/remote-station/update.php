<?php
declare(strict_types=1);

/**
 * 插件更新清单端点。
 *
 * GET /remote/update.php?device=<设备名>&current=<版本>&channel=stable&pluginId=yibianhui.classexland
 * Authorization: Bearer <token>
 *
 * 响应正文由 X-ClassExland-Signature 签名，签名输入与 echo 的字节完全一致。
 * downloadPath 是站点根目录相对路径，客户端应优先拼接当前 ActiveServerUrl。
 */
require __DIR__ . '/lib.php';
cx_boot();

function cx_update_version_ok(string $version): bool
{
    return preg_match('/^\d+\.\d+\.\d+(?:\.\d+)?$/', $version) === 1;
}

/** 三/四段版本按数值比较，缺省段补 0，与清单生成器一致。 */
function cx_update_version_key(string $version): array
{
    $parts = array_map('intval', explode('.', $version));
    return array_pad($parts, 4, 0);
}

function cx_update_version_compare(string $left, string $right): int
{
    $a = cx_update_version_key($left);
    $b = cx_update_version_key($right);
    for ($i = 0; $i < 4; $i++) {
        if ($a[$i] < $b[$i]) return -1;
        if ($a[$i] > $b[$i]) return 1;
    }
    return 0;
}

function cx_update_query(string $key, string $default = ''): string
{
    $value = $_GET[$key] ?? $default;
    return is_string($value) ? $value : $default;
}

function cx_update_device_ok(string $device): bool
{
    return preg_match('/^.{1,40}$/us', $device) === 1 && cx_device_name_ok($device);
}

function cx_update_url_ok(string $url): bool
{
    $parts = parse_url($url);
    return is_array($parts)
        && ($parts['scheme'] ?? '') === 'https'
        && !empty($parts['host'])
        && empty($parts['user'])
        && empty($parts['pass'])
        && empty($parts['query'])
        && empty($parts['fragment']);
}

function cx_update_published_at_ok(string $value): bool
{
    if (!preg_match('/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$/', $value)) {
        return false;
    }
    try {
        new DateTimeImmutable(str_replace('Z', '+00:00', $value));
        return true;
    } catch (Throwable $ex) {
        return false;
    }
}

function cx_update_cohort_ok($cohort): bool
{
    if ($cohort === 'all') return true;
    if (!is_array($cohort) || $cohort === []) return false;
    $seen = [];
    foreach ($cohort as $device) {
        if (!is_string($device) || !cx_update_device_ok($device) || isset($seen[$device])) return false;
        $seen[$device] = true;
    }
    return true;
}

function cx_update_cohort_allowed($cohort, string $device): bool
{
    return $cohort === 'all' || (is_array($cohort) && in_array($device, $cohort, true));
}

/** 校验单版元数据；路径必须与不可变静态目录约定完全一致。 */
function cx_update_release_ok($entry, string $version): bool
{
    if (!is_array($entry) || ($entry['version'] ?? $version) !== $version) return false;
    $path = $entry['downloadPath'] ?? '';
    $url = $entry['downloadUrl'] ?? '';
    $hash = $entry['sha256'] ?? '';
    $size = $entry['size'] ?? null;
    $releaseUrl = $entry['releaseUrl'] ?? '';
    $publishedAt = $entry['publishedAt'] ?? '';
    $minimum = $entry['minSupportedVersion'] ?? '';
    $cohort = $entry['cohort'] ?? 'all';
    if (!is_string($path) || !preg_match(
        '~^/remote/downloads/classexland/' . preg_quote($version, '~') . '/ClassExland\.cipx$~',
        $path
    )) return false;
    if (!is_string($url) || !cx_update_url_ok($url)) return false;
    $urlParts = parse_url($url);
    if (!is_array($urlParts) || ($urlParts['path'] ?? '') !== $path) return false;
    if (!is_string($hash) || preg_match('/^[a-f0-9]{64}$/', $hash) !== 1) return false;
    if (!is_int($size) || $size <= 0) return false;
    if (!is_string($releaseUrl) || ($releaseUrl !== '' && !cx_update_url_ok($releaseUrl))) return false;
    if (!is_string($publishedAt) || !cx_update_published_at_ok($publishedAt)) return false;
    if (!is_string($minimum) || !cx_update_version_ok($minimum)
        || cx_update_version_compare($minimum, $version) > 0) return false;
    return cx_update_cohort_ok($cohort);
}

function cx_update_release_payload(array $entry, string $version): array
{
    return [
        'version' => $version,
        'downloadPath' => (string)$entry['downloadPath'],
        'downloadUrl' => (string)$entry['downloadUrl'],
        'sha256' => (string)$entry['sha256'],
        'size' => (int)$entry['size'],
    ];
}

function cx_update_out(int $status, array $data, string $hmac, array $headers = []): void
{
    $body = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    if ($body === false) {
        $body = '{"ok":false,"error":"response_encoding_failed"}';
        http_response_code(500);
        header('Content-Type: application/json; charset=utf-8');
        header('Cache-Control: no-store');
        header('X-Content-Type-Options: nosniff');
        if ($hmac !== '') {
            header('X-ClassExland-Signature: ' . hash_hmac('sha256', $body, $hmac));
        }
        echo $body;
        exit;
    }
    http_response_code($status);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    header('X-Content-Type-Options: nosniff');
    foreach ($headers as $name => $value) {
        header($name . ': ' . $value);
    }
    if ($hmac !== '') {
        // 必须对最终响应原文签名；客户端按 HTTP 响应正文原始字节校验。
        header('X-ClassExland-Signature: ' . hash_hmac('sha256', $body, $hmac));
    }
    echo $body;
    exit;
}

try {
    $config = cx_load_config();
} catch (Throwable $ex) {
    cx_update_out(500, [
        'ok' => false,
        'error' => 'station_storage_error',
        'message' => '服务器配置不可读，请联系管理员检查数据文件',
    ], '');
}

$hmac = (string)($config['hmac_secret'] ?? '');
if ($hmac === '') {
    cx_update_out(503, [
        'ok' => false,
        'error' => 'hmac_required',
        'message' => '服务器未配置更新签名密钥，已拒绝下发更新',
    ], '');
}

if (strtoupper((string)($_SERVER['REQUEST_METHOD'] ?? 'GET')) !== 'GET') {
    cx_update_out(405, [
        'ok' => false,
        'error' => 'method_not_allowed',
        'message' => '更新清单只支持 GET',
    ], $hmac, ['Allow' => 'GET']);
}

// 更新端点不接受 ?token= 回退，避免令牌进入 URL/访问日志。
$auth = cx_header('Authorization');
if (!preg_match('/^Bearer ([^\s]+)$/i', $auth, $matches)) {
    cx_update_out(401, [
        'ok' => false,
        'error' => 'unauthorized',
        'message' => '必须提供有效的 Bearer 访问令牌',
    ], $hmac, ['WWW-Authenticate' => 'Bearer']);
}
$apiToken = (string)($config['api_token'] ?? '');
if ($apiToken === '' || !hash_equals($apiToken, $matches[1])) {
    cx_update_out(401, [
        'ok' => false,
        'error' => 'unauthorized',
        'message' => '访问令牌无效',
    ], $hmac, ['WWW-Authenticate' => 'Bearer']);
}

try {
    $channel = cx_read_store(CX_DATA_DIR . '/update-channel.php', true);
} catch (Throwable $ex) {
    cx_update_out(500, [
        'ok' => false,
        'error' => 'station_storage_error',
        'message' => '更新清单不可读，请联系管理员检查数据文件',
    ], $hmac);
}

$pluginId = trim(cx_update_query('pluginId', 'yibianhui.classexland'));
$channelName = trim(cx_update_query('channel', 'stable'));
$device = trim(cx_update_query('device'));
$current = trim(cx_update_query('current'));
if ($pluginId !== 'yibianhui.classexland' || $channelName !== 'stable') {
    cx_update_out(404, [
        'ok' => false,
        'error' => 'unknown_channel',
        'message' => '插件或更新通道不存在',
    ], $hmac);
}
if (!cx_update_device_ok($device)) {
    cx_update_out(400, [
        'ok' => false,
        'error' => 'invalid_device',
        'message' => '设备名称无效',
    ], $hmac);
}
if (!cx_update_version_ok($current)) {
    cx_update_out(400, [
        'ok' => false,
        'error' => 'invalid_current_version',
        'message' => '当前版本格式无效',
    ], $hmac);
}
if (!is_array($channel) || ($channel['pluginId'] ?? '') !== $pluginId
    || ($channel['channel'] ?? '') !== $channelName || !is_array($channel['versions'] ?? null)) {
    cx_update_out(503, [
        'ok' => false,
        'error' => 'channel_not_initialized',
        'message' => '稳定更新通道尚未初始化',
    ], $hmac);
}

$versions = $channel['versions'];
$latestVersion = (string)($channel['latestVersion'] ?? '');
$target = $versions[$latestVersion] ?? null;
if (!cx_update_version_ok($latestVersion) || !cx_update_release_ok($target, $latestVersion)) {
    cx_update_out(503, [
        'ok' => false,
        'error' => 'invalid_release_metadata',
        'message' => '最新版本元数据不完整或下载地址不安全',
    ], $hmac);
}

$cohort = $target['cohort'] ?? 'all';
$cohortAllowed = cx_update_cohort_allowed($cohort, $device);
$updateAvailable = cx_update_version_compare($current, $latestVersion) < 0;
// 客户端要求无更新时 latestVersion 与设备当前版本一致（含三段/四段等价版本）。
// 灰度外或本机领先时不引导降级；通道的真实目标另行保留。
$effectiveVersion = $cohortAllowed && $updateAvailable ? $latestVersion : $current;
if (!$cohortAllowed) {
    cx_update_out(200, [
        'ok' => true,
        'pluginId' => $pluginId,
        'channel' => $channelName,
        'device' => $device,
        'currentVersion' => $current,
        'latestVersion' => $effectiveVersion,
        'channelLatestVersion' => $latestVersion,
        'minSupportedVersion' => (string)$target['minSupportedVersion'],
        'updateAvailable' => false,
        'downloadPath' => '',
        'downloadUrl' => '',
        'sha256' => '',
        'size' => 0,
        'releaseUrl' => '',
        'publishedAt' => (string)$target['publishedAt'],
        'cohort' => 'not-enrolled',
        'rollback' => [],
        'message' => '当前设备不在本轮灰度范围',
    ], $hmac);
}

$rollback = [];
if ($updateAvailable) {
    // 从目标版本向前取最近三份有效且可访问的版本，不能漏掉本次升级前的当前版本。
    foreach ($versions as $version => $entry) {
        if (!is_string($version) || !cx_update_version_ok($version)
            || cx_update_version_compare($version, $latestVersion) >= 0
            || !cx_update_release_ok($entry, $version)
            || !cx_update_cohort_allowed($entry['cohort'] ?? 'all', $device)) {
            continue;
        }
        $rollback[] = cx_update_release_payload($entry, $version);
    }
    usort($rollback, static function (array $a, array $b): int {
        return cx_update_version_compare($b['version'], $a['version']);
    });
    $rollback = array_slice($rollback, 0, 3);
}

cx_log_request('plugin-update-check', 200, $device . ' current=' . $current . ' latest=' . $latestVersion);
cx_update_out(200, [
    'ok' => true,
    'pluginId' => $pluginId,
    'channel' => $channelName,
    'device' => $device,
    'currentVersion' => $current,
    'latestVersion' => $effectiveVersion,
    'channelLatestVersion' => $latestVersion,
    'minSupportedVersion' => (string)$target['minSupportedVersion'],
    'updateAvailable' => $updateAvailable,
    'downloadPath' => $updateAvailable ? (string)$target['downloadPath'] : '',
    'downloadUrl' => $updateAvailable ? (string)$target['downloadUrl'] : '',
    'sha256' => $updateAvailable ? (string)$target['sha256'] : '',
    'size' => $updateAvailable ? (int)$target['size'] : 0,
    'releaseUrl' => $updateAvailable ? (string)($target['releaseUrl'] ?? '') : '',
    'publishedAt' => (string)$target['publishedAt'],
    'cohort' => 'enrolled',
    'rollback' => $rollback,
    'message' => $updateAvailable ? '发现新版本' : '当前已是最新版本',
], $hmac);
