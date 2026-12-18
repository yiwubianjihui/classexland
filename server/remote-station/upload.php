<?php
declare(strict_types=1);

/**
 * 客户端上传本地配置快照。
 *
 *   POST /upload.php?device=<设备名>
 *   Authorization: Bearer <访问令牌>
 *   X-ClassExland-Signature: hex(hmac_sha256(密钥, 请求体原文))   // 配了密钥时必填
 *   Content-Type: application/json
 *
 *   {"base":"<上次看到的 head 哈希>","device":"...","message":"...",
 *    "files":{"bell.json":"{...}"},"core":{"settingsJson":"{...}","settingsBaseHash":"...",
 *    "profiles":{"YBH.json":{"json":"{...}","baseHash":"..."}},"layouts":{...}}}
 *
 * base 与服务端 head 一致 → 直接生成一个新提交（fast-forward）；
 * 不一致 → 由服务端裁决：默认进「待审冲突」队列，不覆盖当前快照，管理页可查看 diff 后采用或丢弃。
 * 配置里把 upload_policy 改成 auto 则一律自动接受（仍保留完整历史，不会丢旧版本）。
 *
 * 发布模式 publishMode（站点配置）：
 *   review（默认）：无论 base 是否等于 head，上传都只进 pending 队列，返回 202，
 *                   head / version / manifest 保持不变，须管理页「采用」才发版；
 *   auto          ：保持上面的旧行为（fast-forward 立即发版）。
 * core 为可选：老客户端不传，走原有四/六个插件文件的旧逻辑。
 */

require __DIR__ . '/lib.php';
require __DIR__ . '/history.php';
cx_boot();

// state/history 的读-改-写加互斥锁；exit 时由 shutdown 回调释放。
cx_lock_store(CX_STATE_FILE);
cx_lock_store(CX_HISTORY_FILE);

try {
    $config = cx_load_config();
    $state  = cx_load_state();
    $history = cx_load_history();
} catch (Throwable $ex) {
    cx_json_out(500, ['error' => 'station_storage_error', 'detail' => $ex->getMessage()]);
}

if (($config['api_token'] ?? '') === '') {
    cx_json_out(503, ['error' => 'station not initialized']);
}

$token = cx_bearer_token();
if ($token === '' || !hash_equals((string)$config['api_token'], $token)) {
    cx_log_request('upload', 401, '令牌不匹配');
    cx_json_out(401, ['error' => 'unauthorized']);
}

$body = (string)@file_get_contents('php://input');
if ($body === '') {
    cx_json_out(400, ['error' => 'empty_body']);
}
if (strlen($body) > CX_MAX_BODY * 2) {
    cx_json_out(413, ['error' => 'body_too_large']);
}

// 上行也签名：避免有人拿到令牌后冒充设备写配置。
if (($config['hmac_secret'] ?? '') !== '') {
    $sig = cx_header('X-ClassExland-Signature');
    $expected = hash_hmac('sha256', $body, (string)$config['hmac_secret']);
    // C# 的 Convert.ToHexString() 发大写 hex，PHP hash_hmac 给小写；统一大小写再比。
    if ($sig === '' || !hash_equals(strtolower($expected), strtolower(trim($sig)))) {
        cx_log_request('upload', 401, '请求签名不匹配');
        cx_json_out(401, ['error' => 'bad_signature']);
    }
}

$payload = json_decode($body, true);
if (!is_array($payload)) {
    cx_json_out(400, ['error' => 'invalid_json']);
}

$deviceRaw = (string)($_GET['device'] ?? '');
if ($deviceRaw === '') $deviceRaw = cx_header('X-ClassExland-Device');
if ($deviceRaw === '') $deviceRaw = (string)($payload['device'] ?? '');
$deviceName = cx_device_name($deviceRaw);
if (!cx_device_name_ok($deviceName)) {
    cx_json_out(400, ['error' => 'invalid_device_name']);
}
if (!isset($state['devices'][$deviceName])) {
    if (count($state['devices']) >= CX_MAX_DEVICES) {
        cx_json_out(429, ['error' => 'too_many_devices']);
    }
    $dev = cx_default_device();
    $dev['note'] = '上传时自动登记';
    $dev['created_at'] = date('Y-m-d H:i:s');
    $state['devices'][$deviceName] = $dev;
    cx_save_state($state);
    cx_log_request('device_auto', 200, $deviceName . '（上传）');
}

// 校验文件白名单与 JSON 合法性（PascalCase 原文一定不能在这里被重新编码）。
// 插件文件与 core 统一摊平成 name => 原文，后续 tree/commit/diff 共用同一套逻辑。
$flat = [];
$errors = [];
$incoming = $payload['files'] ?? [];
if (!is_array($incoming)) {
    $errors[] = 'files 必须是对象';
} else {
    foreach ($incoming as $name => $raw) {
        $name = (string)$name;
        if (!cx_is_allowed_key($name)) {
            $errors[] = $name . ' 不在白名单';
            continue;
        }
        if (!is_string($raw) || trim($raw) === '') continue;
        if (strlen($raw) > CX_MAX_BODY) {
            $errors[] = $name . ' 超过 2 MB';
            continue;
        }
        if (!cx_is_json($raw)) {
            $errors[] = $name . ' 不是合法 JSON';
            continue;
        }
        if (cx_is_forbidden_name($name)) {
            $errors[] = $name . ' 命中禁止项';
            continue;
        }
        $flat[$name] = $raw;
    }
}

// core 可选：老客户端不传 core 时保留服务端已有的 core，不能被插件上传顺手清掉。
if (array_key_exists('core', $payload) && $payload['core'] !== null) {
    $core = cx_parse_core($payload['core'], $errors);
    $baseHashes = cx_core_base_hashes(['core' => $core]);
} else {
    $existingCore = $state['devices'][$deviceName]['core'] ?? null;
    // 自动登记的新设备 core 可能是空数组，直接 array_keys() 会 TypeError，先用默认结构补齐。
    $core = is_array($existingCore) ? array_merge(cx_empty_core(), $existingCore) : cx_empty_core();
    $baseHashes = cx_core_base_hashes($state['devices'][$deviceName]);
}
foreach (cx_flat_snapshot(['core' => $core]) as $name => $raw) {
    $flat[$name] = $raw;
}
$pluginKeys = array_values(array_filter(
    array_keys($flat),
    static fn($k) => strpos((string)$k, 'core.') !== 0
));
$coreResult = [
    'settingsJson' => $core[CX_CORE_SETTINGS] !== '',
    'profiles'     => array_keys($core[CX_CORE_PROFILES]),
    'layouts'      => array_keys($core[CX_CORE_LAYOUTS]),
];

if ($errors) {
    cx_json_out(400, ['error' => 'invalid_files', 'detail' => implode('；', $errors)]);
}
if (empty($flat)) {
    cx_json_out(400, ['error' => 'no_files', 'detail' => '没有可上传的配置内容']);
}

$currentFlat = cx_flat_snapshot($state['devices'][$deviceName]);
$head = cx_head_id($history, $deviceName, $currentFlat);
$base = (string)($payload['base'] ?? '');
$message = (string)($payload['message'] ?? '客户端上传');
$hasCommits = !empty($history['devices'][$deviceName]['commits']);
$publishedVersion = (string)($state['devices'][$deviceName]['version'] ?? '');

// 上传内容与当前已发布快照语义一致（或只差空白/转义/键顺序）→ 不建待审条目，按成功返回。
// 人工发布模式下若仍建 pending，管理页只会看到「0 个文件变更」，客户端却被永久标成「待审」。
// 客户端下次轮询用 base=head 比较时也能凭 200 的 head/version 对齐基线。
if (cx_flat_semantically_equal($flat, $currentFlat)) {
    cx_log_request('upload-noop', 200, $deviceName . ' head=' . substr($head, 0, 10));
    cx_json_out(200, [
        'ok'        => true,
        'unchanged' => true,
        'device'    => $deviceName,
        'head'      => $head,
        'version'   => $publishedVersion,
        'files'     => $pluginKeys,
        'core'      => $coreResult,
        'message'   => '内容与当前已发布版本一致，无需进入待审队列',
    ]);
}

// review 模式：一律入待审队列，state 一个字节都不改（head/version/manifest 只反映已发布内容）。
// 同一设备重复上传相同内容时复用已有 pending，返回同一个 pendingId。
if (cx_publish_mode($config) === 'review') {
    $queued = cx_pending_enqueue($history, $deviceName, $flat, $currentFlat, $base, $message, $baseHashes);
    if (!cx_save_history($history)) {
        cx_json_out(500, ['error' => 'history_write_failed']);
    }
    cx_log_request('upload-review', 202,
        $deviceName . ' pending=' . substr($queued['id'], 0, 10) . ($queued['reused'] ? '（复用）' : '（新增）'));
    cx_json_out(202, [
        'pending'   => true,
        'pendingId' => $queued['id'],
        'head'      => $head,
        'version'   => $publishedVersion,
        'device'    => $deviceName,
        'files'     => $pluginKeys,
        'diff'      => $queued['diff'] === [] ? new stdClass() : $queued['diff'],
        'core'      => $coreResult,
        'message'   => '已进入待审队列，等待管理页发布',
    ]);
}

$fastForward = ($base !== '' && $base === $head)
    || ($base === '' && !$hasCommits && empty($currentFlat));

if (!$fastForward && (string)($config['upload_policy'] ?? 'review') === 'auto') {
    // 服务端策略：自动接受。旧版本仍留在历史里，可随时回滚。
    $fastForward = true;
}

if (!$fastForward) {
    // 冲突（auto 模式下 upload_policy=review 才会走到这里）：保留当前版本，把上传内容收进待审队列。
    // 与 review 模式共用同一套入队/去重逻辑，返回码仍保持 409。
    $queued = cx_pending_enqueue($history, $deviceName, $flat, $currentFlat, $base, $message, $baseHashes);
    if (!cx_save_history($history)) {
        cx_json_out(500, ['error' => 'history_write_failed']);
    }
    cx_log_request('upload-conflict', 409, $deviceName . ' base=' . mb_substr($base, 0, 8) . ' head=' . mb_substr($head, 0, 8));
    cx_json_out(409, [
        'error'   => 'conflict',
        'head'    => $head,
        'pending' => $queued['id'],
        'core'    => $coreResult,
        'message' => '本地版本与服务器不一致，上传内容已存入服务器待审队列，当前快照保持不变。',
    ]);
}

// fast-forward：写 blob + 提交 + 更新当前快照
// parent 必须是父「提交 id」，不是 tree hash（history 的 head 存的就是提交 id）。
$parent = $hasCommits ? (string)($history['devices'][$deviceName]['head'] ?? '') : '';
$newHead = cx_tree_hash($flat);
$newVersion = cx_new_version();
$mergeOf = is_array($payload['mergeOf'] ?? null) ? $payload['mergeOf'] : [];
$commit = cx_commit_snapshot($history, $deviceName, $flat, $message, '客户端', $parent, $baseHashes, $newVersion, $mergeOf);
if (!cx_save_history($history)) {
    cx_json_out(500, ['error' => 'history_write_failed']);
}
$version = cx_publish_files($state, $deviceName, $flat, $newHead, $baseHashes, $newVersion);
if (!cx_save_state($state)) {
    cx_json_out(500, ['error' => 'state_write_failed']);
}

cx_log_request('upload', 200, $deviceName . ' version=' . $version . ' head=' . substr($newHead, 0, 12));
cx_json_out(200, [
    'ok'      => true,
    'device'  => $deviceName,
    'head'    => $newHead,
    'tree'    => $newHead,
    'version' => $version,
    'files'   => $pluginKeys,
    'core'    => $coreResult,
]);

/**
 * review 模式：把一次上传收进待审队列。
 *
 * 只写 history（blob + pending），不碰 state，所以 head / version / etag / manifest 全都不会变；
 * 真正发版只能由管理页的 pending_accept 触发。
 * 同一设备内容 tree 完全一致时复用已有 pending（返回同一个 id），避免客户端重试把队列刷爆。
 * 调用方必须已持有 cx_lock_store() 的锁。
 *
 * @param array $publishedFlat 当前已发布的摊平快照，用于生成给管理员看的 diff。
 * @return array{id:string,diff:array,reused:bool}
 */
/** JSON 值递归排序对象键（保留数组顺序），用于语义等价比对。 */
function cx_canonicalize_json_value(mixed $value): mixed
{
    if (!is_array($value)) return $value;
    $isList = array_is_list($value);
    foreach ($value as $k => $v) {
        $value[$k] = cx_canonicalize_json_value($v);
    }
    if (!$isList) ksort($value, SORT_STRING);
    return $value;
}

/** 原始 JSON 文本 → 规范化文本；解析失败返回 null。 */
function cx_canonical_json_text(string $raw): ?string
{
    $decoded = json_decode($raw, true);
    if (json_last_error() !== JSON_ERROR_NONE) return null;
    $encoded = json_encode(
        cx_canonicalize_json_value($decoded),
        JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES
    );
    return $encoded === false ? null : $encoded;
}

/**
 * 两份摊平快照是否语义相等（JSON 解析后比较，忽略空白、\u 转义与对象键顺序）。
 * 任一值解析失败时退回逐字节比较。
 */
function cx_flat_semantically_equal(array $a, array $b): bool
{
    if (count($a) !== count($b)) return false;
    foreach ($a as $name => $raw) {
        if (!array_key_exists($name, $b)) return false;
        $leftRaw = (string)$raw;
        $rightRaw = (string)$b[$name];
        if ($leftRaw === $rightRaw) continue;
        $left = cx_canonical_json_text($leftRaw);
        $right = cx_canonical_json_text($rightRaw);
        if ($left === null || $right === null) return false;
        if ($left !== $right) return false;
    }
    return true;
}

function cx_pending_enqueue(
    array &$history,
    string $device,
    array $flat,
    array $publishedFlat,
    string $base,
    string $message,
    array $baseHashes
): array {
    if (!isset($history['devices'][$device])) {
        $history['devices'][$device] = ['head' => '', 'commits' => [], 'pending' => []];
    }

    $tree = [];
    foreach ($flat as $name => $raw) {
        $name = (string)$name;
        if (!cx_is_allowed_key($name) || !is_string($raw) || trim($raw) === '') continue;
        $hash = cx_blob_hash($raw);
        $tree[$name] = $hash;
        $history['blobs'][$hash] = $raw; // 内容寻址：相同内容只存一份
    }
    ksort($tree, SORT_STRING);

    // 去重：已有 pending 的 tree 与本次完全相同 → 复用，不追加。
    foreach (($history['devices'][$device]['pending'] ?? []) as $p) {
        $oldTree = is_array($p['tree'] ?? null) ? $p['tree'] : [];
        ksort($oldTree, SORT_STRING);
        if ($oldTree === $tree) {
            return [
                'id'     => (string)($p['id'] ?? ''),
                'diff'   => is_array($p['diff'] ?? null) ? $p['diff'] : [],
                'reused' => true,
            ];
        }
    }

    $diff = [];
    foreach ($tree as $name => $hash) {
        $d = cx_text_diff(
            (string)($publishedFlat[$name] ?? ''),
            (string)($history['blobs'][$hash] ?? ''),
            (string)$name
        );
        if ($d !== '') $diff[$name] = $d;
    }
    // 发布是「整份快照替换」：本次没带的已发布文件会被删掉，也要让管理员看到。
    foreach ($publishedFlat as $name => $raw) {
        if (!isset($tree[$name]) && trim((string)$raw) !== '') {
            $diff[(string)$name] = "--- {$name}\n+++ （已删除）\n";
        }
    }

    $pendingId = hash('sha256', $device . $base . json_encode($tree) . microtime(true));
    $history['devices'][$device]['pending'][] = [
        'id'         => $pendingId,
        'base'       => $base,
        'from'       => '客户端',
        'at'         => date('Y-m-d H:i:s'),
        'message'    => mb_substr($message, 0, 120),
        'tree'       => $tree,
        'baseHashes' => $baseHashes,
        'diff'       => $diff,
    ];
    return ['id' => $pendingId, 'diff' => $diff, 'reused' => false];
}
