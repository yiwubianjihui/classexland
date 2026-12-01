# -*- coding: utf-8 -*-
"""upload.php「上传待审、人工发布」模式的回归测试。

分三层，诚实标注各自能证明什么：

1. SourceContractTests —— 只读 PHP 源码做结构断言（本机没 PHP 也能跑）。
   证明「代码里有这条路径、顺序正确」，不证明运行时行为。
2. PendingStateMachineTests —— 用 Python 复刻 pending 队列的状态机语义
   （入队不去改已发布版本、tree 相同复用 id、采用才 bump 版本、丢弃不动快照）。
   这是规格的可执行说明，不是 PHP 执行结果。
3. StationIntegrationTests —— 真机用例，需要显式提供远程站地址与令牌才运行：
       CX_STATION_URL=https://host CX_STATION_TOKEN=... python tools/test_upload_review.py -v
   未提供时整体 skip（不伪造通过）。

运行：python tools/test_upload_review.py -v
"""

from __future__ import annotations

import hashlib
import json
import os
import unittest
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
STATION = ROOT / "server" / "remote-station"
UPLOAD_PHP = STATION / "upload.php"
INDEX_PHP = STATION / "index.php"
LIB_PHP = STATION / "lib.php"


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def blob_hash(raw: str) -> str:
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()


def tree_of(files: dict[str, str]) -> dict[str, str]:
    return {name: blob_hash(raw) for name, raw in sorted(files.items())}


def tree_hash(tree: dict[str, str]) -> str:
    payload = json.dumps(dict(sorted(tree.items())), ensure_ascii=False, separators=(",", ":"))
    return hashlib.sha256(payload.encode("utf-8")).hexdigest()


class PendingStation:
    """pending 队列的最小语义模型，对应 upload.php / index.php 的行为。"""

    def __init__(self, device: str = "默认设备"):
        self.device = device
        self.published_files: dict[str, str] = {}
        self.version = "0"
        self.head = tree_hash({})
        self.pending: list[dict] = []
        self._seq = 0

    # -- upload.php (review) ------------------------------------------------
    def enqueue(self, files: dict[str, str], base: str, message: str) -> tuple[str, bool]:
        tree = tree_of(files)
        for item in self.pending:
            if item["tree"] == tree:
                return item["id"], True
        self._seq += 1
        pending_id = hashlib.sha256(
            (self.device + base + json.dumps(tree, sort_keys=True) + str(self._seq)).encode("utf-8")
        ).hexdigest()
        self.pending.append({
            "id": pending_id,
            "tree": tree,
            "files": files,
            "message": message,
            "at": "2026-12-02 00:00:00",
            "diff": sorted(
                name for name, raw in files.items()
                if self.published_files.get(name) != raw
            ),
        })
        return pending_id, False

    # -- index.php pending_accept ------------------------------------------
    def accept(self, pending_id: str) -> str:
        item = next((p for p in self.pending if p["id"] == pending_id), None)
        if item is None:
            raise KeyError(pending_id)
        new_head = tree_hash(item["tree"])
        if new_head != self.head:
            self.version = "v%d" % (int(self.version.lstrip("v") or 0) + 1)
            self.head = new_head
            self.published_files = dict(item["files"])
        self.pending = [p for p in self.pending if p["id"] != pending_id]
        return self.version

    # -- index.php pending_reject ------------------------------------------
    def reject(self, pending_id: str) -> None:
        self.pending = [p for p in self.pending if p["id"] != pending_id]

    # -- manifest.php ------------------------------------------------------
    def manifest_version(self) -> str:
        return self.version


class PendingStateMachineTests(unittest.TestCase):
    def test_upload_in_review_does_not_publish(self):
        station = PendingStation()
        station.enqueue({"bell.json": '{"a":1}'}, base="", message="第一次")
        self.assertEqual(station.version, "0")
        self.assertEqual(station.head, tree_hash({}))
        self.assertEqual(station.published_files, {})
        self.assertEqual(len(station.pending), 1)

    def test_same_tree_reuses_pending_id(self):
        station = PendingStation()
        first, reused_first = station.enqueue({"bell.json": '{"a":1}'}, base="", message="x")
        second, reused_second = station.enqueue({"bell.json": '{"a":1}'}, base="", message="y")
        self.assertFalse(reused_first)
        self.assertTrue(reused_second)
        self.assertEqual(first, second)
        self.assertEqual(len(station.pending), 1)

    def test_different_tree_creates_new_pending(self):
        station = PendingStation()
        first, _ = station.enqueue({"bell.json": '{"a":1}'}, base="", message="x")
        second, _ = station.enqueue({"bell.json": '{"a":2}'}, base="", message="y")
        self.assertNotEqual(first, second)
        self.assertEqual(len(station.pending), 2)

    def test_accept_publishes_and_bumps_version(self):
        station = PendingStation()
        pending_id, _ = station.enqueue(
            {"bell.json": '{"a":1}', "core.settingsJson": '{"k":1}'}, base="", message="发布我"
        )
        version = station.accept(pending_id)
        self.assertEqual(version, "v1")
        self.assertEqual(station.pending, [])
        self.assertEqual(station.published_files["bell.json"], '{"a":1}')
        self.assertEqual(station.head, tree_hash(tree_of({"bell.json": '{"a":1}', "core.settingsJson": '{"k":1}'})))
        self.assertEqual(station.manifest_version(), "v1")

    def test_reject_keeps_snapshot(self):
        station = PendingStation()
        station.accept(station.enqueue({"bell.json": '{"a":1}'}, base="", message="v1")[0])
        head_before, version_before = station.head, station.version
        pending_id, _ = station.enqueue({"bell.json": '{"a":2}'}, base=head_before, message="v2?")
        station.reject(pending_id)
        self.assertEqual(station.pending, [])
        self.assertEqual(station.head, head_before)
        self.assertEqual(station.version, version_before)
        self.assertEqual(station.published_files["bell.json"], '{"a":1}')


class SourceContractTests(unittest.TestCase):
    def test_default_config_and_mode_helper(self):
        lib = read(LIB_PHP)
        self.assertIn("'publishMode'    => 'review'", lib)
        self.assertIn("function cx_publish_mode(array $config): string", lib)
        self.assertIn("? 'auto' : 'review'", lib)

    def test_review_branch_runs_before_fast_forward(self):
        source = read(UPLOAD_PHP)
        review_at = source.index("if (cx_publish_mode($config) === 'review')")
        fast_forward_at = source.index("$fastForward = (")
        self.assertLess(review_at, fast_forward_at)

    def test_review_branch_returns_202_without_publishing(self):
        source = read(UPLOAD_PHP)
        start = source.index("if (cx_publish_mode($config) === 'review')")
        end = source.index("$fastForward = (")
        region = source[start:end]
        self.assertIn("cx_json_out(202", region)
        self.assertIn("'pending'", region)
        self.assertIn("'pendingId'", region)
        self.assertIn("'head'", region)
        self.assertIn("'version'", region)
        self.assertIn("cx_save_history($history)", region)
        self.assertIn("cx_log_request('upload-review', 202", region)
        # 入队路径绝不能发版或改 state
        self.assertNotIn("cx_publish_files", region)
        self.assertNotIn("cx_save_state", region)
        self.assertNotIn("cx_new_version", region)

    def test_enqueue_helper_dedupes_by_tree(self):
        source = read(UPLOAD_PHP)
        start = source.index("function cx_pending_enqueue(")
        region = source[start:]
        self.assertIn("ksort($oldTree, SORT_STRING)", region)
        self.assertIn("if ($oldTree === $tree)", region)
        self.assertIn("'reused' => true", region)
        self.assertIn("cx_blob_hash", region)
        self.assertIn("cx_text_diff", region)

    def test_strict_file_validation_untouched(self):
        source = read(UPLOAD_PHP)
        self.assertIn("if (!cx_is_allowed_key($name))", source)
        self.assertIn("if (!cx_is_json($raw))", source)
        self.assertIn("if (!is_string($raw) || trim($raw) === '') continue;", source)
        # 校验必须在 review 分流之前
        self.assertLess(source.index("if ($errors) {"), source.index("if (cx_publish_mode($config) === 'review')"))

    def test_lock_is_taken_before_mode_dispatch(self):
        source = read(UPLOAD_PHP)
        self.assertLess(source.index("cx_lock_store(CX_STATE_FILE)"),
                        source.index("if (cx_publish_mode($config) === 'review')"))
        self.assertLess(source.index("cx_lock_store(CX_HISTORY_FILE)"),
                        source.index("if (cx_publish_mode($config) === 'review')"))

    def test_index_accept_publishes_with_version_audit(self):
        source = read(INDEX_PHP)
        start = source.index("if ($action === 'pending_accept')")
        end = source.index("if ($action === 'pending_reject')")
        region = source[start:end]
        self.assertIn("cx_commit_snapshot(", region)
        self.assertIn("cx_publish_files(", region)
        self.assertIn("cx_new_version()", region)
        self.assertIn("cx_save_history($history)", region)
        self.assertIn("cx_save_state($state)", region)
        self.assertIn("' version=' . $newVersion", region)

    def test_index_reject_only_removes(self):
        source = read(INDEX_PHP)
        start = source.index("if ($action === 'pending_reject')")
        end = source.index("if ($action === 'history_rollback')")
        region = source[start:end]
        self.assertNotIn("cx_publish_files", region)
        self.assertNotIn("cx_commit_snapshot", region)
        self.assertNotIn("cx_save_state", region)

    def test_admin_ui_shows_meta_and_publish_hint(self):
        source = read(INDEX_PHP)
        self.assertIn("个文件变更", source)
        self.assertIn("提交说明", source)
        self.assertIn("发布后将生成新版本", source)
        self.assertIn('name="publishMode"', source)


@unittest.skipUnless(
    os.environ.get("CX_STATION_URL") and os.environ.get("CX_STATION_TOKEN"),
    "需要真机远程站：设置 CX_STATION_URL 与 CX_STATION_TOKEN 后才运行",
)
class StationIntegrationTests(unittest.TestCase):
    """真机冒烟：只读 + 一次上传，依赖站点处于 review 模式。"""

    @classmethod
    def setUpClass(cls):
        cls.base = os.environ["CX_STATION_URL"].rstrip("/")
        cls.token = os.environ["CX_STATION_TOKEN"]
        cls.device = os.environ.get("CX_STATION_DEVICE", "默认设备")

    def request(self, path, method="GET", body=None):
        headers = {"Authorization": "Bearer " + self.token}
        data = None
        if body is not None:
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json"
        req = urllib.request.Request(self.base + path, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=15) as resp:
                return resp.status, resp.read()
        except urllib.error.HTTPError as ex:
            return ex.code, ex.read()

    def manifest(self):
        status, raw = self.request("/manifest.php?" + urllib.parse.urlencode({"device": self.device}))
        self.assertEqual(status, 200, raw[:400])
        return json.loads(raw)

    def test_upload_enters_pending_and_keeps_snapshot(self):
        before = self.manifest()
        payload = {
            "base": before["head"],
            "device": self.device,
            "message": "自动化冒烟：review 模式",
            "files": {"bell.json": json.dumps({"Enabled": True}, ensure_ascii=False)},
        }
        status, raw = self.request("/upload.php?" + urllib.parse.urlencode({"device": self.device}), "POST", payload)
        if status == 200:
            self.skipTest("站点当前是 auto 模式，跳过 review 断言（先切到人工发布）")
        self.assertEqual(status, 202, raw[:400])
        data = json.loads(raw)
        self.assertTrue(data.get("pending"))
        self.assertEqual(data.get("head"), before["head"])
        self.assertEqual(data.get("version"), before["version"])
        after = self.manifest()
        self.assertEqual(after["version"], before["version"])
        self.assertEqual(after["etag"], before["etag"])


if __name__ == "__main__":
    unittest.main()
