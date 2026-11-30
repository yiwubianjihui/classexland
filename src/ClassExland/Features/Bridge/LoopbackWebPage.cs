namespace ClassExland.Features.Bridge;

/// <summary>纯字符串视图，不包含令牌；令牌仅由已鉴权页面在浏览器端读取。</summary>
public static class LoopbackWebPage
{
    public static string Build() => """
        <!doctype html>
        <html lang="zh-CN"><head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>ClassExland 控制台</title>
        <style>
          :root{color-scheme:light dark;--bg:#f5f6f8;--card:#fff;--fg:#1b1f24;--muted:#6a737d;--line:#e3e6ea;--accent:#2f6fed;--ok:#1a7f37;--warn:#9a6700;--danger:#c0392b}
          @media (prefers-color-scheme:dark){:root{--bg:#14171a;--card:#1c2024;--fg:#e9edf2;--muted:#98a2ad;--line:#2a3036;--accent:#6b9dff;--ok:#4ac26b;--warn:#d29922;--danger:#ff7b72}}
          *{box-sizing:border-box}
          body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.55 system-ui,"Segoe UI","Microsoft YaHei",sans-serif}
          .wrap{max-width:1120px;margin:0 auto;padding:26px 18px 56px}
          header{display:flex;align-items:baseline;gap:10px;margin-bottom:16px;flex-wrap:wrap}
          header h1{font-size:20px;margin:0}
          .tag{font-size:12px;color:var(--muted);border:1px solid var(--line);border-radius:99px;padding:2px 9px}
          .card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:18px;margin-bottom:13px}
          .state{font-size:30px;font-weight:700;line-height:1.2}
          .state[data-s="OnClass"]{color:var(--accent)}
          .state[data-s="Breaking"]{color:var(--ok)}
          .state[data-s="AfterSchool"],.state[data-s="None"]{color:var(--muted)}
          .sub{color:var(--muted);font-size:14px}
          .grid{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;margin-bottom:13px}
          .metrics{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:10px;margin:12px 0}
          @media (max-width:720px){.grid,.metrics{grid-template-columns:1fr}}
          button{font:inherit;padding:10px 13px;border-radius:10px;border:1px solid var(--line);background:var(--card);color:var(--fg);cursor:pointer}
          button:hover{border-color:var(--accent)}
          button.primary{background:var(--accent);border-color:var(--accent);color:#fff}
          button.danger{color:var(--danger);border-color:var(--danger)}
          button:disabled{opacity:.5;cursor:default}
          h2{font-size:14px;margin:0 0 10px;color:var(--muted);font-weight:600}
          .metric{background:var(--bg);border:1px solid var(--line);border-radius:10px;padding:10px;min-width:0}
          .metric span{display:block;color:var(--muted);font-size:12px}
          .metric strong{display:block;overflow-wrap:anywhere;font-size:14px;margin-top:3px}
          .badge{display:inline-block;border-radius:99px;padding:2px 9px;font-size:12px;background:var(--bg);border:1px solid var(--line)}
          .badge.ok{color:var(--ok)}.badge.warn{color:var(--warn)}.badge.error{color:var(--danger)}
          .duty-item{display:flex;justify-content:space-between;gap:12px;padding:9px 0;border-top:1px dashed var(--line)}
          .duty-item:first-of-type{border-top:0}
          .duty-proj{color:var(--muted)}
          .duty-names{font-weight:600;text-align:right}
          .row{display:flex;gap:8px;align-items:center;flex-wrap:wrap}
          select,textarea,input[type=text]{font:inherit;padding:9px 10px;border-radius:9px;border:1px solid var(--line);background:var(--card);color:var(--fg);min-width:190px}
          textarea{width:100%;min-height:150px;font:13px/1.5 ui-monospace,Consolas,monospace;resize:vertical}
          .hint{color:var(--muted);font-size:12px}
          .danger-box{border:1px solid var(--danger);border-radius:10px;padding:10px;margin:10px 0;color:var(--danger)}
          details{margin-top:14px}
          summary{cursor:pointer}
          pre{background:var(--bg);border:1px solid var(--line);border-radius:10px;padding:12px;overflow:auto;font-size:12px;white-space:pre-wrap;overflow-wrap:anywhere}
          table{width:100%;border-collapse:collapse;font-size:13px}
          th,td{text-align:left;padding:8px;border-bottom:1px solid var(--line);vertical-align:top;overflow-wrap:anywhere}
          th{color:var(--muted);font-weight:600}
          .table-wrap{overflow:auto}
          #toast{position:fixed;left:50%;bottom:22px;transform:translateX(-50%);background:#111;color:#fff;padding:10px 16px;border-radius:99px;font-size:13px;opacity:0;transition:.2s;pointer-events:none;max-width:90vw}
          #toast.show{opacity:.92}
          a{color:var(--accent)}
        </style></head>
        <body><div class="wrap">
          <header><h1>ClassExland 控制台</h1><span class="tag">仅本机可访问</span><span class="hint" id="connection">正在连接…</span></header>

          <section class="card">
            <div class="state" id="state" data-s="">读取中…</div>
            <div class="sub" id="next">—</div>
            <div class="sub" id="meta">—</div>
          </section>

          <section class="card" id="versionCard">
            <div class="row"><h2 style="flex:1">配置版本与同步</h2><span class="badge" id="syncBadge">未知</span></div>
            <div class="metrics">
              <div class="metric"><span>远程配置版本</span><strong id="remoteVersion">—</strong></div>
              <div class="metric"><span>插件版本</span><strong id="pluginVersion">—</strong></div>
              <div class="metric"><span>本机配置指纹</span><strong id="localFingerprint">—</strong></div>
              <div class="metric"><span>最近同步 / 检查</span><strong id="lastSync">—</strong></div>
              <div class="metric"><span>最近上传</span><strong id="lastUpload">—</strong></div>
              <div class="metric"><span>同步说明</span><strong id="syncDetail">—</strong></div>
            </div>
            <div class="row">
              <button class="primary" id="syncBtn" onclick="syncNow()">立即同步</button>
              <button id="uploadBtn" onclick="uploadNow()">上传本机配置</button>
              <button onclick="refreshVersions()">刷新版本</button>
              <button onclick="createSnapshot()">创建安全快照</button>
              <a id="stationLink" hidden target="_blank" rel="noopener noreferrer">远程站版本管理</a>
            </div>
            <p class="hint">上传会发生服务器确认；高危版本操作还需二次确认。本机回滚不恢复 bridge/remote 等密钥文件。</p>
          </section>

          <section class="card" id="pluginUpdateCard">
            <div class="row"><h2 style="flex:1">插件版本与更新</h2><span class="badge" id="pluginUpdateBadge">未知</span></div>
            <div class="metrics">
              <div class="metric"><span>当前插件版本</span><strong id="pluginCurrentVersion">—</strong></div>
              <div class="metric"><span>远端插件版本</span><strong id="pluginLatestVersion">—</strong></div>
              <div class="metric"><span>更新阶段</span><strong id="pluginUpdateStage">—</strong></div>
              <div class="metric"><span>暂存状态</span><strong id="pluginRestartPending">—</strong></div>
              <div class="metric"><span>自动应用</span><strong id="pluginAutoApply">—</strong></div>
              <div class="metric"><span>最近检查</span><strong id="pluginCheckedAt">—</strong></div>
              <div class="metric"><span>更新说明</span><strong id="pluginUpdateDetail">—</strong></div>
            </div>
            <p class="hint" id="pluginUpdateError" hidden></p>
            <div class="row">
              <button class="primary" id="pluginCheckBtn" onclick="checkPluginUpdate()">检查插件更新</button>
              <button id="pluginStageBtn" onclick="stagePluginUpdate()">下载更新（暂存）</button>
              <button class="danger" id="pluginUpdateBtn" onclick="applyPluginUpdate()">应用并重启</button>
            </div>
            <p class="hint">检查不会下载；下载只做校验与暂存；开「自动应用」时会在下课/放学窗口自动替换并重启，关闭后需手动应用。</p>
          </section>

          <div class="grid">
            <button onclick="switchLayout('class')">切到上课布局</button>
            <button onclick="switchLayout('break')">切到下课布局</button>
            <button onclick="refresh()">刷新状态</button>
            <button onclick="loadDuty()">查看值日表</button>
            <button onclick="loadProfiles()">切换班级档案</button>
            <button onclick="loadCommands()">刷新命令节点</button>
          </div>

          <section class="card" id="profileCard" hidden>
            <h2>切换班级档案</h2>
            <div class="row"><select id="profileSelect"></select><button class="primary" onclick="doSwitch()">切换</button></div>
            <p class="hint">切换会改变当前班级的课表与值日人员，执行前会再确认一次。</p>
          </section>

          <section class="card">
            <h2>手动命令</h2>
            <div class="row">
              <select id="categorySelect" onchange="renderCommandSelect()"></select>
              <select id="commandSelect" onchange="selectCommand()" style="flex:1"></select>
            </div>
            <p class="hint" id="commandDescription"></p>
            <div id="argumentHints" class="hint"></div>
            <textarea id="argsEditor" spellcheck="false" aria-label="JSON 参数"></textarea>
            <div id="dangerBox" class="danger-box" hidden>
              <label><input type="checkbox" id="dangerConfirm" onchange="updateApplyState()"> 我已确认此高危操作，并理解可能影响当前配置或服务。</label>
            </div>
            <div class="row" style="margin-top:10px">
              <button id="dryRunBtn" onclick="runCommand(false)">Dry-run 预览</button>
              <button id="applyBtn" class="primary" onclick="runCommand(true)">Apply 执行</button>
              <span class="hint" id="commandState"></span>
            </div>
            <pre id="commandOutput" hidden></pre>
          </section>

          <section class="card">
            <div class="row"><h2 style="flex:1">版本历史 / Diff / Rollback</h2><button onclick="refreshVersions()">刷新</button></div>
            <div class="table-wrap"><table><thead><tr><th>来源</th><th>版本 / 快照</th><th>时间</th><th>操作</th></tr></thead><tbody id="versionRows"></tbody></table></div>
            <pre id="versionDiff" hidden></pre>
            <p class="hint" id="versionHint">正在读取版本…</p>
          </section>

          <section class="card">
            <h2>值日表</h2>
            <div id="dutyBox"><p class="hint">点上方「查看值日表」加载。</p></div>
          </section>

          <details><summary class="hint">原始数据（排查问题时用，敏感字段已脱敏）</summary><pre id="out">—</pre></details>
        </div>
        <div id="toast"></div>
        <script>
        const tokenKey = 'classexland.bridge.token';
        let token = new URLSearchParams(location.search).get('token') || '';
        if (token) {
          try { sessionStorage.setItem(tokenKey, token); } catch (_) {}
          try { history.replaceState(null, '', location.pathname); } catch (_) {}
        } else {
          try { token = sessionStorage.getItem(tokenKey) || ''; } catch (_) {}
        }
        const STATE = { None: '空闲', PrepareOnClass: '预备铃', OnClass: '上课中', Breaking: '课间', AfterSchool: '放学' };
        const $ = function (id) { return document.getElementById(id); };
        let COMMANDS = [];
        let busy = false;

        function el(tag, cls, text) { const n = document.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; }
        function toast(msg) { const t = $('toast'); t.textContent = msg; t.classList.add('show'); clearTimeout(t._t); t._t = setTimeout(function () { t.classList.remove('show'); }, 2800); }
        function pick(obj) { for (let i = 1; i < arguments.length; i++) { const k = arguments[i]; if (obj && obj[k] != null) return obj[k]; } for (const k in obj || {}) { for (let i = 1; i < arguments.length; i++) if (k.toLowerCase() === String(arguments[i]).toLowerCase()) return obj[k]; } return null; }
        function fmtTime(v) { if (!v) return '—'; const d = new Date(v); return isNaN(d.getTime()) ? String(v) : d.toLocaleString('zh-CN', { hour12: false }); }
        function hhmm(v) { return new Date(v).toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' }); }
        function left(sec) { if (sec == null) return ''; return sec >= 60 ? Math.floor(sec / 60) + ' 分 ' + (sec % 60) + ' 秒' : sec + ' 秒'; }
        function baseName(p) { const s = String(p || ''); const i = Math.max(s.lastIndexOf('/'), s.lastIndexOf('\\')); return i >= 0 ? s.slice(i + 1) : s; }
        function dump(r) { $('out').textContent = JSON.stringify(r, null, 2); }
        function payload(r) { const e = (r && r.data) || {}; return e && e.data != null ? e.data : e; }
        function currentCommand() { return COMMANDS.find(function (c) { return c.name === $('commandSelect').value; }) || null; }
        function setBusy(value) {
          busy = value;
          ['syncBtn', 'uploadBtn', 'pluginCheckBtn', 'pluginUpdateBtn', 'dryRunBtn', 'applyBtn', 'commandSelect', 'categorySelect', 'argsEditor'].forEach(function (id) { $(id).disabled = value; });
          $('commandState').textContent = value ? '执行中…' : '';
          updateApplyState();
        }
        function updateApplyState() {
          const c = currentCommand();
          $('applyBtn').disabled = busy || !!(c && c.dangerous && !$('dangerConfirm').checked);
          $('dangerBox').hidden = !(c && c.dangerous);
        }

        async function api(path, opt) {
          if (!token) throw new Error('缺少访问令牌，请从插件命令重新打开管理页');
          const headers = Object.assign({}, opt && opt.headers || {});
          headers.Authorization = 'Bearer ' + token;
          const r = await fetch(path, Object.assign({}, opt || {}, { headers: headers, cache: 'no-store' }));
          let body;
          try { body = await r.json(); } catch (_) { throw new Error('HTTP ' + r.status); }
          if (!r.ok && body && body.error) throw new Error(body.error);
          return body;
        }
        async function post(path, body) {
          return api(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body || {}) });
        }

        async function refresh() {
          try {
            const r = await api('/api/status');
            dump(r);
            if (!r.ok) { toast(r.message || '状态读取失败'); return; }
            const d = payload(r);
            const s = $('state');
            s.textContent = STATE[d.virtualState] || d.virtualState || '未知';
            s.dataset.s = d.virtualState || '';
            $('next').textContent = d.nextBellAt ? '下一次铃 ' + hhmm(d.nextBellAt) + (d.secondsToNextBell != null ? ' · ' + left(d.secondsToNextBell) + ' 后' : '') : '今天没有更多铃声';
            const bits = [];
            if (d.currentMoment && d.currentMoment.subject) bits.push('当前：' + d.currentMoment.subject);
            if (d.bellConfiguredSlots != null) bits.push('已配置 ' + d.bellConfiguredSlots + ' 节课');
            if (d.profile) bits.push('档案：' + baseName(d.profile));
            $('meta').textContent = bits.join(' · ') || '—';
            $('connection').textContent = '已连接';
            if (d.duty) renderDuty(d.duty);
          } catch (e) {
            $('state').textContent = '连不上插件';
            $('next').textContent = String(e.message || e);
            $('connection').textContent = '连接失败';
          }
        }

        function renderDuty(duty) {
          const box = $('dutyBox'); box.replaceChildren();
          if (!duty || !duty.items || duty.items.length === 0) { box.append(el('p', 'hint', '当前时段没有值日安排。')); return; }
          box.append(el('p', 'hint', (duty.slotLabel || '') + (duty.date ? ' · ' + duty.date : '')));
          duty.items.forEach(function (it) {
            const row = el('div', 'duty-item'); row.append(el('span', 'duty-proj', it.project || ''));
            row.append(el('span', 'duty-names', (it.persons || []).map(function (p) { return p.name; }).join('、') || '—')); box.append(row);
          });
        }

        async function loadDuty() {
          try { const r = await api('/api/duty'); dump(r); if (!r.ok) return toast(r.message || '读取失败'); const d = payload(r); renderDuty(d.current || (d.views && d.views[0])); }
          catch (e) { toast('读取失败：' + e.message); }
        }

        async function loadProfiles() {
          try {
            const r = await api('/api/profiles'); dump(r); if (!r.ok) return toast(r.message || '读取失败');
            const list = (payload(r).profiles) || []; const sel = $('profileSelect'); sel.replaceChildren();
            list.forEach(function (name) { const o = document.createElement('option'); o.value = name; o.textContent = baseName(name); sel.append(o); });
            $('profileCard').hidden = list.length === 0; if (!list.length) toast('没有可切换的档案');
          } catch (e) { toast('读取失败：' + e.message); }
        }

        async function doSwitch() {
          const name = $('profileSelect').value; if (!name) return;
          if (!confirm('确定切换到「' + name + '」？这会改变当前班级的课表与值日人员。')) return;
          const r = await runNamed('profile.switch', { to: name, confirm: 'yes' }, true);
          if (r && r.ok) refresh();
        }

        async function switchLayout(to) {
          if (!confirm(to === 'class' ? '切到上课布局？' : '切到下课布局？')) return;
          await runNamed('layout.switch', { to: to }, true);
        }

        async function syncNow() {
          if (busy) return; setBusy(true);
          try { const r = await post('/api/sync', {}); dump(r); toast(r.ok ? '同步完成' : (r.message || '同步失败')); await refreshRemote(); await refreshVersions(); }
          catch (e) { toast('同步失败：' + e.message); }
          finally { setBusy(false); }
        }

        async function uploadNow() {
          if (busy) return;
          if (!confirm('上传本机当前配置？服务端若已有分叉版本，会上传到待审队列而不会直接覆盖。')) return;
          setBusy(true);
          try { const r = await post('/api/upload', { confirm: 'yes' }); dump(r); toast(r.ok ? '上传完成' : (r.message || '上传失败')); await refreshRemote(); await refreshVersions(); }
          catch (e) { toast('上传失败：' + e.message); }
          finally { setBusy(false); }
        }

        async function createSnapshot() {
          if (busy || !confirm('创建当前安全配置快照？')) return;
          await runNamed('config.snapshot', {}, true); await refreshVersions();
        }

        async function checkPluginUpdate() {
          if (busy) return;
          await runNamed('plugin.check', {}, false);
          await refreshPluginUpdate();
        }

        async function stagePluginUpdate() {
          if (busy) return;
          if (!confirm('将下载并校验插件更新包，校验通过后暂存；此步骤不会应用、也不会重启 ClassIsland。确定继续吗？')) return;
          const r = await runNamed('plugin.update', { restart: 'auto', confirm: 'yes' }, true);
          if (r && r.ok) await refreshPluginUpdate();
        }

        async function applyPluginUpdate() {
          if (busy) return;
          if (!confirm('将用已暂存的更新替换插件目录，ClassIsland 会立即退出并重启。上课期间请勿执行。确定继续吗？')) return;
          const r = await runNamed('plugin.update', { restart: 'now', confirm: 'yes' }, true);
          if (r && r.ok) await refreshPluginUpdate();
        }

        async function refreshPluginUpdate() {
          try {
            const r = await post('/api/command', { command: 'plugin.status', args: {}, apply: false, dryRun: true });
            if (!r.ok) { $('pluginUpdateBadge').textContent = '不可用'; $('pluginUpdateBadge').className = 'badge warn'; $('pluginUpdateDetail').textContent = r.message || '更新服务不可用'; return; }
            const d = payload(r);
            $('pluginCurrentVersion').textContent = d.currentVersion || '—';
            $('pluginLatestVersion').textContent = d.latestVersion || '—';
            $('pluginUpdateStage').textContent = d.stage || '尚未检查';
            $('pluginRestartPending').textContent = d.staged === true ? '已暂存待应用' : '无暂存更新';
            $('pluginAutoApply').textContent = d.autoApply === true ? '开（下课/放学自动重启）' : '关（仅暂存）';
            $('pluginCheckedAt').textContent = fmtTime(d.lastCheckedAt);
            $('pluginUpdateDetail').textContent = d.message || '—';
            $('pluginUpdateError').hidden = !d.lastError;
            $('pluginUpdateError').textContent = d.lastError ? '上次错误：' + d.lastError : '';
            const stage = String(d.stage || '').toLowerCase();
            let text = d.updateAvailable === true ? '有可用更新' : '已是最新'; let cls = d.updateAvailable === true ? 'warn' : 'ok';
            if (stage === 'failed') { text = '更新失败'; cls = 'error'; }
            else if (d.staged === true) { text = '待应用'; cls = 'warn'; }
            else if (['checking', 'downloading', 'applying'].indexOf(stage) >= 0) { text = '更新中'; cls = 'warn'; }
            $('pluginUpdateBadge').textContent = text; $('pluginUpdateBadge').className = 'badge ' + cls;
          } catch (_) { $('pluginUpdateBadge').textContent = '不可用'; $('pluginUpdateBadge').className = 'badge warn'; }
        }

        async function refreshRemote() {
          try {
            const r = await api('/api/remote'); if (!r.ok) return;
            const d = payload(r); const s = d.serviceStatus || {};
            const enabled = pick(s, 'Enabled', 'enabled'); const canSync = pick(s, 'CanSync', 'canSync');
            const busyNow = pick(s, 'Busy', 'busy'); const lastOk = pick(s, 'LastOk', 'lastOk');
            const dirty = pick(s, 'LocalDirty', 'localDirty'); const conflict = pick(s, 'LastConflict', 'lastConflict');
            let text = '未知'; let cls = '';
            if (busyNow) { text = '同步中'; cls = 'warn'; }
            else if (enabled === false) { text = '已停用'; }
            else if (canSync === false) { text = '未配置'; cls = 'warn'; }
            else if (lastOk === false || conflict) { text = '需处理'; cls = 'error'; }
            else if (lastOk === true) { text = dirty ? '本机有改动' : '已同步'; cls = dirty ? 'warn' : 'ok'; }
            $('syncBadge').textContent = text; $('syncBadge').className = 'badge ' + cls;
            $('lastSync').textContent = fmtTime(pick(s, 'LastSuccessfulSyncAt', 'lastSuccessfulSyncAt', 'LastRunAt', 'lastRunAt'));
            $('lastUpload').textContent = fmtTime(pick(s, 'LastSuccessfulUploadAt', 'lastSuccessfulUploadAt', 'LastUploadAt', 'lastUploadAt'));
            const note = pick(s, 'LastMessage', 'lastMessage') || conflict || (dirty ? '本机配置相对上次同步已变更' : '—');
            $('syncDetail').textContent = String(note);
            const link = $('stationLink');
            try { const u = new URL(d.server); if (u.protocol === 'http:' || u.protocol === 'https:') { u.username = ''; u.password = ''; u.search = ''; u.hash = ''; link.href = u.toString(); link.hidden = false; } else link.hidden = true; }
            catch (_) { link.hidden = true; }
          } catch (_) { $('syncBadge').textContent = '不可用'; $('syncBadge').className = 'badge warn'; }
        }

        async function refreshVersions() {
          try {
            const r = await api('/api/versions'); dump(r); if (!r.ok) return toast(r.message || '版本读取失败');
            const d = payload(r); const remote = d.remote || {};
            $('pluginVersion').textContent = d.pluginVersion || '—';
            $('localFingerprint').textContent = d.localFingerprint ? d.localFingerprint.slice(0, 12) : '—';
            $('localFingerprint').title = d.localFingerprint || '';
            if (remote.version) $('remoteVersion').textContent = remote.version;
            renderVersions(d);
          } catch (e) { toast('版本读取失败：' + e.message); }
        }

        function renderVersions(d) {
          const rows = $('versionRows'); rows.replaceChildren(); const remote = d.remote || {};
          (remote.versions || []).forEach(function (v) {
            const id = String(pick(v, 'id', 'version', 'commit', 'hash') || '');
            const row = el('tr'); row.append(el('td', '', '远程'));
            row.append(el('td', '', String(pick(v, 'version', 'message', 'id') || id).slice(0, 120)));
            row.append(el('td', '', fmtTime(pick(v, 'createdAt', 'at', 'timestamp', 'time'))));
            const ops = el('td'); const diff = el('button', '', 'Diff'); diff.onclick = function () { showRemoteDiff(id); }; ops.append(diff);
            const rollback = el('button', 'danger', 'Rollback'); rollback.style.marginLeft = '6px'; rollback.onclick = function () { rollbackRemote(id); }; ops.append(rollback); row.append(ops); rows.append(row);
          });
          (d.localVersions || []).forEach(function (v) {
            const row = el('tr'); row.append(el('td', '', '本机')); row.append(el('td', '', v.id));
            row.append(el('td', '', fmtTime(v.createdAt))); const ops = el('td');
            const diff = el('button', '', 'Diff'); diff.onclick = function () { showLocalDiff(v.id); }; ops.append(diff);
            const rollback = el('button', 'danger', 'Rollback'); rollback.style.marginLeft = '6px'; rollback.onclick = function () { rollbackLocal(v.id); }; ops.append(rollback); row.append(ops); rows.append(row);
          });
          if (!rows.children.length) { const empty = el('tr'); empty.append(el('td', 'hint', '暂无版本。可点击「创建安全快照」。')); rows.append(empty); }
          $('versionHint').textContent = remote.historyAvailable ? '远程历史由 Remote 服务提供；本机快照不包含密钥文件。' : '当前 Remote 未提供服务器历史接口；可使用本机安全快照，或打开「远程站版本管理」。';
        }

        async function showLocalDiff(id) {
          const r = await runNamed('config.version.diff', { version: id }, false, false); if (r) showVersionDiff(r);
        }
        async function showRemoteDiff(id) {
          const r = await runNamed('remote.version.diff', { from: id, to: '' }, false, false); if (r) showVersionDiff(r);
        }
        function showVersionDiff(r) {
          const box = $('versionDiff'); box.hidden = false;
          const data = payload(r); const items = data.diffs || data.files || [];
          box.textContent = items.length ? items.map(function (x) { return '### ' + (x.file || x.name || '') + '\n' + (x.diff || x.text || JSON.stringify(x, null, 2)); }).join('\n\n') : JSON.stringify(data, null, 2);
          box.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        }
        async function rollbackLocal(id) {
          if (!confirm('回滚本机安全配置到「' + id + '」？会先创建安全快照，且不恢复 bridge/remote 密钥文件。')) return;
          const r = await runNamed('config.rollback', { version: id, confirm: 'yes' }, true); if (r && r.ok) { await refresh(); await refreshVersions(); }
        }
        async function rollbackRemote(id) {
          if (!confirm('要求服务端发布回滚版本「' + id + '」？发布后还需同步到本机。')) return;
          const r = await runNamed('remote.rollback', { version: id, confirm: 'yes' }, true); if (r && r.ok) { await refreshRemote(); await refreshVersions(); }
        }

        async function loadCommands() {
          try {
            const r = await api('/api/commands'); if (!r.ok) return toast(r.message || '命令读取失败');
            COMMANDS = (payload(r).definitions) || []; const cats = Array.from(new Set(COMMANDS.map(function (c) { return c.category; })));
            const sel = $('categorySelect'); sel.replaceChildren(); cats.forEach(function (c) { const o = document.createElement('option'); o.value = c; o.textContent = c; sel.append(o); });
            renderCommandSelect();
          } catch (e) { toast('命令读取失败：' + e.message); }
        }
        function renderCommandSelect() {
          const cat = $('categorySelect').value; const sel = $('commandSelect'); sel.replaceChildren();
          COMMANDS.filter(function (c) { return c.category === cat; }).forEach(function (c) { const o = document.createElement('option'); o.value = c.name; o.textContent = c.label + ' · ' + c.name; sel.append(o); });
          selectCommand();
        }
        function selectCommand() {
          const c = currentCommand(); if (!c) return;
          $('commandDescription').textContent = c.description + (c.isWrite ? ' [写操作]' : ' [只读]');
          let text = c.defaultArgsJson || '{}'; try { text = JSON.stringify(JSON.parse(text), null, 2); } catch (_) {}
          $('argsEditor').value = text; $('dangerConfirm').checked = false; $('commandOutput').hidden = true;
          const hints = $('argumentHints'); hints.replaceChildren();
          if (!c.arguments || !c.arguments.length) hints.textContent = '此命令无需参数。';
          else c.arguments.forEach(function (a) { hints.append(el('div', '', a.name + ' · ' + a.type + (a.required ? ' · 必填' : '') + (a.defaultValue != null ? ' · 默认 ' + a.defaultValue : '') + (a.hint ? ' · ' + a.hint : ''))); });
          updateApplyState();
        }
        async function runCommand(apply) {
          const c = currentCommand(); if (!c || busy) return;
          if (c.dangerous && apply && !$('dangerConfirm').checked) return toast('请先勾选高危操作确认');
          let args;
          try { args = JSON.parse($('argsEditor').value || '{}'); if (!args || Array.isArray(args) || typeof args !== 'object') throw new Error('参数必须是 JSON 对象'); }
          catch (e) { return toast('JSON 参数无效：' + e.message); }
          if (c.dangerous && apply) args.confirm = 'yes';
          await runNamed(c.name, args, apply, true);
        }
        async function runNamed(command, args, apply, showOutput) {
          if (busy) return null; setBusy(true);
          try {
            const r = await post('/api/command', { command: command, args: args || {}, apply: !!apply, dryRun: !apply });
            dump(r); if (showOutput !== false) { $('commandOutput').hidden = false; $('commandOutput').textContent = JSON.stringify(r, null, 2); }
            toast(r.ok ? (apply ? '已执行' : '预览完成') : (r.message || '执行失败')); return r;
          } catch (e) { toast('执行失败：' + e.message); return null; }
          finally { setBusy(false); }
        }

        refresh();
        refreshRemote();
        refreshVersions();
        refreshPluginUpdate();
        loadCommands();
        setInterval(function () { if (!busy) { refresh(); refreshRemote(); refreshPluginUpdate(); } }, 30000);
        </script>
        </body></html>
        """;
}
