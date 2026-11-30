<?php
declare(strict_types=1);

/**
 * 客户端版本管理 API（Bearer + 可选 HMAC，与 manifest/upload 相同安全协议）。
 *
 *   GET  api.php?resource=history&device=...&offset=0&limit=20
 *   GET  api.php?resource=diff&device=...&from=<commit>&to=<commit>
 *   POST api.php?resource=rollback
 *        {"device":"...","target":"<commit>","expectedHead":"<history head>","confirm":true}
 *
 * history 的 head 是提交 ID（用于乐观并发）；manifest 的 head 仍是内容 tree 哈希。
 * 只返回版本元数据与 diff，不返回凭据、remote.json 或端点的内部存储路径。
 */

require __DIR__ . '/lib.php';
require __DIR__ . '/history.php';
cx_boot();
cx_lock_store(CX_STATE_FILE);
cx_lock_store(CX_HISTORY_FILE);

function cx_api_commit_id(string $value): bool
{
    return preg_match('/^[a-f0-9]{64}$/i', $value) === 1;
}

function cx_api_date(string $value): string
{
    $timestamp = strtotime($value);
    return $timestamp === false ? '' : date('c', $timestamp);
}

function cx_api_out(int $status, array $data, string $configHmac = ''): void
{
    $body = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    if ($body === false) {
        http_response_code(500);
        header('Content-Type: application/json; charset=utf-8');
        header('Cache-Control: no-store');
        echo '{"ok":false,"error":"response_encoding_failed","message":"响应编码失败"}';
        exit;
    }
    http_response_code($status);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    if ($configHmac !== '') {
        header('X-ClassExland-Signature: ' . hash_hmac('sha256', $body, $configHmac));
    }
    echo $body;
    exit;
}

try {
    $config = cx_load_config();
    $state = cx_load_state();
    $history = cx_load_history();
} catch (Throwable $ex) {
    cx_api_out(500, ['ok' => false, 'error' => 'station_storage_error', 'message' => '服务器数据文件不可读，请联系管理员检查权限']);
}

$hmac = (string)($config['hmac_secret'] ?? '');
if (($config['api_token'] ?? '') === '') {
    cx_api_out(503, ['ok' => false, 'error' => 'station_not_initialized', 'message' => '远程站尚未初始化'], $hmac);
}
$token = cx_bearer_token();
if ($token === '' || !hash_equals((string)$config['api_token'], $token)) {
    cx_api_out(401, ['ok' => false, 'error' => 'unauthorized', 'message' => '访问令牌无效'], $hmac);
}

$resource = strtolower(trim((string)($_GET['resource'] ?? '')));
$method = strtoupper((string)($_SERVER['REQUEST_METHOD'] ?? 'GET'));
if (!in_array($resource, ['history', 'diff', 'rollback'], true)) {
    cx_api_out(404, ['ok' => false, 'error' => 'unknown_resource', 'message' => '不存在的版本 API'], $hmac);
}
if (($resource === 'rollback') !== ($method === 'POST')) {
    cx_api_out(405, ['ok' => false, 'error' => 'method_not_allowed', 'message' => '该资源不支持此 HTTP 方法'], $hmac);
}

$names = cx_device_names($state);
$deviceName = cx_device_name((string)($_GET['device'] ?? cx_header('X-ClassExland-Device')));
if ($deviceName === '') {
    if (count($names) === 1) {
        $deviceName = $names[0];
    } else {
        cx_api_out(400, [
            'ok' => false,
            'error' => count($names) === 0 ? 'device_required' : 'device_required',
            'message' => '请指定设备名称',
            'devices' => $names,
        ], $hmac);
    }
}
if (!cx_device_name_ok($deviceName) || !isset($state['devices'][$deviceName])) {
    cx_api_out(404, ['ok' => false, 'error' => 'unknown_device', 'message' => '设备不存在'], $hmac);
}

$device = $state['devices'][$deviceName];
$devHistory = $history['devices'][$deviceName] ?? ['head' => '', 'commits' => [], 'pending' => []];
$commits = array_values(is_array($devHistory['commits'] ?? null) ? $devHistory['commits'] : []);
$historyHead = (string)($devHistory['head'] ?? '');

if ($resource === 'history') {
    $total = count($commits);
    $offsetValue = filter_var($_GET['offset'] ?? 0, FILTER_VALIDATE_INT, ['options' => ['min_range' => 0]]);
    $limitValue = filter_var($_GET['limit'] ?? 20, FILTER_VALIDATE_INT, ['options' => ['min_range' => 1, 'max_range' => 100]]);
    if ($offsetValue === false || $limitValue === false) {
        cx_api_out(400, ['ok' => false, 'error' => 'invalid_pagination', 'message' => 'offset 必须≥0，limit 必须在 1..100'], $hmac);
    }
    $offset = (int)$offsetValue;
    $limit = (int)$limitValue;
    $newest = array_reverse($commits);
    $items = [];
    foreach (array_slice($newest, $offset, $limit) as $commit) {
        $id = (string)($commit['id'] ?? '');
        $items[] = [
            'id' => $id,
            'parent' => (string)($commit['parent'] ?? ''),
            'version' => (string)($commit['version'] ?? ''),
            'message' => mb_substr((string)($commit['message'] ?? ''), 0, 120),
            'author' => mb_substr((string)($commit['author'] ?? ''), 0, 40),
            'createdAt' => cx_api_date((string)($commit['at'] ?? '')),
            'changedFiles' => array_keys(is_array($commit['diff'] ?? null) ? $commit['diff'] : []),
            'isHead' => $id !== '' && hash_equals($id, $historyHead),
        ];
    }
    $pending = [];
    foreach (array_slice(array_values(is_array($devHistory['pending'] ?? null) ? $devHistory['pending'] : []), -100) as $entry) {
        $pending[] = [
            'id' => (string)($entry['id'] ?? ''),
            'message' => mb_substr((string)($entry['message'] ?? ''), 0, 120),
            'createdAt' => cx_api_date((string)($entry['at'] ?? '')),
            'changedFiles' => array_keys(is_array($entry['diff'] ?? null) ? $entry['diff'] : []),
        ];
    }
    cx_log_request('api-history', 200, $deviceName . ' offset=' . $offset . ' limit=' . $limit);
    cx_api_out(200, [
        'ok' => true,
        'message' => '',
        'device' => $deviceName,
        'currentVersion' => (string)($device['version'] ?? ''),
        'head' => $historyHead,
        'offset' => $offset,
        'limit' => $limit,
        'total' => $total,
        'items' => $items,
        'pending' => $pending,
    ], $hmac);
}

if ($resource === 'diff') {
    $from = trim((string)($_GET['from'] ?? ''));
    $to = trim((string)($_GET['to'] ?? ''));
    if (!cx_api_commit_id($from) || !cx_api_commit_id($to) || hash_equals(strtolower($from), strtolower($to))) {
        cx_api_out(400, ['ok' => false, 'error' => 'invalid_versions', 'message' => '请提供两个不同的有效提交 ID'], $hmac);
    }
    $fromCommit = null;
    $toCommit = null;
    foreach ($commits as $commit) {
        if (hash_equals((string)($commit['id'] ?? ''), $from)) $fromCommit = $commit;
        if (hash_equals((string)($commit['id'] ?? ''), $to)) $toCommit = $commit;
    }
    if ($fromCommit === null || $toCommit === null) {
        cx_api_out(404, ['ok' => false, 'error' => 'version_not_found', 'message' => '版本不存在或已超出保留范围'], $hmac);
    }
    $fromFiles = cx_commit_files($history, $fromCommit);
    $toFiles = cx_commit_files($history, $toCommit);
    $changes = [];
    $allNames = array_unique(array_merge(array_keys($fromFiles), array_keys($toFiles)));
    sort($allNames, SORT_STRING);
    foreach ($allNames as $name) {
        $old = (string)($fromFiles[$name] ?? '');
        $new = (string)($toFiles[$name] ?? '');
        if ($old === $new) continue;
        $changes[$name] = $old === ''
            ? "--- /dev/null\n+++ {$name}\n@@ 新增文件 @@\n"
            : ($new === '' ? "--- {$name}\n+++ /dev/null\n@@ 已删除 @@\n"
                : cx_text_diff($old, $new, $name));
    }
    cx_log_request('api-diff', 200, $deviceName . ' from=' . substr($from, 0, 10) . ' to=' . substr($to, 0, 10));
    cx_api_out(200, [
        'ok' => true,
        'message' => '',
        'fromVersion' => $from,
        'toVersion' => $to,
        'changes' => (object)$changes,
    ], $hmac);
}

// rollback：显式确认 + expectedHead 乐观并发，避免两个管理页面互相覆盖。
$body = (string)@file_get_contents('php://input');
if ($body === '' || strlen($body) > 65536) {
    cx_api_out(400, ['ok' => false, 'error' => 'invalid_body', 'message' => '回滚请求为空或超过 64 KB'], $hmac);
}
if ($hmac !== '') {
    $sig = cx_header('X-ClassExland-Signature');
    $expected = hash_hmac('sha256', $body, $hmac);
    if ($sig === '' || !hash_equals(strtolower($expected), strtolower(trim($sig)))) {
        cx_api_out(401, ['ok' => false, 'error' => 'bad_signature', 'message' => '请求签名不匹配'], $hmac);
    }
}
$payload = json_decode($body, true);
if (!is_array($payload)) {
    cx_api_out(400, ['ok' => false, 'error' => 'invalid_json', 'message' => '请求不是合法 JSON'], $hmac);
}
$bodyDevice = cx_device_name((string)($payload['device'] ?? ''));
$targetId = trim((string)($payload['target'] ?? ''));
$expectedHead = trim((string)($payload['expectedHead'] ?? ''));
if (($payload['confirm'] ?? false) !== true) {
    cx_api_out(400, ['ok' => false, 'error' => 'confirmation_required', 'message' => '回滚必须显式 confirm=true'], $hmac);
}
if ($bodyDevice === '' || !hash_equals($bodyDevice, $deviceName)) {
    cx_api_out(400, ['ok' => false, 'error' => 'device_mismatch', 'message' => '请求设备与目标设备不一致'], $hmac);
}
if (!cx_api_commit_id($targetId) || !cx_api_commit_id($expectedHead)) {
    cx_api_out(400, ['ok' => false, 'error' => 'invalid_versions', 'message' => '目标版本与 expectedHead 必须是有效提交 ID'], $hmac);
}
if ($historyHead === '' || !hash_equals(strtolower($historyHead), strtolower($expectedHead))) {
    cx_api_out(409, [
        'ok' => false,
        'error' => 'head_conflict',
        'message' => '服务器版本已变化，请刷新历史后重新确认回滚',
        'head' => $historyHead,
    ], $hmac);
}
if (hash_equals(strtolower($targetId), strtolower($historyHead))) {
    cx_api_out(409, ['ok' => false, 'error' => 'already_current', 'message' => '目标版本已是当前版本'], $hmac);
}
$target = null;
foreach ($commits as $commit) {
    if (hash_equals((string)($commit['id'] ?? ''), $targetId)) {
        $target = $commit;
        break;
    }
}
if ($target === null) {
    cx_api_out(404, ['ok' => false, 'error' => 'version_not_found', 'message' => '目标版本不存在或已超出保留范围'], $hmac);
}

if (!cx_commit_tree_complete($history, $target)) {
    cx_api_out(409, ['ok' => false, 'error' => 'version_blobs_missing', 'message' => '目标版本内容不完整，已拒绝回滚'], $hmac);
}
$flat = cx_commit_files($history, $target);
$baseHashes = is_array($target['baseHashes'] ?? null) ? $target['baseHashes'] : [];
$head = cx_tree_hash($flat);
$newVersion = cx_new_version();
$historyBefore = $history;
$stateBefore = $state;
$commit = cx_commit_snapshot(
    $history, $deviceName, $flat, 'API 回滚到 ' . substr($targetId, 0, 10), '客户端', $historyHead, $baseHashes, $newVersion
);
$version = cx_publish_files($state, $deviceName, $flat, $head, $baseHashes, $newVersion);
if (!cx_save_history($history)) {
    $history = $historyBefore;
    $state = $stateBefore;
    cx_api_out(500, ['ok' => false, 'error' => 'rollback_history_write_failed', 'message' => '回滚历史写入失败，当前快照未变更'], $hmac);
}
if (!cx_save_state($state)) {
    cx_save_history($historyBefore);
    $history = $historyBefore;
    $state = $stateBefore;
    cx_api_out(500, ['ok' => false, 'error' => 'rollback_state_write_failed', 'message' => '回滚快照写入失败，已补偿恢复历史'], $hmac);
}
cx_log_request('api-rollback', 200, $deviceName . ' target=' . substr($targetId, 0, 10));
cx_api_out(200, [
    'ok' => true,
    'message' => '回滚已提交，并生成新的配置版本',
    'version' => $version,
    'commitId' => (string)$commit['id'],
    'head' => $head,
], $hmac);
