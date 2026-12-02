<?php
declare(strict_types=1);

/**
 * 轻量指令端点：客户端每隔几秒拉一次，只回当前设备的指令队列（不含配置快照）。
 *
 *   GET /command.php?device=<设备名>
 *   Authorization: Bearer <访问令牌>
 *
 * 确认执行结果（客户端执行完必须回报，否则这条指令会一直挂在队列里）：
 *
 *   POST /command.php?device=<设备名>   body: {"ack":["<id>", ...]}
 *   也接受 GET /command.php?device=<设备名>&ack=id1,id2
 *
 * 返回 {"device":..., "commands":[...], "acked":<删除条数>}
 * 客户端仍按 id 去重，所以这个端点可以随便轮询。
 * 配了签名密钥时同样返回 X-ClassExland-Signature = hex(hmac_sha256(密钥, 响应原文))。
 */

require __DIR__ . '/lib.php';
cx_boot();

try {
    $config = cx_load_config();
    $state  = cx_load_state();
} catch (Throwable $ex) {
    cx_json_out(500, ['error' => 'station_storage_error', 'detail' => $ex->getMessage()]);
}

if (($config['api_token'] ?? '') === '') {
    cx_json_out(503, ['error' => 'station not initialized']);
}

$token = cx_bearer_token();
if ($token === '' || !hash_equals((string)$config['api_token'], $token)) {
    cx_log_request('command', 401, '令牌不匹配');
    cx_json_out(401, ['error' => 'unauthorized']);
}

$names = cx_device_names($state);
$deviceName = cx_device_name((string)($_GET['device'] ?? cx_header('X-ClassExland-Device')));

if ($deviceName === '') {
    if (count($names) === 1) {
        $deviceName = $names[0];
    } elseif (count($names) === 0) {
        cx_json_out(200, ['device' => '', 'commands' => []]);
    } else {
        cx_json_out(400, ['error' => 'device_required', 'devices' => $names]);
    }
}

// 客户端回报执行成功的指令 id，服务端从队列里删掉，管理页才不会一直显示待执行。
$acked = 0;
$ackIds = [];
if (($_SERVER['REQUEST_METHOD'] ?? 'GET') === 'POST') {
    $rawAck = file_get_contents('php://input');
    $payload = json_decode((string)$rawAck, true);
    if (is_array($payload) && isset($payload['ack']) && is_array($payload['ack'])) {
        $ackIds = $payload['ack'];
    }
    if (!empty($payload['device']) && $deviceName === '') {
        $deviceName = cx_device_name((string)$payload['device']);
    }
} elseif (!empty($_GET['ack'])) {
    $ackIds = explode(',', (string)$_GET['ack']);
}
$ackIds = array_values(array_unique(array_filter(array_map(
    static fn($v) => is_string($v) ? trim($v) : '',
    $ackIds
), static fn($v) => $v !== '')));

if ($ackIds !== [] && isset($state['devices'][$deviceName])) {
    $keep = [];
    foreach (($state['devices'][$deviceName]['commands'] ?? []) as $cmd) {
        $id = is_array($cmd) ? (string)($cmd['id'] ?? '') : '';
        if ($id !== '' && in_array($id, $ackIds, true)) {
            $acked++;
            continue;
        }
        $keep[] = $cmd;
    }
    if ($acked > 0) {
        $state['devices'][$deviceName]['commands'] = $keep;
        $state['devices'][$deviceName]['updated_at'] = date('Y-m-d H:i:s');
        cx_save_state($state);
        cx_log_request('command_ack', 200, $deviceName . ' removed=' . $acked);
    }
}

// 过期指令直接清掉；未到执行时间的保留，等下一轮。
$prunedExpired = 0;
if (isset($state['devices'][$deviceName]['commands'])) {
    $before = count($state['devices'][$deviceName]['commands']);
    $state['devices'][$deviceName]['commands'] = array_values(array_filter(
        $state['devices'][$deviceName]['commands'],
        static fn($cmd) => is_array($cmd) && !cx_command_expired($cmd)
    ));
    $prunedExpired = $before - count($state['devices'][$deviceName]['commands']);
    if ($prunedExpired > 0) {
        $state['devices'][$deviceName]['updated_at'] = date('Y-m-d H:i:s');
        cx_save_state($state);
        cx_log_request('command_expired', 200, $deviceName . ' removed=' . $prunedExpired);
    }
}

$commands = isset($state['devices'][$deviceName])
    ? cx_command_list($state['devices'][$deviceName], $deviceName)
    : [];

$body = json_encode([
    'device'   => $deviceName,
    'commands' => $commands,
    'acked'    => $acked,
], JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);

http_response_code(200);
header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-store');
if (($config['hmac_secret'] ?? '') !== '') {
    header('X-ClassExland-Signature: ' . hash_hmac('sha256', $body, (string)$config['hmac_secret']));
}
echo $body;
