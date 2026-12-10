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
 *   POST /command.php?device=<设备名>   body: {"ack":["<id>", ...],
 *        "results":[{"id","command","ok","message","at"}, ...]}
 *   也接受 GET /command.php?device=<设备名>&ack=id1,id2
 *
 * 返回 {"device":..., "commands":[...], "acked":<删除条数>,
 *        "results_received":<本次写入结果数>}
 * 客户端仍按 id 去重，所以这个端点可以随便轮询。
 * 配了签名密钥时同样返回 X-ClassExland-Signature = hex(hmac_sha256(密钥, 响应原文))。
 */

require __DIR__ . '/lib.php';
cx_boot();

// 指令会回写队列与执行结果；与 manifest / 上传共用同一份 state，读-改-写必须加锁。
cx_lock_store(CX_STATE_FILE);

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

// 客户端回报执行成功的指令 id 与每次执行结果；成功指令从队列删除，失败保留重试。
$acked = 0;
$resultsReceived = 0;
$ackIds = [];
$results = [];
if (($_SERVER['REQUEST_METHOD'] ?? 'GET') === 'POST') {
    $rawAck = file_get_contents('php://input');
    $payload = json_decode((string)$rawAck, true);
    if (is_array($payload) && isset($payload['ack']) && is_array($payload['ack'])) {
        $ackIds = $payload['ack'];
    }
    if (!empty($payload['device']) && $deviceName === '') {
        $deviceName = cx_device_name((string)$payload['device']);
    }
    if (is_array($payload) && isset($payload['results']) && is_array($payload['results'])) {
        foreach ($payload['results'] as $item) {
            if (!is_array($item)) continue;
            $rid = trim((string)($item['id'] ?? ''));
            if ($rid === '') continue;
            $at = trim((string)($item['at'] ?? ''));
            $data = $item['data'] ?? null;
            if ($data !== null) {
                $encoded = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
                if ($encoded === false) {
                    $data = null;
                } elseif (strlen($encoded) > 16384) {
                    $data = ['truncated' => true, 'preview' => mb_substr($encoded, 0, 8000)];
                }
            }
            $results[$rid] = [
                'id'      => $rid,
                'command' => mb_substr((string)($item['command'] ?? ''), 0, 80),
                'ok'      => !empty($item['ok']),
                'message' => mb_substr((string)($item['message'] ?? ''), 0, 500),
                'data'    => $data,
                'at'      => $at !== '' ? $at : date('Y-m-d H:i:s'),
            ];
        }
    }
} elseif (!empty($_GET['ack'])) {
    $ackIds = explode(',', (string)($_GET['ack']));
}
$ackIds = array_values(array_unique(array_filter(array_map(
    static fn($v) => is_string($v) ? trim($v) : '',
    $ackIds
), static fn($v) => $v !== '')));

if ($deviceName === '') {
    if (count($names) === 1) {
        $deviceName = $names[0];
    } elseif (count($names) === 0) {
        cx_json_out(200, ['device' => '', 'commands' => []]);
    } else {
        cx_json_out(400, ['error' => 'device_required', 'devices' => $names]);
    }
}

$stateChanged = false;
if (isset($state['devices'][$deviceName])) {
    // 每次结果都更新 pending 指令的 attempts / last_result；失败不删除，下轮继续重试。
    if ($results !== []) {
        foreach ($state['devices'][$deviceName]['commands'] as $i => $cmd) {
            if (!is_array($cmd)) continue;
            $id = (string)($cmd['id'] ?? '');
            if ($id === '' || !isset($results[$id])) continue;
            $state['devices'][$deviceName]['commands'][$i]['attempts'] =
                (int)($cmd['attempts'] ?? 0) + 1;
            $state['devices'][$deviceName]['commands'][$i]['last_result'] = $results[$id];
            $resultsReceived++;
        }
        if ($resultsReceived > 0) $stateChanged = true;
    }

    if ($ackIds !== []) {
        $keep = [];
        $finished = [];
        foreach (($state['devices'][$deviceName]['commands'] ?? []) as $cmd) {
            $id = is_array($cmd) ? (string)($cmd['id'] ?? '') : '';
            if ($id !== '' && in_array($id, $ackIds, true)) {
                $acked++;
                $result = $results[$id] ?? [
                    'id' => $id,
                    'command' => (string)($cmd['command'] ?? ''),
                    'ok' => true,
                    'message' => '已确认执行',
                    'at' => date('Y-m-d H:i:s'),
                ];
                $finished[] = [
                    'id'      => $id,
                    'command' => (string)($cmd['command'] ?? ($result['command'] ?? '')),
                    'ok'      => !empty($result['ok']),
                    'message' => mb_substr((string)($result['message'] ?? ''), 0, 500),
                    'data'    => $result['data'] ?? null,
                    'at'      => (string)($result['at'] ?? date('Y-m-d H:i:s')),
                    'device'  => $deviceName,
                ];
                continue;
            }
            $keep[] = $cmd;
        }
        if ($acked > 0) {
            $state['devices'][$deviceName]['commands'] = $keep;
            // 最近执行结果单独留一份，指令从队列删除后管理页仍能看到。
            $previous = is_array($state['devices'][$deviceName]['command_results'] ?? null)
                ? $state['devices'][$deviceName]['command_results'] : [];
            $state['devices'][$deviceName]['command_results'] = array_slice(
                array_merge(array_reverse($finished), $previous), 0, 20);
            $state['devices'][$deviceName]['updated_at'] = date('Y-m-d H:i:s');
            $stateChanged = true;
            cx_log_request('command_ack', 200, $deviceName . ' removed=' . $acked);
        }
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
        $stateChanged = true;
        cx_log_request('command_expired', 200, $deviceName . ' removed=' . $prunedExpired);
    }
}

// 指令轮询同时当心跳：离线告警不必等配置同步，最多 60 秒刷新一次 last_seen。
if (cx_touch_last_seen($state, $deviceName)) $stateChanged = true;
if ($stateChanged) cx_save_state($state);

$commands = isset($state['devices'][$deviceName])
    ? cx_command_list($state['devices'][$deviceName], $deviceName)
    : [];

$body = json_encode([
    'device'   => $deviceName,
    'commands' => $commands,
    'acked'    => $acked,
    'results_received' => $resultsReceived,
], JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);

http_response_code(200);
header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-store');
if (($config['hmac_secret'] ?? '') !== '') {
    header('X-ClassExland-Signature: ' . hash_hmac('sha256', $body, (string)$config['hmac_secret']));
}
echo $body;
