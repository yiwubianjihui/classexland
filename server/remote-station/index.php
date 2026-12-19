<?php
declare(strict_types=1);

require __DIR__ . '/lib.php';
require __DIR__ . '/history.php';
cx_boot();

// 所有 POST 都会读-改-写 state/history：加锁到请求结束（exit 时由 shutdown 回调释放）。
if (($_SERVER['REQUEST_METHOD'] ?? 'GET') === 'POST') {
    cx_lock_store(CX_STATE_FILE);
    cx_lock_store(CX_HISTORY_FILE);
}

session_name('cxstation');
session_set_cookie_params(['httponly' => true, 'samesite' => 'Lax', 'path' => '/']);
session_start();

$storageError = '';
try {
    $config = cx_load_config();
    $state  = cx_load_state();
    $history = cx_load_history();
} catch (Throwable $ex) {
    // 存储坏了就别装成「还没初始化」：那样会让人重新 setup，把真实令牌覆盖掉。
    $storageError = $ex->getMessage();
    $config = cx_default_config();
    $state  = cx_default_state();
    $history = cx_default_history();
}
$needsSetup = ($config['admin_password'] === '');
$loggedIn = !empty($_SESSION['cx_ok']);

if ($storageError !== '') {
    http_response_code(500);
    header('Content-Type: text/html; charset=utf-8');
    echo '<!doctype html><meta charset="utf-8"><title>远程站存储异常</title>'
        . '<div style="max-width:640px;margin:60px auto;font:15px/1.6 system-ui,Microsoft YaHei,sans-serif">'
        . '<h1 style="font-size:18px">远程站读不到数据文件</h1>'
        . '<p style="color:#b45309">' . cx_h($storageError) . '</p>'
        . '<p>多半是 <code>data/</code> 里的文件被改成了别的属主（例如用 root 跑过命令行脚本）。'
        . '在服务器上执行一次修复即可：</p>'
        . '<pre style="background:#f4f6f8;padding:12px;border-radius:8px">'
        . 'chown -R www:www ' . cx_h(CX_DATA_DIR) . "\n"
        . 'chmod 750 ' . cx_h(CX_DATA_DIR) . "\n"
        . 'chmod 640 ' . cx_h(CX_DATA_DIR) . '/*.php</pre>'
        . '<p>修好后刷新本页；数据没有被删除。</p></div>';
    exit;
}

if (empty($_SESSION['csrf'])) {
    $_SESSION['csrf'] = bin2hex(random_bytes(16));
}
$csrf = $_SESSION['csrf'];
$batchPreview = null;

function cx_redirect(string $message): void
{
    $_SESSION['flash'] = $message;
    header('Location: ' . strtok($_SERVER['REQUEST_URI'], '?'));
    exit;
}

function cx_require_csrf(string $csrf): void
{
    if (!hash_equals($csrf, (string)($_POST['csrf'] ?? ''))) {
        http_response_code(400);
        exit('CSRF 校验失败，请刷新页面重试。');
    }
}

function cx_require_login(bool $loggedIn): void
{
    if (!$loggedIn) {
        http_response_code(403);
        exit('未登录。');
    }
}

/**
 * 管理页可编辑字段：插件配置 + core（含几个常用空项，方便第一次添加）。
 * 每项都是 [字段名, 原文]，字段名直接进 f_name[]，不改写成别的 form name。
 */
function cx_edit_fields(array $device): array
{
    $flat = cx_flat_snapshot($device);
    $groups = ['plugins' => [], 'core' => []];

    foreach (CX_ALLOWED_PLUGINS as $key) {
        $groups['plugins'][] = [$key, $flat[$key] ?? ''];
    }

    $groups['core'][] = [CX_CORE_SETTINGS_TREE_KEY, $flat[CX_CORE_SETTINGS_TREE_KEY] ?? ''];

    $profiles = is_array($device['core'][CX_CORE_PROFILES] ?? null)
        ? array_keys($device['core'][CX_CORE_PROFILES]) : [];
    foreach (array_values(array_unique(array_merge($profiles, ['YBH.json']))) as $name) {
        $key = CX_CORE_PROFILES_PREFIX . $name;
        $groups['core'][] = [$key, $flat[$key] ?? ''];
    }

    $layouts = is_array($device['core'][CX_CORE_LAYOUTS] ?? null)
        ? array_keys($device['core'][CX_CORE_LAYOUTS]) : [];
    foreach (array_values(array_unique(array_merge($layouts, ['Default.json', 'offclass.json']))) as $name) {
        $key = CX_CORE_LAYOUTS_PREFIX . $name;
        $groups['core'][] = [$key, $flat[$key] ?? ''];
    }
    return $groups;
}

/** 选中某台设备：写进 state，供刷新后保持。 */
function cx_select(array &$state, string $name): void
{
    if ($name !== '' && isset($state['devices'][$name])) {
        $state['selected'] = $name;
        cx_save_state($state);
    }
}

/** 把指令返回的 data 渲染成可折叠的 JSON；没有数据时返回空串。 */
function cx_result_data_html($data): string
{
    if ($data === null || $data === '') return '';
    $json = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_PRETTY_PRINT);
    if ($json === false) return '';
    return '<details style="margin-top:4px"><summary>返回数据</summary>'
        . '<pre style="max-height:240px;overflow:auto;background:var(--bg);border:1px solid var(--line);'
        . 'padding:8px;border-radius:6px;font-size:11.5px">' . cx_h($json) . '</pre></details>';
}

/** 解析「保留差异键」文本：每行 file:path，或全局 path。 */
function cx_preserve_paths(string $raw): array
{
    $out = [];
    foreach (preg_split('/\R/u', $raw) ?: [] as $line) {
        $line = trim($line);
        if ($line === '' || str_starts_with($line, '#')) continue;
        $out[] = $line;
    }
    return array_values(array_unique($out));
}

/** 取某个文件适用的保留路径（file:path 精确匹配文件，裸 path 对所有文件生效）。 */
function cx_preserve_for_file(array $preserve, string $file): array
{
    $out = [];
    foreach ($preserve as $item) {
        $pos = strpos($item, ':');
        if ($pos === false) {
            $out[] = $item;
        } elseif (substr($item, 0, $pos) === $file) {
            $out[] = substr($item, $pos + 1);
        }
    }
    return $out;
}

/** 深度合并 source 到 target，preserve 中的路径保留 target 原值。 */
function cx_json_merge_keep(array $source, array $target, array $preserve, string $prefix = ''): array
{
    foreach ($source as $key => $value) {
        $path = $prefix === '' ? (string)$key : $prefix . '.' . $key;
        if (in_array($path, $preserve, true) && array_key_exists($key, $target)) continue;

        if (is_array($value) && !array_is_list($value)
            && isset($target[$key]) && is_array($target[$key]) && !array_is_list($target[$key])) {
            $target[$key] = cx_json_merge_keep($value, $target[$key], $preserve, $path);
        } else {
            $target[$key] = $value;
        }
    }
    return $target;
}

/** 语义等价的 JSON 用同一串比较，避免仅缩进不同被当成变更。 */
function cx_json_canonical(string $raw): string
{
    $decoded = json_decode($raw, true);
    return $decoded === null && trim($raw) !== 'null'
        ? $raw
        : (string)json_encode($decoded, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
}

/** 把一个设备的 flat 快照按「source 覆盖 target、preserve 保留差异」合并。 */
function cx_batch_merge_flat(array $source, array $target, array $preserve): array
{
    $out = $target;
    foreach ($source as $file => $raw) {
        $paths = cx_preserve_for_file($preserve, (string)$file);
        $src = json_decode($raw, true);
        if (!is_array($src) || array_is_list($src)) {
            if (in_array('', $paths, true) && isset($target[$file])) continue;
            $out[$file] = $raw;
            continue;
        }

        $dst = [];
        if (isset($target[$file])) {
            $decoded = json_decode((string)$target[$file], true);
            if (is_array($decoded) && !array_is_list($decoded)) $dst = $decoded;
        }
        $merged = cx_json_merge_keep($src, $dst, $paths);
        $encoded = (string)json_encode($merged, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_PRETTY_PRINT);
        $out[$file] = (isset($target[$file]) && cx_json_canonical($encoded) === cx_json_canonical((string)$target[$file]))
            ? $target[$file]
            : $encoded;
    }
    return $out;
}

if ($_SERVER['REQUEST_METHOD'] === 'POST') {
    $action = (string)($_POST['action'] ?? '');

    if ($action === 'setup' && $needsSetup) {
        cx_require_csrf($csrf);
        $password = (string)($_POST['password'] ?? '');
        if (strlen($password) < 8) {
            cx_redirect('管理员密码至少 8 位。');
        }
        $config['admin_password'] = password_hash($password, PASSWORD_DEFAULT);
        $config['api_token'] = cx_new_token();
        $config['hmac_secret'] = cx_new_token(32);
        if (!cx_save_config($config)) {
            cx_redirect('写入配置失败，请检查 data 目录权限。');
        }
        $_SESSION['cx_ok'] = true;
        session_regenerate_id(true);
        cx_redirect('初始化完成。下面的访问令牌与签名密钥需要填进 ClassExland 的远程控制页。');
    }

    if ($action === 'login') {
        cx_require_csrf($csrf);
        if (password_verify((string)($_POST['password'] ?? ''), (string)$config['admin_password'])) {
            $_SESSION['cx_ok'] = true;
            session_regenerate_id(true);
            cx_redirect('已登录。');
        }
        usleep(300000);
        cx_redirect('密码不正确。');
    }

    if ($action === 'logout') {
        cx_require_csrf($csrf);
        $_SESSION = [];
        session_destroy();
        header('Location: ' . strtok($_SERVER['REQUEST_URI'], '?'));
        exit;
    }

    cx_require_login($loggedIn);
    cx_require_csrf($csrf);

    if ($action === 'device_create') {
        $name = cx_device_name((string)($_POST['name'] ?? ''));
        if (!cx_device_name_ok($name)) {
            cx_redirect('设备名只能用中英文、数字、空格与 -_.()，最长 40 个字符。');
        }
        if (isset($state['devices'][$name])) {
            cx_redirect('已经有一台叫「' . $name . '」的设备了。');
        }
        $device = cx_default_device();
        $device['note'] = mb_substr(trim((string)($_POST['note'] ?? '')), 0, 60);
        $device['created_at'] = date('Y-m-d H:i:s');
        $state['devices'][$name] = $device;
        $state['selected'] = $name;
        cx_save_state($state);
        cx_log_request('device_create', 200, $name);
        cx_redirect('已新增设备「' . $name . '」，客户端把设备名填成它就能拿到这份配置。');
    }

    if ($action === 'device_rename') {
        $from = cx_device_name((string)($_POST['from'] ?? ''));
        $to   = cx_device_name((string)($_POST['to'] ?? ''));
        if (!isset($state['devices'][$from])) {
            cx_redirect('设备「' . $from . '」不存在。');
        }
        if (!cx_device_name_ok($to)) {
            cx_redirect('新设备名不合法。');
        }
        if ($to !== $from && isset($state['devices'][$to])) {
            cx_redirect('已经有一台叫「' . $to . '」的设备了。');
        }
        $state['devices'][$to] = $state['devices'][$from];
        if ($to !== $from) {
            unset($state['devices'][$from]);
        }
        $state['selected'] = $to;
        cx_save_state($state);
        cx_log_request('device_rename', 200, $from . ' -> ' . $to);
        cx_redirect('设备名已改为「' . $to . '」。记得把客户端的设备名也改过来。');
    }

    if ($action === 'device_clone') {
        $from = cx_device_name((string)($_POST['from'] ?? ''));
        $to   = cx_device_name((string)($_POST['to'] ?? ''));
        if (!isset($state['devices'][$from])) {
            cx_redirect('作为模板的设备不存在。');
        }
        if (!cx_device_name_ok($to)) {
            cx_redirect('新设备名不合法。');
        }
        if (isset($state['devices'][$to])) {
            cx_redirect('已经有一台叫「' . $to . '」的设备了。');
        }
        $src = $state['devices'][$from];
        $dev = cx_default_device();
        $dev['note']       = '复制自「' . $from . '」';
        $dev['created_at'] = date('Y-m-d H:i:s');
        $dev['files']      = $src['files'] ?? [];
        $dev['core']       = $src['core'] ?? [];
        $dev['commands']   = $src['commands'] ?? [];
        $flat = cx_flat_snapshot($dev);
        $baseHashes = cx_core_base_hashes($dev);
        if ($flat) {
            // 复制出来的算一次新发布：有自己的版本与 etag，客户端才会认为有变化。
            $dev['version']    = date('Ymd-His') . '-' . substr(bin2hex(random_bytes(2)), 0, 4);
            $dev['updated_at'] = date('Y-m-d H:i:s');
            $head = cx_tree_hash($flat);
            $dev['etag']       = substr(hash('sha256', cx_build_manifest($dev, $to, $head)), 0, 12);
        }
        $state['devices'][$to] = $dev;
        $state['selected'] = $to;
        if ($flat) {
            cx_commit_snapshot($history, $to, $flat, '复制自「' . $from . '」', '管理员', '', $baseHashes);
            cx_save_history($history);
        }
        cx_save_state($state);
        cx_log_request('device_clone', 200, $from . ' -> ' . $to);
        cx_redirect('已复制成「' . $to . '」，记得把客户端的设备名也改成它。');
    }

    if ($action === 'device_delete') {
        $name = cx_device_name((string)($_POST['name'] ?? ''));
        if (!isset($state['devices'][$name])) {
            cx_redirect('设备不存在。');
        }
        if (trim((string)($_POST['confirm'] ?? '')) !== $name) {
            cx_redirect('删除确认不匹配，未执行。请把设备名原样填进确认框。');
        }
        unset($state['devices'][$name]);
        unset($history['devices'][$name]);
        cx_gc_blobs($history);
        if (($state['selected'] ?? '') === $name) {
            $state['selected'] = '';
        }
        cx_save_state($state);
        cx_save_history($history);
        cx_log_request('device_delete', 200, $name);
        cx_redirect('设备「' . $name . '」及其快照已删除。');
    }

    if ($action === 'device_select') {
        cx_select($state, cx_device_name((string)($_POST['name'] ?? '')));
        cx_redirect('已切换到该设备。');
    }

    if ($action === 'publish') {
        $name = cx_device_name((string)($_POST['device'] ?? ''));
        if (!isset($state['devices'][$name])) {
            cx_redirect('设备不存在，未发布。');
        }

        // 字段用平行数组 f_name[]/f_content[]，避免按文件名拼字段时 . / - 撞名。
        $postNames = $_POST['f_name'] ?? [];
        $postContents = $_POST['f_content'] ?? [];
        if (!is_array($postNames) || !is_array($postContents)) {
            cx_redirect('表单格式不合法，未发布。');
        }
        $flat = [];
        $errors = [];
        foreach ($postNames as $i => $key) {
            $key = (string)$key;
            if (!cx_is_allowed_key($key)) {
                $errors[] = $key . ' 不在白名单';
                continue;
            }
            $raw = trim((string)($postContents[$i] ?? ''));
            if ($raw === '') continue;
            if (strlen($raw) > CX_MAX_BODY) {
                $errors[] = $key . ' 超过 2 MB';
                continue;
            }
            if (!cx_is_json($raw)) {
                $errors[] = $key . ' 不是合法 JSON';
                continue;
            }
            if (strpos($key, 'core.') === 0 && cx_json_has_forbidden_key($raw)) {
                $errors[] = $key . ' 命中禁止键';
                continue;
            }
            $flat[$key] = $raw;
        }

        if ($errors) {
            cx_redirect('未发布：' . implode('；', $errors));
        }

        $head = cx_tree_hash($flat);
        $version = cx_publish_files($state, $name, $flat, $head);
        $parent  = (string)($history['devices'][$name]['head'] ?? '');
        cx_commit_snapshot($history, $name, $flat, (string)($_POST['message'] ?? '管理页发布'), '管理员', $parent);
        if (!cx_save_state($state) || !cx_save_history($history)) {
            cx_redirect('写入状态失败，请检查 data 目录权限。');
        }
        cx_log_request('publish', 200, $name . ' version=' . $version . ' files=' . count($flat));
        cx_redirect('已为「' . $name . '」发布版本 ' . $version . '，该设备下次同步即生效。');
    }

    if ($action === 'batch_publish') {
        $source = cx_device_name((string)($_POST['source'] ?? ''));
        if (!isset($state['devices'][$source])) {
            cx_redirect('模板设备不存在，未发布。');
        }
        $rawTargets = $_POST['targets'] ?? [];
        if (!is_array($rawTargets)) $rawTargets = [];
        $targets = [];
        foreach ($rawTargets as $t) {
            $t = cx_device_name((string)$t);
            if ($t !== '' && $t !== $source && isset($state['devices'][$t])) $targets[] = $t;
        }
        $targets = array_values(array_unique($targets));
        if ($targets === []) {
            cx_redirect('至少选一台目标设备，且不能只选模板自己。');
        }

        $preserveRaw = trim((string)($_POST['preserve'] ?? ''));
        $preserve = cx_preserve_paths($preserveRaw);
        $message = mb_substr(trim((string)($_POST['message'] ?? '')), 0, 120);
        if ($message === '') $message = '批量发布：来自「' . $source . '」';
        $preview = !empty($_POST['preview']);

        $sourceFlat = cx_flat_snapshot($state['devices'][$source]);
        if ($sourceFlat === []) {
            cx_redirect('模板设备「' . $source . '」还没有任何配置，先发布一次再批量。');
        }

        $results = [];
        foreach ($targets as $target) {
            $before = cx_flat_snapshot($state['devices'][$target]);
            $merged = cx_batch_merge_flat($sourceFlat, $before, $preserve);
            $changed = [];
            foreach ($merged as $file => $raw) {
                if (!array_key_exists($file, $before)
                    || cx_json_canonical((string)$raw) !== cx_json_canonical((string)$before[$file])) {
                    $changed[] = (string)$file;
                }
            }

            $version = '';
            if (!$preview && $changed !== []) {
                $head = cx_tree_hash($merged);
                $version = cx_publish_files($state, $target, $merged, $head);
                $parent = (string)($history['devices'][$target]['head'] ?? '');
                cx_commit_snapshot($history, $target, $merged, $message, '批量发布', $parent);
            }
            $results[] = [
                'device'  => $target,
                'changed' => $changed,
                'version' => $version,
            ];
        }

        if ($preview) {
            $batchPreview = [
                'source' => $source,
                'targets' => $targets,
                'preserve' => $preserveRaw,
                'message' => $message,
                'results' => $results,
            ];
        } else {
            $state['selected'] = $source;
            if (!cx_save_state($state) || !cx_save_history($history)) {
                cx_redirect('批量发布写入失败，请检查 data 目录权限。');
            }
            $changedCount = array_sum(array_map(static fn($r) => count($r['changed']), $results));
            cx_log_request('batch_publish', 200, $source . ' -> ' . implode(',', $targets) . ' files=' . $changedCount);
            cx_redirect('已从「' . $source . '」批量发布到 ' . count($targets) . ' 台设备，共更新 ' . $changedCount . ' 个文件。');
        }
    }

    if ($action === 'command_add') {
        $name = (string)($_POST['device'] ?? '');
        $allDevices = $name === '*';
        if (!$allDevices && !isset($state['devices'][cx_device_name($name)])) {
            cx_redirect('设备不存在，未加入队列。');
        }
        $command = trim((string)($_POST['command'] ?? ''));
        $argsRaw = trim((string)($_POST['args'] ?? ''));
        // 命令名来自共享命令层（CLI 与远程队列同一套），允许任意合法命令，不锁死在预设下拉里。
        if ($command === '' || strlen($command) > 80 || preg_match('/^[a-z][a-z0-9.]*$/i', $command) !== 1) {
            cx_redirect('指令名不合法：用小写字母与点，例如 layout.switch。');
        }
        $args = [];
        if ($argsRaw !== '') {
            $decoded = json_decode($argsRaw, true);
            if (!is_array($decoded)) {
                cx_redirect('参数必须是 JSON 对象，例如 {"to":"class"}。');
            }
            foreach ($decoded as $k => $v) {
                if (!is_scalar($v) && $v !== null) {
                    cx_redirect('参数值只能是字符串或数字。');
                }
                $args[(string)$k] = $v === null ? '' : (string)$v;
            }
        }

        // 计划执行：not_before 留空立即执行；expires_minutes=0 表示永久有效。
        $notBeforeRaw = trim((string)($_POST['not_before'] ?? ''));
        $notBefore = '';
        if ($notBeforeRaw !== '') {
            $ts = strtotime(str_replace('T', ' ', $notBeforeRaw));
            if ($ts === false) cx_redirect('执行时间格式不正确。');
            $notBefore = date('Y-m-d H:i:s', $ts);
        }
        $expiresMinutes = (int)($_POST['expires_minutes'] ?? 1440);
        if ($expiresMinutes < 0) $expiresMinutes = 0;
        if ($expiresMinutes > 10080) $expiresMinutes = 10080;
        $expiresBase = $notBefore !== '' ? max(time(), (int)strtotime($notBefore)) : time();
        $expiresAt = $expiresMinutes > 0
            ? date('Y-m-d H:i:s', $expiresBase + $expiresMinutes * 60)
            : '';

        $targets = $allDevices ? array_keys($state['devices']) : [cx_device_name($name)];
        foreach ($targets as $target) {
            if (!isset($state['devices'][$target])) continue;
            $state['devices'][$target]['commands'][] = [
                'id'      => bin2hex(random_bytes(12)),
                'command' => $command,
                'args'    => $args,
                'apply'   => !empty($_POST['apply']),
                'dryRun'  => false,
                'not_before' => $notBefore,
                'expires_at' => $expiresAt,
            ];
            $state['devices'][$target]['updated_at'] = date('Y-m-d H:i:s');
            // 同时前进版本号：老客户端没有 command.php 轮询，仍能从清单里拿到指令。
            $state['devices'][$target]['version'] = date('Ymd-His') . '-' . substr(bin2hex(random_bytes(2)), 0, 4);
            $targetHead = cx_tree_hash(cx_flat_snapshot($state['devices'][$target]));
            $state['devices'][$target]['etag'] = substr(
                hash('sha256', cx_build_manifest($state['devices'][$target], $target, $targetHead)), 0, 12
            );
        }
        if (!cx_save_state($state)) cx_redirect('写入状态失败，请检查 data 目录权限。');
        cx_log_request('command_add', 200, implode(',', $targets) . ' ' . $command);
        cx_redirect('已给 ' . count($targets) . ' 台设备加入指令：' . $command . '（客户端命令轮询默认 10 秒内执行）');
    }

    if ($action === 'command_clear') {
        $name = cx_device_name((string)($_POST['device'] ?? ''));
        if (!isset($state['devices'][$name])) {
            cx_redirect('设备不存在，未清空。');
        }
        $state['devices'][$name]['commands'] = [];
        $state['devices'][$name]['version'] = date('Ymd-His') . '-' . substr(bin2hex(random_bytes(2)), 0, 4);
        $state['devices'][$name]['updated_at'] = date('Y-m-d H:i:s');
        $clearHead = cx_tree_hash(cx_flat_snapshot($state['devices'][$name]));
        $state['devices'][$name]['etag'] = substr(
            hash('sha256', cx_build_manifest($state['devices'][$name], $name, $clearHead)), 0, 12
        );
        cx_save_state($state);
        cx_log_request('command_clear', 200, $name);
        cx_redirect('「' . $name . '」的指令队列已清空。');
    }

    if ($action === 'settings_security') {
        $newToken = trim((string)($_POST['api_token'] ?? ''));
        if ($newToken === '') {
            $newToken = cx_new_token();
        }
        $config['api_token'] = $newToken;

        if (!empty($_POST['clear_hmac'])) {
            $config['hmac_secret'] = '';
        } elseif (trim((string)($_POST['hmac_secret'] ?? '')) !== '') {
            $config['hmac_secret'] = trim((string)$_POST['hmac_secret']);
        }

        $newPassword = (string)($_POST['new_password'] ?? '');
        if ($newPassword !== '') {
            if (strlen($newPassword) < 8) {
                cx_redirect('新密码至少 8 位。');
            }
            if (!password_verify((string)($_POST['current_password'] ?? ''), (string)$config['admin_password'])) {
                cx_redirect('当前密码不正确，安全设置未修改。');
            }
            $config['admin_password'] = password_hash($newPassword, PASSWORD_DEFAULT);
        }

        if (!cx_save_config($config)) {
            cx_redirect('写入配置失败，请检查 data 目录权限。');
        }
        cx_log_request('settings', 200, '');
        cx_redirect('安全设置已保存。改了令牌或密钥后，记得在客户端同步更新。');
    }

    if ($action === 'policy_save') {
        $policy = (string)($_POST['upload_policy'] ?? 'review');
        $config['upload_policy'] = $policy === 'auto' ? 'auto' : 'review';
        // 发布模式：review=上传一律待审；auto=上传即发版。缺省按 review（安全默认）。
        $publishMode = (string)($_POST['publishMode'] ?? 'review');
        $config['publishMode'] = $publishMode === 'auto' ? 'auto' : 'review';
        if (!cx_save_config($config)) cx_redirect('写入配置失败，请检查 data 目录权限。');
        cx_log_request('policy', 200, 'upload=' . $config['upload_policy'] . ' publish=' . $config['publishMode']);
        if ($config['publishMode'] === 'auto') {
            cx_redirect('已保存：发布模式「自动」——上传会立即生成新版本（base 不一致时仍按冲突策略处理）。');
        }
        cx_redirect('已保存：发布模式「人工发布」——所有上传先进入待审队列，在管理页点「采用」才会发版。');
    }

    if ($action === 'pending_accept') {
        $name = cx_device_name((string)($_POST['device'] ?? ''));
        $id   = (string)($_POST['id'] ?? '');
        if (!isset($history['devices'][$name]['pending'])) cx_redirect('待审队列不存在。');
        $target = null;
        foreach ($history['devices'][$name]['pending'] as $p) {
            if (hash_equals((string)($p['id'] ?? ''), $id)) { $target = $p; break; }
        }
        if ($target === null) cx_redirect('找不到这条待审上传。');

        // 待审上传的 tree 也是摊平视图（含 core 命名空间键），用 blob 还原后整份采用。
        $targetTree = is_array($target['tree'] ?? null) ? $target['tree'] : [];
        $flat = cx_commit_files($history, ['tree' => $targetTree]);
        $baseHashes = is_array($target['baseHashes'] ?? null) ? $target['baseHashes'] : [];
        $parent = (string)($history['devices'][$name]['head'] ?? '');
        $head = cx_tree_hash($flat);
        $newVersion = cx_new_version();
        $historyBefore = $history;
        $stateBefore = $state;

        // 发布三件套：新 commit → head 指向它 → state 写新快照并 bump version / updated_at。
        $commit = cx_commit_snapshot(
            $history, $name, $flat,
            '采用待审上传：' . (string)($target['message'] ?? ''), '管理员', $parent, $baseHashes, $newVersion
        );
        cx_publish_files($state, $name, $flat, $head, $baseHashes, $newVersion);
        $history['devices'][$name]['pending'] = array_values(array_filter(
            $history['devices'][$name]['pending'],
            static fn($p) => (string)($p['id'] ?? '') !== $id
        ));
        if (!cx_save_history($history)) {
            $history = $historyBefore;
            $state = $stateBefore;
            cx_redirect('发布历史写入失败，当前快照未变更，待审条目仍保留。');
        }
        if (!cx_save_state($state)) {
            cx_save_history($historyBefore);
            $history = $historyBefore;
            $state = $stateBefore;
            cx_redirect('发布快照写入失败，已补偿恢复历史，当前快照未变更。');
        }
        cx_log_request('pending-accept', 200,
            $name . ' pending=' . substr($id, 0, 10) . ' commit=' . substr($commit['id'], 0, 10) . ' version=' . $newVersion);
        cx_redirect('已采用这次上传并发布新版本 ' . $newVersion . '（所有客户端下次轮询会同步；旧版本仍可回滚）。');
    }

    if ($action === 'pending_reject') {
        $name = cx_device_name((string)($_POST['device'] ?? ''));
        $id   = (string)($_POST['id'] ?? '');
        $history['devices'][$name]['pending'] = array_values(array_filter(
            $history['devices'][$name]['pending'] ?? [],
            static fn($p) => (string)($p['id'] ?? '') !== $id
        ));
        if (!cx_save_history($history)) cx_redirect('写入失败，请检查 data 目录权限。');
        cx_log_request('pending-reject', 200, $name . ' ' . substr($id, 0, 10));
        cx_redirect('已丢弃这次待审上传，当前快照未改动。');
    }

    if ($action === 'history_rollback') {
        $name = cx_device_name((string)($_POST['device'] ?? ''));
        $id   = (string)($_POST['id'] ?? '');
        $target = null;
        foreach ($history['devices'][$name]['commits'] ?? [] as $c) {
            if (hash_equals((string)($c['id'] ?? ''), $id)) { $target = $c; break; }
        }
        if ($target === null) cx_redirect('找不到这个版本。');

        if (!cx_commit_tree_complete($history, $target)) cx_redirect('目标版本内容不完整，已拒绝回滚。');
        $flat = cx_commit_files($history, $target);
        $baseHashes = is_array($target['baseHashes'] ?? null) ? $target['baseHashes'] : [];
        $parent = (string)($history['devices'][$name]['head'] ?? '');
        $head = cx_tree_hash($flat);
        $newVersion = cx_new_version();
        $historyBefore = $history;
        $stateBefore = $state;
        $commit = cx_commit_snapshot(
            $history, $name, $flat, '回滚到 ' . substr($id, 0, 10), '管理员', $parent, $baseHashes, $newVersion
        );
        cx_publish_files($state, $name, $flat, $head, $baseHashes, $newVersion);
        if (!cx_save_history($history)) {
            $history = $historyBefore;
            $state = $stateBefore;
            cx_redirect('回滚历史写入失败，当前快照未变更。');
        }
        if (!cx_save_state($state)) {
            cx_save_history($historyBefore);
            $history = $historyBefore;
            $state = $stateBefore;
            cx_redirect('回滚快照写入失败，已补偿恢复历史。');
        }
        cx_log_request('rollback', 200, $name . ' -> ' . substr($id, 0, 10));
        cx_redirect('已回滚到该版本；这次回滚本身也是一条新提交，可以再滚回来。');
    }
}

$flash = (string)($_SESSION['flash'] ?? '');
unset($_SESSION['flash']);

$names    = cx_device_names($state);
$offlineNames = array_values(array_filter($names, static function (string $n) use ($state): bool {
    return !cx_device_online($state['devices'][$n]);
}));
$requested = cx_device_name((string)($_GET['device'] ?? ''));
$selected  = $requested !== '' && isset($state['devices'][$requested])
    ? $requested
    : (string)($state['selected'] ?? '');
if ($selected === '' || !isset($state['devices'][$selected])) {
    $selected = $names[0] ?? '';
}
$device = $selected !== '' ? $state['devices'][$selected] : null;
$devHistory = $history['devices'][$selected] ?? ['head' => '', 'commits' => [], 'pending' => []];
$commits = array_reverse($devHistory['commits'] ?? []);
$pendingList = $devHistory['pending'] ?? [];
$policy = (string)($config['upload_policy'] ?? 'review');
$publishMode = cx_publish_mode($config);

$base = cx_current_url();
$manifestPath = rtrim(dirname($_SERVER['PHP_SELF']), '/\\') . '/manifest.php';
$manifestUrl  = $base . $manifestPath . ($selected !== '' ? '?device=' . rawurlencode($selected) : '');
$token = (string)$config['api_token'];
$hmac  = (string)$config['hmac_secret'];
?>
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ClassExland 远程站</title>
<style>
  :root{color-scheme:light dark;--bg:#f4f6f8;--card:#fff;--fg:#1b1f24;--muted:#6a737d;--line:#e2e6ea;--accent:#2f6fed;--ok:#1a7f37;--warn:#b45309;--danger:#c0392b}
  @media (prefers-color-scheme:dark){:root{--bg:#14171a;--card:#1c2024;--fg:#e9edf2;--muted:#98a2ad;--line:#2a3036;--accent:#6b9dff;--ok:#4ac26b;--warn:#f0b429;--danger:#ff7b72}}
  *{box-sizing:border-box}
  body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.55 system-ui,"Segoe UI","Microsoft YaHei",sans-serif}
  .wrap{max-width:1020px;margin:0 auto;padding:28px 18px 64px}
  header{display:flex;align-items:baseline;gap:10px;margin-bottom:16px;flex-wrap:wrap}
  header h1{font-size:19px;margin:0}
  .tag{font-size:12px;color:var(--muted);border:1px solid var(--line);border-radius:99px;padding:2px 9px}
  .tag.on{color:var(--ok);border-color:currentColor}
  .card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:18px;margin-bottom:14px}
  h2{font-size:15px;margin:0 0 10px}
  h3{font-size:13px;margin:16px 0 6px;color:var(--muted)}
  .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:12px}
  .stat{background:var(--bg);border:1px solid var(--line);border-radius:10px;padding:10px 12px}
  .stat b{display:block;font-size:16px;margin-top:2px;word-break:break-all}
  .muted{color:var(--muted);font-size:13px}
  textarea,input[type=text],input[type=password],select{width:100%;font:inherit;padding:9px 10px;border-radius:9px;border:1px solid var(--line);background:var(--bg);color:var(--fg)}
  textarea{font-family:Consolas,Menlo,monospace;font-size:12.5px;line-height:1.5;min-height:120px;resize:vertical}
  label{display:block;font-size:13px;color:var(--muted);margin:10px 0 4px}
  button{font:inherit;padding:8px 13px;border-radius:9px;border:1px solid var(--line);background:var(--card);color:var(--fg);cursor:pointer}
  button:hover{border-color:var(--accent)}
  button.primary{background:var(--accent);border-color:var(--accent);color:#fff}
  button.danger{color:var(--danger);border-color:var(--danger)}
  .row{display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-top:10px}
  .flash{background:color-mix(in srgb,var(--ok) 12%,transparent);border:1px solid color-mix(in srgb,var(--ok) 40%,var(--line));color:var(--fg);padding:10px 12px;border-radius:10px;margin-bottom:14px}
  table{width:100%;border-collapse:collapse;font-size:13px}
  th,td{text-align:left;padding:7px 6px;border-bottom:1px dashed var(--line);vertical-align:middle}
  tr.self{background:color-mix(in srgb,var(--accent) 8%,transparent)}
  code{font-family:Consolas,Menlo,monospace;font-size:12.5px;word-break:break-all}
  .kv{display:grid;grid-template-columns:110px 1fr;gap:6px 12px;font-size:13.5px;align-items:center}
  .kv span{color:var(--muted)}
  .pill{display:inline-block;font-size:12px;padding:1px 8px;border-radius:99px;border:1px solid var(--line);color:var(--muted)}
  details summary{cursor:pointer;color:var(--muted);font-size:13px}
  .inline{display:inline-flex;gap:6px;align-items:center}
  .inline input[type=text]{width:auto;min-width:120px;padding:5px 8px;font-size:13px}
  .inline button{padding:5px 9px;font-size:13px}
</style>
</head>
<body>
<div class="wrap">
  <header>
    <h1>ClassExland 远程站</h1>
    <span class="tag">配置下发与指令队列</span>
    <?php if ($loggedIn): ?><span class="tag">已登录</span><?php endif; ?>
    <?php if ($selected !== ''): ?><span class="tag on">当前设备：<?= cx_h($selected) ?></span><?php endif; ?>
  </header>

  <?php if ($flash !== ''): ?><div class="flash"><?= cx_h($flash) ?></div><?php endif; ?>

  <?php if ($loggedIn && $offlineNames !== []): ?>
    <div class="flash" style="background:color-mix(in srgb,var(--danger) 12%,transparent);border-color:color-mix(in srgb,var(--danger) 45%,var(--line))">
      <strong>离线告警：</strong><?= cx_h(implode('、', $offlineNames)) ?> 超过 10 分钟没有心跳。
      请检查教室电脑是否开机、ClassIsland 是否在运行、网络与远程控制是否启用。
    </div>
  <?php endif; ?>

  <?php if ($needsSetup): ?>
    <section class="card">
      <h2>首次初始化</h2>
      <p class="muted">设置一个管理员密码。系统会同时生成访问令牌与签名密钥，稍后填进 ClassExland 的「远程控制」页。</p>
      <form method="post">
        <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
        <input type="hidden" name="action" value="setup">
        <label>管理员密码（至少 8 位）</label>
        <input type="password" name="password" required minlength="8" autocomplete="new-password">
        <div class="row"><button class="primary" type="submit">初始化</button></div>
      </form>
    </section>
  <?php elseif (!$loggedIn): ?>
    <section class="card">
      <h2>登录</h2>
      <form method="post">
        <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
        <input type="hidden" name="action" value="login">
        <label>管理员密码</label>
        <input type="password" name="password" required autofocus autocomplete="current-password">
        <div class="row"><button class="primary" type="submit">登录</button></div>
      </form>
    </section>
  <?php else: ?>

  <section class="card">
    <h2>设备（每台教室电脑一份快照）</h2>
    <p class="muted">
      在这里按名字登记设备，比如「初一2班」「录播教室」。客户端的「设备名称」填成哪个名字，
      就只会拿到那一份快照和那一条指令队列，互相不干扰。客户端只要带着设备名来拉过一次，
      就会自动出现在下表里（最近访问时间会更新）。
    </p>

    <?php if (empty($names)): ?>
      <p class="muted">还没有任何设备，先在下面新增一台。</p>
    <?php else: ?>
      <table>
        <tr><th>设备</th><th>备注</th><th>状态</th><th>版本</th><th>文件 / 指令</th><th>最近拉取</th><th></th></tr>
        <?php foreach ($names as $name): $d = $state['devices'][$name]; ?>
          <tr class="<?= $name === $selected ? 'self' : '' ?>">
            <td><strong><?= cx_h($name) ?></strong></td>
            <td class="muted"><?= cx_h((string)($d['note'] ?? '')) ?: '—' ?></td>
            <?php $online = cx_device_online($d); ?>
            <td>
              <?php if ($online): ?>
                <span class="pill" style="color:var(--ok);border-color:currentColor">在线</span>
              <?php else: ?>
                <span class="pill" style="color:var(--danger);border-color:currentColor">离线</span>
              <?php endif; ?>
            </td>
            <td><code><?= cx_h(($d['version'] ?? '') !== '' ? (string)$d['version'] : '未发布') ?></code></td>
            <td><?= count($d['files'] ?? []) ?> / <?= count($d['commands'] ?? []) ?></td>
            <td class="muted">
              <?= cx_h(($d['last_seen'] ?? '') !== '' ? (string)$d['last_seen'] : '从未') ?>
              <?php if (($d['last_ip'] ?? '') !== ''): ?><br><span class="pill"><?= cx_h((string)$d['last_ip']) ?></span><?php endif; ?>
              <?php if (($d['last_version'] ?? '') !== ''): ?><br><span class="pill">插件 <?= cx_h((string)$d['last_version']) ?></span><?php endif; ?>
            </td>
            <td>
              <?php if ($name !== $selected): ?>
                <form method="post" style="display:inline">
                  <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
                  <input type="hidden" name="action" value="device_select">
                  <input type="hidden" name="name" value="<?= cx_h($name) ?>">
                  <button type="submit">切到这台</button>
                </form>
              <?php else: ?>
                <span class="pill">正在编辑</span>
              <?php endif; ?>
            </td>
          </tr>
        <?php endforeach; ?>
      </table>
    <?php endif; ?>

    <h3>新增设备</h3>
    <form method="post">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="device_create">
      <div class="grid">
        <div>
          <label>设备名（客户端要填同一个名字）</label>
          <input type="text" name="name" placeholder="初一2班" required maxlength="40">
        </div>
        <div>
          <label>备注（只给自己看）</label>
          <input type="text" name="note" placeholder="教室大屏 / 备用机" maxlength="60">
        </div>
      </div>
      <div class="row"><button class="primary" type="submit">新增设备</button></div>
    </form>

    <?php if ($selected !== ''): ?>
      <h3>重命名 / 删除「<?= cx_h($selected) ?>」</h3>
      <div class="row">
        <form method="post" class="inline">
          <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
          <input type="hidden" name="action" value="device_rename">
          <input type="hidden" name="from" value="<?= cx_h($selected) ?>">
          <input type="text" name="to" value="<?= cx_h($selected) ?>" maxlength="40" required>
          <button type="submit">改名</button>
        </form>
        <form method="post" class="inline">
          <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
          <input type="hidden" name="action" value="device_delete">
          <input type="hidden" name="name" value="<?= cx_h($selected) ?>">
          <input type="text" name="confirm" placeholder="输入设备名确认删除" required>
          <button class="danger" type="submit">删除</button>
        </form>
      </div>

      <h3>以「<?= cx_h($selected) ?>」为模板复制一台</h3>
      <p class="muted" style="margin:0 0 6px">几个班用同一份值日表 / 铃声时最省事：复制出来的设备自带同样的快照与指令队列，版本号是新的。</p>
      <form method="post" class="inline">
        <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
        <input type="hidden" name="action" value="device_clone">
        <input type="hidden" name="from" value="<?= cx_h($selected) ?>">
        <input type="text" name="to" placeholder="新设备名，例如 初一3班" maxlength="40" required>
        <button type="submit">复制</button>
      </form>
    <?php endif; ?>
  </section>

  <section class="card">
    <h2>客户端填这些<?= $selected !== '' ? '（设备：' . cx_h($selected) . '）' : '' ?></h2>
    <div class="kv">
      <span>服务器地址</span><div><code><?= cx_h($base) ?></code></div>
      <span>访问令牌</span><div><code><?= cx_h($token) ?></code></div>
      <span>设备名称</span><div><code><?= $selected !== '' ? cx_h($selected) : '（先新增一台设备）' ?></code></div>
      <span>签名密钥</span><div><code><?= $hmac === '' ? '（未启用）' : cx_h($hmac) ?></code></div>
    </div>
    <p class="muted">在 ClassExland →「远程控制」里填服务器地址、访问令牌和设备名称即可，清单地址会自动带上设备名。地址和令牌只显示给已登录的管理员。</p>
    <details>
      <summary>清单地址（调试用）</summary>
      <p class="muted"><code><?= cx_h($manifestUrl) ?></code></p>
    </details>
  </section>

  <?php if ($device !== null): ?>
  <?php $editFields = cx_edit_fields($device); ?>
  <section class="card">
    <h2>「<?= cx_h($selected) ?>」的配置快照</h2>
    <p class="muted">留空的文件不会写进这份快照（该设备保持原样）。core 项保存后由客户端按 baseHash 判断能否覆盖本地修改；这里发布会强制下发。保存后生成新版本，这台设备下次同步时应用。</p>
    <form method="post">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="publish">
      <input type="hidden" name="device" value="<?= cx_h($selected) ?>">
      <h3>插件配置</h3>
      <?php foreach ($editFields['plugins'] as [$key, $raw]): ?>
        <label><?= cx_h($key) ?></label>
        <input type="hidden" name="f_name[]" value="<?= cx_h($key) ?>">
        <textarea name="f_content[]" placeholder="留空表示不下发这个文件"><?= cx_h($raw !== '' ? cx_pretty($raw) : '') ?></textarea>
      <?php endforeach; ?>
      <h3>核心配置（ClassIsland）</h3>
      <?php foreach ($editFields['core'] as [$key, $raw]): ?>
        <label><?= cx_h($key) ?></label>
        <input type="hidden" name="f_name[]" value="<?= cx_h($key) ?>">
        <textarea name="f_content[]" placeholder="留空表示不下发这个文件"><?= cx_h($raw !== '' ? cx_pretty($raw) : '') ?></textarea>
      <?php endforeach; ?>
        <h3>说明（可选）</h3>
        <input type="text" name="message" placeholder="这次改了什么，例如：周一值日调整" maxlength="120">
        <div class="row"><button class="primary" type="submit">保存并发布到「<?= cx_h($selected) ?>」</button></div>
    </form>
  </section>

  <section class="card">
    <h2>批量发布到多个班级</h2>
    <p class="muted">
      以「<?= cx_h($selected) ?>」为模板，把配置合并到选中的设备：对象逐键合并，数组整体替换。
      「保留差异键」按 <code>文件:路径</code> 保留目标设备原值，例如
      <code>bell.json:className</code>、<code>core.profiles.YBH.json:name</code>；每行一个，<code>#</code> 开头忽略。
      不填则源设备的同名键会覆盖目标。默认先预览差异，确认后再发布。
    </p>
    <form method="post">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="batch_publish">
      <input type="hidden" name="source" value="<?= cx_h($selected) ?>">
      <div class="grid">
        <?php foreach ($names as $n): if ($n === $selected) continue; ?>
          <label style="margin:0;color:var(--fg)">
            <input type="checkbox" name="targets[]" value="<?= cx_h($n) ?>"> <?= cx_h($n) ?>
          </label>
        <?php endforeach; ?>
      </div>
      <label>保留差异键（每行 file:path）</label>
      <textarea name="preserve" style="min-height:80px" placeholder="bell.json:className&#10;core.profiles.YBH.json:name"><?= cx_h($batchPreview['preserve'] ?? '') ?></textarea>
      <label>提交说明（可选）</label>
      <input type="text" name="message" maxlength="120" value="<?= cx_h($batchPreview['message'] ?? '') ?>" placeholder="例如：10 月作息同步">
      <div class="row">
        <button type="submit" name="preview" value="1">预览差异</button>
        <button class="primary" type="submit">直接发布</button>
      </div>
    </form>

    <?php if (is_array($batchPreview)): ?>
      <h3>预览：<?= cx_h($batchPreview['source']) ?> → <?= count($batchPreview['targets']) ?> 台设备</h3>
      <table>
        <tr><th>目标设备</th><th>将更新的文件</th></tr>
        <?php foreach ($batchPreview['results'] as $r): ?>
          <tr>
            <td><strong><?= cx_h($r['device']) ?></strong></td>
            <td>
              <?php if ($r['changed'] === []): ?>
                <span class="muted">没有差异</span>
              <?php else: ?>
                <?php foreach ($r['changed'] as $f): ?><span class="pill"><?= cx_h($f) ?></span> <?php endforeach; ?>
              <?php endif; ?>
            </td>
          </tr>
        <?php endforeach; ?>
      </table>
      <form method="post" style="margin-top:10px">
        <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
        <input type="hidden" name="action" value="batch_publish">
        <input type="hidden" name="source" value="<?= cx_h($batchPreview['source']) ?>">
        <input type="hidden" name="preserve" value="<?= cx_h($batchPreview['preserve']) ?>">
        <input type="hidden" name="message" value="<?= cx_h($batchPreview['message']) ?>">
        <?php foreach ($batchPreview['targets'] as $t): ?>
          <input type="hidden" name="targets[]" value="<?= cx_h($t) ?>">
        <?php endforeach; ?>
        <button class="primary" type="submit">确认发布到 <?= count($batchPreview['targets']) ?> 台设备</button>
      </form>
    <?php endif; ?>
  </section>

  <section class="card">
    <h2>给设备下指令</h2>
    <p class="muted">指令与 CLI 共用命令层，命令名和参数原样下发。客户端有独立的命令轮询（默认 10 秒），不必等配置快照；按指令 id 去重，不会重复执行。选「所有设备」可一次群发。</p>
    <form method="post">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="command_add">
      <label>目标设备</label>
      <select name="device">
        <?php foreach ($names as $n): ?>
          <option value="<?= cx_h($n) ?>" <?= $n === $selected ? 'selected' : '' ?>><?= cx_h($n) ?></option>
        <?php endforeach; ?>
        <option value="*">所有设备（<?= count($names) ?> 台）</option>
      </select>
      <label>命令名（可手填任意合法命令）</label>
      <input type="text" id="cxCommand" name="command" list="cxCommandList" placeholder="layout.switch" required maxlength="80">
      <datalist id="cxCommandList">
        <option value="layout.switch"><option value="layout.current">
        <option value="bell.set"><option value="duty.rotate"><option value="duty.complete">
        <option value="activity.test"><option value="remote.sync"><option value="remote.status">
        <option value="remote.reload"><option value="app.restart">
        <option value="profile.switch"><option value="class.set"><option value="config.doctor">
      </datalist>
      <div class="row">
        <button type="button" onclick="document.getElementById('cxCommand').value='layout.switch';document.getElementById('cxArgs').value='{"to":"class"}'">切上课布局</button>
        <button type="button" onclick="document.getElementById('cxCommand').value='layout.switch';document.getElementById('cxArgs').value='{"to":"break"}'">切下课布局</button>
        <button type="button" onclick="document.getElementById('cxCommand').value='duty.rotate';document.getElementById('cxArgs').value='{}'">轮换值日</button>
        <button type="button" onclick="document.getElementById('cxCommand').value='remote.sync';document.getElementById('cxArgs').value='{}'">立即同步</button>
        <button type="button" onclick="document.getElementById('cxCommand').value='remote.reload';document.getElementById('cxArgs').value='{}'">重载配置</button>
        <button type="button" onclick="document.getElementById('cxCommand').value='app.restart';document.getElementById('cxArgs').value='{"delay":"5","confirm":"yes"}'">重启 ClassIsland</button>
      </div>
      <div class="row">
        <button type="button" onclick="cxAdvListRoster()">高级控制：列出 LuckyPicker 名单</button>
        <button type="button" onclick="cxAdvSetReading()">高级控制：设置学生读音…</button>
      </div>
      <p class="muted">「高级控制」仅对 remote.json 里 <code>EnableAdvancedControl=true</code> 的设备生效（默认关闭）；实际执行需勾选下方「真正执行」。失败不会自动重试，避免反复弹 UAC。</p>
      <label>参数（JSON 对象，值用字符串）</label>
      <textarea id="cxArgs" name="args" rows="3" style="width:100%;font-family:Consolas,monospace" placeholder='{"to":"class"} 或 {"index":"3","prep":"90"}'></textarea>
      <div class="grid">
        <div>
          <label>执行时间（留空立即；服务器时间）</label>
          <input type="datetime-local" name="not_before">
        </div>
        <div>
          <label>有效期（分钟，0=永久；默认 1440）</label>
          <input type="number" name="expires_minutes" value="1440" min="0" max="10080">
        </div>
      </div>
      <div class="row">
        <label style="margin:0"><input type="checkbox" name="apply" checked> 真正执行（不勾选只预览）</label>
        <button class="primary" type="submit">立即下发</button>
      </div>
    </form>

    <?php if (!empty($device['commands'])): ?>
      <table style="margin-top:14px">
        <tr><th>id</th><th>指令</th><th>参数</th><th>计划</th><th>执行</th><th>最近结果</th></tr>
        <?php foreach ($device['commands'] as $cmd): $last = is_array($cmd['last_result'] ?? null) ? $cmd['last_result'] : null; ?>
          <tr>
            <td><code><?= cx_h(substr((string)($cmd['id'] ?? ''), 0, 10)) ?></code></td>
            <td><code><?= cx_h((string)($cmd['command'] ?? '')) ?></code></td>
            <td><code><?= cx_h(json_encode($cmd['args'] ?? [], JSON_UNESCAPED_UNICODE)) ?></code></td>
            <td class="muted">
              <?= cx_h(($cmd['not_before'] ?? '') !== '' ? (string)$cmd['not_before'] : '立即') ?>
              <?= ($cmd['expires_at'] ?? '') !== '' ? '<br>至 ' . cx_h((string)$cmd['expires_at']) : '' ?>
            </td>
            <td><?= !empty($cmd['apply']) ? '是' : '预览' ?></td>
            <td class="muted">
              <?php if ($last !== null): ?>
                <span style="color:<?= !empty($last['ok']) ? 'var(--ok)' : 'var(--danger)' ?>"><?= !empty($last['ok']) ? '成功' : '失败' ?></span>
                <?= cx_h((string)($last['message'] ?? '')) ?>
                <br><span class="pill"><?= cx_h((string)($last['at'] ?? '')) ?></span>
                <?= cx_result_data_html($last['data'] ?? null) ?>
              <?php else: ?>
                等待执行
              <?php endif; ?>
              <?php if ((int)($cmd['attempts'] ?? 0) > 1): ?> · 第 <?= (int)$cmd['attempts'] ?> 次<?php endif; ?>
            </td>
          </tr>
        <?php endforeach; ?>
      </table>
      <form method="post" style="margin-top:10px">
        <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
        <input type="hidden" name="action" value="command_clear">
        <input type="hidden" name="device" value="<?= cx_h($selected) ?>">
        <button class="danger" type="submit">清空队列</button>
      </form>
    <?php endif; ?>

      <?php if (!empty($device['command_results'])): ?>
        <h3>最近执行结果</h3>
        <table>
          <tr><th>时间</th><th>指令</th><th>结果</th><th>说明</th></tr>
          <?php foreach (array_slice($device['command_results'], 0, 10) as $r): ?>
            <tr>
              <td class="muted"><?= cx_h((string)($r['at'] ?? '')) ?></td>
              <td><code><?= cx_h((string)($r['command'] ?? '')) ?></code></td>
              <td style="color:<?= !empty($r['ok']) ? 'var(--ok)' : 'var(--danger)' ?>"><?= !empty($r['ok']) ? '成功' : '失败' ?></td>
              <td class="muted"><?= cx_h((string)($r['message'] ?? '')) ?><?= cx_result_data_html($r['data'] ?? null) ?></td>
            </tr>
          <?php endforeach; ?>
        </table>
      <?php endif; ?>
  </section>

  <section class="card">
    <h2>版本历史（<?= cx_h($selected) ?>）</h2>
    <p class="muted">
      内容按 SHA-256 存成 blob，相同内容只存一份；每次变更生成一条带 parent 的提交与逐行 diff。
      当前 tree 哈希：<code><?= cx_h(substr(cx_tree_hash(cx_flat_snapshot($device)), 0, 16)) ?>…</code>
    </p>
    <?php if (empty($commits)): ?>
      <p class="muted">还没有提交。客户端上传第一次配置，或在上面「保存并发布」后就会出现。</p>
    <?php else: ?>
      <table>
        <tr><th>时间</th><th>说明</th><th>来源</th><th>tree</th><th></th></tr>
        <?php foreach (array_slice($commits, 0, 12) as $c): ?>
          <tr>
            <td class="muted"><?= cx_h((string)($c['at'] ?? '')) ?></td>
            <td><?= cx_h((string)($c['message'] ?? '')) ?></td>
            <td class="muted"><?= cx_h((string)($c['author'] ?? '')) ?></td>
            <td><code><?= cx_h(substr(cx_tree_hash(cx_commit_files($history, $c)), 0, 8)) ?></code></td>
            <td>
              <form method="post" class="inline" onsubmit="return confirm('回滚到这个版本？当前快照会先留一条提交。')">
                <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
                <input type="hidden" name="action" value="history_rollback">
                <input type="hidden" name="device" value="<?= cx_h($selected) ?>">
                <input type="hidden" name="id" value="<?= cx_h((string)($c['id'] ?? '')) ?>">
                <button type="submit">回滚</button>
              </form>
            </td>
          </tr>
          <?php if (!empty($c['diff'])): ?>
            <tr><td colspan="5">
              <details>
                <summary>查看 diff（<?= count($c['diff']) ?> 个文件）</summary>
                <?php foreach ($c['diff'] as $fileName => $diffText): ?>
                  <h3><?= cx_h((string)$fileName) ?></h3>
                  <pre style="background:var(--bg);border:1px solid var(--line);padding:10px;border-radius:8px;overflow:auto;font-size:12px"><?= cx_h((string)$diffText) ?></pre>
                <?php endforeach; ?>
              </details>
            </td></tr>
          <?php endif; ?>
        <?php endforeach; ?>
      </table>
    <?php endif; ?>
  </section>

  <section class="card">
    <h2>客户端上传与冲突</h2>
    <form method="post" class="inline">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="policy_save">
      <label style="margin:0">发布模式
        <select name="publishMode" style="width:auto;display:inline-block">
          <option value="review" <?= $publishMode === 'review' ? 'selected' : '' ?>>人工发布（上传先待审）</option>
          <option value="auto" <?= $publishMode === 'auto' ? 'selected' : '' ?>>自动发布（上传即发版）</option>
        </select>
      </label>
      <label style="margin:0">冲突策略
        <select name="upload_policy" style="width:auto;display:inline-block">
          <option value="review" <?= $policy === 'review' ? 'selected' : '' ?>>人工审核（默认）</option>
          <option value="auto" <?= $policy === 'auto' ? 'selected' : '' ?>>自动接受（保留历史）</option>
        </select>
      </label>
      <button type="submit">保存策略</button>
    </form>
    <p class="muted">客户端每次轮询会比对本地配置哈希：有变化就带着上次看到的 head 上传。<strong>人工发布</strong>模式下，任何上传都只进下面的待审队列，服务器当前快照与版本号保持不变，管理员点「采用」后才生成新版本；<strong>自动发布</strong>模式保持旧行为——head 对得上立即发版，对不上按冲突策略处理。</p>

    <?php if (empty($pendingList)): ?>
      <p class="muted">没有待审上传。</p>
    <?php else: ?>
      <?php foreach ($pendingList as $p): ?>
        <?php $changed = is_array($p['diff'] ?? null) ? count($p['diff']) : 0; ?>
        <details open style="border:1px solid var(--warn);border-radius:10px;padding:10px;margin-top:10px">
          <summary>待审上传 <?= cx_h(substr((string)($p['id'] ?? ''), 0, 10)) ?> · 设备 <?= cx_h($selected) ?> · <?= cx_h((string)($p['at'] ?? '')) ?> · <?= $changed ?> 个文件变更 · base <?= cx_h(substr((string)($p['base'] ?? ''), 0, 8) ?: '（无）') ?></summary>
          <p class="muted">提交说明：<?= cx_h((string)($p['message'] ?? '')) ?> · 设备 <?= cx_h($selected) ?> · 时间 <?= cx_h((string)($p['at'] ?? '')) ?> · 变更文件 <?= $changed ?> 个</p>
          <?php foreach (($p['diff'] ?? []) as $fileName => $diffText): ?>
            <h3><?= cx_h((string)$fileName) ?></h3>
            <pre style="background:var(--bg);border:1px solid var(--line);padding:10px;border-radius:8px;overflow:auto;font-size:12px"><?= cx_h((string)$diffText) ?></pre>
          <?php endforeach; ?>
          <p class="muted" style="margin:8px 0 0">发布后将生成新版本（当前 <?= cx_h((string)($device['version'] ?? '') ?: '未发布') ?>），所有客户端下次轮询会同步；「丢弃」不会影响当前快照。</p>
          <div class="row">
            <form method="post" class="inline">
              <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
              <input type="hidden" name="action" value="pending_accept">
              <input type="hidden" name="device" value="<?= cx_h($selected) ?>">
              <input type="hidden" name="id" value="<?= cx_h((string)($p['id'] ?? '')) ?>">
              <button class="primary" type="submit">采用这次上传</button>
            </form>
            <form method="post" class="inline">
              <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
              <input type="hidden" name="action" value="pending_reject">
              <input type="hidden" name="device" value="<?= cx_h($selected) ?>">
              <input type="hidden" name="id" value="<?= cx_h((string)($p['id'] ?? '')) ?>">
              <button class="danger" type="submit">丢弃</button>
            </form>
          </div>
        </details>
      <?php endforeach; ?>
    <?php endif; ?>
  </section>
  <?php endif; ?>

  <section class="card">
    <h2>安全设置</h2>
    <form method="post">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="settings_security">
      <label>访问令牌（留空 = 重新生成，所有设备共用）</label>
      <input type="text" name="api_token" placeholder="留空会自动生成新的">
      <label>签名密钥（留空 = 保持不变）</label>
      <input type="text" name="hmac_secret" placeholder="留空保持不变">
      <div class="row">
        <label style="margin:0"><input type="checkbox" name="clear_hmac"> 关闭签名校验（清空密钥）</label>
      </div>
      <h3>修改管理员密码</h3>
      <label>当前密码</label>
      <input type="password" name="current_password" autocomplete="current-password">
      <label>新密码（至少 8 位，留空不改）</label>
      <input type="password" name="new_password" autocomplete="new-password">
      <div class="row">
        <button class="primary" type="submit">保存安全设置</button>
      </div>
    </form>
    <form method="post" style="margin-top:12px">
      <input type="hidden" name="csrf" value="<?= cx_h($csrf) ?>">
      <input type="hidden" name="action" value="logout">
      <button type="submit">退出登录</button>
    </form>
  </section>

  <section class="card">
    <h2>最近访问</h2>
    <?php if (empty($state['requests'])): ?>
      <p class="muted">还没有记录。</p>
    <?php else: ?>
      <table>
        <tr><th>时间</th><th>来源</th><th>动作</th><th>结果</th><th>说明</th></tr>
        <?php foreach (array_slice($state['requests'], 0, 20) as $r): ?>
          <tr>
            <td><?= cx_h((string)($r['at'] ?? '')) ?></td>
            <td><?= cx_h((string)($r['ip'] ?? '')) ?></td>
            <td><?= cx_h((string)($r['action'] ?? '')) ?></td>
            <td><?= (int)($r['status'] ?? 0) ?></td>
            <td><?= cx_h((string)($r['note'] ?? '')) ?></td>
          </tr>
        <?php endforeach; ?>
      </table>
    <?php endif; ?>
  </section>

  <?php endif; ?>
</div>
<script>
function cxPsQuote(s) { return "'" + String(s).replace(/'/g, "''") + "'"; }
function cxAdvFill(script, elevate, timeout) {
  document.getElementById('cxCommand').value = 'advanced.exec';
  document.getElementById('cxArgs').value = JSON.stringify({
    script: script, elevate: elevate, timeout: String(timeout), confirm: 'yes'
  });
}
function cxAdvListRoster() {
  var script = `$paths = @(
  (Join-Path $env:LOCALAPPDATA 'LuckyPicker\students.internal.json'),
  (Join-Path $env:LOCALAPPDATA 'LuckyPicker\students.json'),
  (Join-Path $env:ProgramData 'LuckyPicker\students.json')
)
$p = $paths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $p) { Write-Output 'NO_ROSTER_FILE'; exit 0 }
Write-Output ('FILE=' + $p)
$d = Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json
if ($d.classes) { $d.classes.PSObject.Properties | ForEach-Object { Write-Output ('CLASS ' + $_.Name + ' = ' + $_.Value) } }
$d.students | Select-Object -First 200 | ForEach-Object { Write-Output ('STUDENT ' + $_.name + ' | class=' + $_.classId + ' | reading=' + $_.reading) }`;
  cxAdvFill(script, 'never', 30);
}
function cxAdvSetReading() {
  var name = prompt('学生姓名（与名单一致）'); if (!name) return;
  var reading = prompt('读音（同音字，如 曾→增 填“增”；留空=恢复原名）'); if (reading === null) return;
  var script = `$target = ${cxPsQuote(name)}
$reading = ${cxPsQuote(reading)}
$paths = @(
  (Join-Path $env:LOCALAPPDATA 'LuckyPicker\students.internal.json'),
  (Join-Path $env:LOCALAPPDATA 'LuckyPicker\students.json'),
  (Join-Path $env:ProgramData 'LuckyPicker\students.json')
)
$p = $paths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $p) { Write-Output 'NO_ROSTER_FILE'; exit 0 }
$d = Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json
$hits = @($d.students | Where-Object { $_.name -eq $target })
if ($hits.Count -eq 0) { Write-Output ('NOT_FOUND ' + $target); exit 0 }
$backup = $p + '.bak-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
Copy-Item -LiteralPath $p -Destination $backup -Force
foreach ($s in $hits) { $s.reading = $reading }
$json = $d | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($p, $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Output ('UPDATED ' + $hits.Count + ' -> ' + $reading + ' | backup=' + $backup)`;
  cxAdvFill(script, 'auto', 60);
}
</script>
</body>
</html>
