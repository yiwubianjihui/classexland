"""Sanitize and index local ClassExland deployment evidence.

Default mode is dry-run and writes nothing.  Use --apply to write only the
allowlisted, sanitized logs and credential-free script snapshots, plus their
indexes and checksums.  Raw tips/YBH backups and credential/config backups are
never copied.  Diagnostics contain counts, paths and hashes only, never matches.

Run from the repository root:
    python tools/sanitize_deploy_evidence.py
    python tools/sanitize_deploy_evidence.py --apply
"""

import argparse
import collections
import datetime as dt
import hashlib
import json
import os
import re
import sys
import tempfile
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Tuple


VERSION = "1.0.0.21"
EVIDENCE_DATE = "20261130"
TARGET_BRANCHES = ["main", "release/1.0.0.21"]
LOG_FILES = (
    "deploy-19.log",
    "deploy-20.log",
    "robocopy-19.log",
    "robocopy-20.log",
    "tips-merge-19.log",
    "tips-merge-20.log",
)
SCRIPT_FILES = (
    "19.bat",
    "20.bat",
    "deploy-process-helper.ps1",
    "merge-class-tips.ps1",
)
HIGH_RISK_CATEGORIES = {
    "bearer",
    "authorization_basic",
    "credential_assignment",
    "credential_command_literal",
    "token_assignment",
    "hmac_assignment",
    "known_token",
    "private_key",
    "url_credentials",
}
ALL_CATEGORIES = HIGH_RISK_CATEGORIES | {"student_name"}

RULES = [
    {
        "id": "encoding_normalization",
        "description": "Decode BOM/UTF-8/GB18030 text and write UTF-8 without BOM; normalize CRLF to LF, strip trailing whitespace and EOF blank lines.",
    },
    {
        "id": "structured_payload_redaction",
        "description": "Replace JSON-like objects/arrays of at least 40 characters in logs with a SHA256-labelled marker; raw tips payloads are not retained.",
    },
    {
        "id": "bearer_redaction",
        "description": "Replace Bearer/Basic authorization values with labelled markers.",
    },
    {
        "id": "credential_redaction",
        "description": "Replace literal password/secret/API-key/private-key/credential assignments, URL userinfo and credential command literals.",
    },
    {
        "id": "token_hmac_redaction",
        "description": "Replace literal token/HMAC/signing-key assignments, CLI values and known token formats; variable references and placeholders are not treated as secrets.",
    },
    {
        "id": "student_name_redaction",
        "description": "Replace personal-name JSON fields, labelled names and common surname+role forms; unresolved name patterns exclude the candidate.",
    },
    {
        "id": "user_profile_redaction",
        "description": "Replace Windows user-profile path components.",
    },
    {
        "id": "script_secret_gate",
        "description": "Exclude a script snapshot if its source contains a suspected literal credential/token/HMAC/Bearer value, even if redaction would be possible.",
    },
    {
        "id": "output_residual_gate",
        "description": "Exclude any candidate whose sanitized output still matches a credential/token/HMAC/Bearer or student-name pattern.",
    },
    {
        "id": "backup_exclusion",
        "description": "Never copy Credentials/Policy/remote/bridge backups, YBH merge backups, tips-backup JSON/stamps, binaries or unallowlisted files; retain metadata and SHA256 only.",
    },
]

SENSITIVE_KEY = (
    r"(?:password|passwd|pwd|secret|client[_-]?secret|api[_-]?key|"
    r"access[_-]?key|private[_-]?key|credentials?|token|access[_-]?token|"
    r"refresh[_-]?token|bridge[_-]?token|auth[_-]?token|hmac(?:[_-]?key)?|"
    r"signing[_-]?key)"
)
ASSIGNMENT_RE = re.compile(
    r"(?P<prefix>(?P<key>[\"']?" + SENSITIVE_KEY + r"[\"']?)\s*(?::|=)\s*)"
    r"(?P<value>\"[^\"\r\n]+\"|'[^'\r\n]+'|[^\s,;&}\]]+)",
    re.IGNORECASE,
)
CLI_SECRET_RE = re.compile(
    r"(?P<prefix>--?(?:" + SENSITIVE_KEY + r")\s+)"
    r"(?P<value>\"[^\"\r\n]+\"|'[^'\r\n]+'|[^\s,;&}\]]+)",
    re.IGNORECASE,
)
BEARER_RE = re.compile(r"(?i)\b(Bearer|Basic)\s+([A-Za-z0-9._~+/=-]{8,})")
PRIVATE_KEY_RE = re.compile(
    r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----"
)
URL_CREDENTIAL_RE = re.compile(
    r"(?P<prefix>[A-Za-z][A-Za-z0-9+.-]*://)[^\s/@:]+:[^\s/@]+@"
)
KNOWN_TOKEN_RE = re.compile(
    r"(?<![A-Za-z0-9_-])(?:ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|"
    r"sk-[A-Za-z0-9_-]{20,}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\."
    r"[A-Za-z0-9_-]{8,})(?![A-Za-z0-9_-])"
)
CREDENTIAL_COMMAND_RE = re.compile(
    r"(?i)\b(ConvertTo-SecureString)\s*(?:\(\s*)?[\"']([^\"'\r\n]+)[\"']"
)
PERSON_JSON_RE = re.compile(
    r"(?P<prefix>[\"']?(?:student_?name|studentName|author|created_?by|createdBy|"
    r"owner|teacher_?name|teacherName|姓名|学生姓名|作者|创建人|提交人)[\"']?"
    r"\s*:\s*[\"'])(?P<value>[^\"'\r\n]{2,30})(?P<suffix>[\"'])",
    re.IGNORECASE,
)
LABELLED_PERSON_RE = re.compile(
    r"(?P<prefix>(?:学生|同学|老师|教师|家长|作者|创建人|提交人|姓名|名字)"
    r"(?:姓名|名字)?\s*[:：]\s*)"
    r"(?P<value>[\u4e00-\u9fff]{2,4}|[A-Z][a-z]+(?:\s+[A-Z][a-z]+){0,2})"
)
ROLE_PERSON_RE = re.compile(
    r"(?P<name>[赵钱孙李周吴郑王冯陈褚卫蒋沈韩杨朱秦许何吕施张孔曹严华金魏陶姜谢邹喻柏窦章苏潘葛奚范彭郎鲁韦昌马苗凤花方俞任袁柳唐罗薛雷贺倪汤滕殷毕安常乐于时傅皮卞齐康伍余元卜顾孟平黄和穆萧尹姚邵汪祁毛禹狄米贝明臧计伏成戴谈宋茅庞熊纪舒屈项祝董梁杜阮蓝闵席季麻强贾路娄危江童颜郭梅盛林刁钟徐邱骆高夏蔡田樊胡凌霍虞万支柯管卢莫房裘缪干解应宗丁宣邓郁单杭洪包诸左石崔吉钮龚程嵇邢滑裴陆荣翁荀羊甄曲家封芮储靳邴](?:[\u4e00-\u9fff]{1,2}))"
    r"(?P<role>同学|老师|教师|家长)"
)
WINDOWS_PROFILE_RE = re.compile(
    r"(?i)(?P<prefix>[A-Z]:\\Users\\)(?P<user>[^\\\s\"']+)"
)
SLASH_TIME_RE = re.compile(
    r"(?P<date>20\d{2}/\d{2}/\d{2})(?:\s+周[一二三四五六日天])?\s+"
    r"(?P<time>\d{1,2}:\d{2}:\d{2})(?:\.\d+)?"
)
CHINESE_TIME_RE = re.compile(
    r"(?P<date>20\d{2})年(?P<month>\d{1,2})月(?P<day>\d{1,2})日\s+"
    r"(?P<time>\d{1,2}:\d{2}:\d{2})"
)
ISO_TIME_RE = re.compile(
    r"20\d{2}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?"
)
CLOCK_RE = re.compile(r"(?<!\d)\d{2}:\d{2}:\d{2}(?!\d)")


class EvidenceError(RuntimeError):
    pass


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def iso_time(timestamp: float) -> str:
    return dt.datetime.fromtimestamp(timestamp).astimezone().isoformat(timespec="seconds")


def decode_text(data: bytes) -> Tuple[str, str]:
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        return data.decode("utf-16"), "utf-16"
    if data.startswith(b"\xef\xbb\xbf"):
        return data.decode("utf-8-sig"), "utf-8-sig"
    if len(data) >= 4 and data.count(b"\x00") > len(data) // 5:
        return data.decode("utf-16-le"), "utf-16-le"
    try:
        return data.decode("utf-8"), "utf-8"
    except UnicodeDecodeError:
        return data.decode("gb18030"), "gb18030"


def is_placeholder(value: str) -> bool:
    value = value.strip()
    lower = value.lower()
    if not value or lower in {"null", "none", "true", "false", "n/a", "na", "authorization"}:
        return True
    if value.startswith(("$", "%", "{{", "<", "@(", "$(", "!(")):
        return True
    if lower.endswith(("_redaction", "_marker")) or "<redacted:" in lower:
        return True
    if lower.startswith((
        "redacted", "placeholder", "your_token", "your-token", "your_key",
        "your-key", "replace_me", "replace-me", "example_token", "example-token",
    )):
        return True
    if len(set(value)) == 1 or set(value) <= {"*", "x", "X"}:
        return True
    return False


def matched_secret(match: re.Match) -> Tuple[str, str]:
    raw = match.group("value")
    if len(raw) >= 2 and raw[0] == raw[-1] and raw[0] in "\"'":
        return raw[1:-1], raw[0]
    return raw, ""


def assignment_category(key: str) -> str:
    normalized = key.lower().replace("-", "_")
    if "hmac" in normalized:
        return "hmac_assignment"
    if "token" in normalized:
        return "token_assignment"
    return "credential_assignment"


def looks_like_person(value: str) -> bool:
    if is_placeholder(value):
        return False
    if re.search(r"[\u4e00-\u9fff]", value):
        return True
    return bool(re.fullmatch(r"[A-Z][a-z]+(?:\s+[A-Z][a-z]+){1,2}", value))


def finding(category: str, match: re.Match) -> Tuple[str, int, int]:
    return category, match.start(), match.end()


def scan_text(text: str) -> List[Tuple[str, int, int]]:
    findings = []
    findings.extend(
        finding("bearer", match) for match in BEARER_RE.finditer(text)
        if not is_placeholder(match.group(2))
    )
    findings.extend(finding("private_key", match) for match in PRIVATE_KEY_RE.finditer(text))
    findings.extend(finding("url_credentials", match) for match in URL_CREDENTIAL_RE.finditer(text))
    findings.extend(finding("known_token", match) for match in KNOWN_TOKEN_RE.finditer(text))
    findings.extend(
        finding("credential_command_literal", match)
        for match in CREDENTIAL_COMMAND_RE.finditer(text)
        if not is_placeholder(match.group(2))
    )
    for regex in (ASSIGNMENT_RE, CLI_SECRET_RE):
        for match in regex.finditer(text):
            value, _ = matched_secret(match)
            if not is_placeholder(value):
                findings.append(finding(assignment_category(match.group("key")), match))
    findings.extend(
        finding("student_name", match)
        for match in PERSON_JSON_RE.finditer(text)
        if looks_like_person(match.group("value"))
    )
    findings.extend(finding("student_name", match) for match in LABELLED_PERSON_RE.finditer(text))
    findings.extend(finding("student_name", match) for match in ROLE_PERSON_RE.finditer(text))
    return findings


def summarize(findings: Iterable[Tuple[str, int, int]]) -> Dict[str, int]:
    counts = collections.Counter(category for category, _, _ in findings)
    return {category: counts[category] for category in sorted(counts)}


def residual_categories(findings: Iterable[Tuple[str, int, int]]) -> List[str]:
    return sorted({category for category, _, _ in findings if category in ALL_CATEGORIES})


def marker(category: str, value: str) -> str:
    digest = sha256_bytes(value.encode("utf-8"))
    return "<REDACTED:{0} sha256={1}>".format(category, digest)


def replace_assignment(match: re.Match) -> str:
    value, quote = matched_secret(match)
    if is_placeholder(value):
        return match.group(0)
    category = assignment_category(match.group("key"))
    return match.group("prefix") + quote + marker(category, value) + quote


def replace_json_object_spans(text: str) -> Tuple[str, int]:
    output = []
    cursor = 0
    index = 0
    replacements = 0
    while index < len(text):
        if text[index] not in "[{":
            index += 1
            continue
        stack = [text[index]]
        in_string = False
        escaped = False
        end = None
        for probe in range(index + 1, len(text)):
            char = text[probe]
            if in_string:
                if escaped:
                    escaped = False
                elif char == "\\":
                    escaped = True
                elif char == '"':
                    in_string = False
                continue
            if char == '"':
                in_string = True
            elif char in "[{":
                stack.append(char)
            elif char in "]}":
                if not stack or (stack[-1], char) not in {("[", "]"), ("{", "}")}:
                    break
                stack.pop()
                if not stack:
                    end = probe + 1
                    break
        if end is None:
            index += 1
            continue
        original = text[index:end]
        if len(original) >= 40:
            output.append(text[cursor:index])
            output.append(marker("structured-payload", original))
            cursor = end
            index = end
            replacements += 1
        else:
            index = end
    if not replacements:
        return text, 0
    output.append(text[cursor:])
    return "".join(output), replacements


def sanitize_text(text: str, is_log: bool) -> Tuple[str, Dict[str, int]]:
    counts = collections.Counter()
    if is_log:
        text, count = replace_json_object_spans(text)
        counts["structured_payload_redaction"] = count

    text, count = PRIVATE_KEY_RE.subn(lambda match: marker("private-key", match.group(0)), text)
    counts["private_key"] += count
    text, count = URL_CREDENTIAL_RE.subn(
        lambda match: match.group("prefix") + marker("url-userinfo", match.group(0)), text
    )
    counts["url_credentials"] += count
    def replace_bearer(match: re.Match) -> str:
        if is_placeholder(match.group(2)):
            return match.group(0)
        return match.group(1) + " " + marker("authorization", match.group(2))

    text, count = BEARER_RE.subn(replace_bearer, text)
    counts["bearer"] += count
    text, count = KNOWN_TOKEN_RE.subn(lambda match: marker("token", match.group(0)), text)
    counts["known_token"] += count

    def replace_credential_command(match: re.Match) -> str:
        if is_placeholder(match.group(2)):
            return match.group(0)
        return match.group(1) + ' "' + marker("credential", match.group(2)) + '"'

    text, count = CREDENTIAL_COMMAND_RE.subn(replace_credential_command, text)
    counts["credential_command_literal"] += count
    for regex in (ASSIGNMENT_RE, CLI_SECRET_RE):
        text, count = regex.subn(replace_assignment, text)
        counts["sensitive_assignment"] += count

    def replace_person_json(match: re.Match) -> str:
        if not looks_like_person(match.group("value")):
            return match.group(0)
        return match.group("prefix") + marker("student-name", match.group("value")) + match.group("suffix")

    text, count = PERSON_JSON_RE.subn(replace_person_json, text)
    counts["student_name"] += count
    text, count = LABELLED_PERSON_RE.subn(
        lambda match: match.group("prefix") + marker("student-name", match.group("value")), text
    )
    counts["student_name"] += count
    text, count = ROLE_PERSON_RE.subn(
        lambda match: marker("student-name", match.group("name")) + match.group("role"), text
    )
    counts["student_name"] += count
    text, count = WINDOWS_PROFILE_RE.subn(
        lambda match: match.group("prefix") + "<USER>", text
    )
    counts["user_profile"] += count
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    text = "\n".join(line.rstrip() for line in text.split("\n")).rstrip() + "\n"
    return text, {key: value for key, value in sorted(counts.items()) if value}


def applied_rules(redactions: Dict[str, int], is_log: bool) -> List[str]:
    rule_ids = ["encoding_normalization"]
    if is_log:
        rule_ids.append("structured_payload_redaction")
    mapping = {
        "private_key": "credential_redaction",
        "url_credentials": "credential_redaction",
        "credential_command_literal": "credential_redaction",
        "sensitive_assignment": "token_hmac_redaction",
        "bearer": "bearer_redaction",
        "known_token": "token_hmac_redaction",
        "student_name": "student_name_redaction",
        "user_profile": "user_profile_redaction",
    }
    for key in redactions:
        rule_id = mapping.get(key)
        if rule_id and rule_id not in rule_ids:
            rule_ids.append(rule_id)
    return rule_ids


def extract_time_range(text: str) -> Optional[Dict[str, str]]:
    dated_times = [
        value[:10] + "T" + value[11:] if len(value) > 10 and value[10] == " " else value
        for value in ISO_TIME_RE.findall(text)
    ]
    dated_times.extend(
        match.group("date").replace("/", "-") + "T" + match.group("time").zfill(8)
        for match in SLASH_TIME_RE.finditer(text)
    )
    dated_times.extend(
        "{0}-{1:02d}-{2:02d}T{3}".format(
            match.group("date"), int(match.group("month")),
            int(match.group("day")), match.group("time").zfill(8),
        )
        for match in CHINESE_TIME_RE.finditer(text)
    )
    if dated_times:
        dated_times.sort()
        return {"first": dated_times[0], "last": dated_times[-1], "basis": "log datetime text"}
    clock_times = sorted(set(CLOCK_RE.findall(text)))
    if clock_times:
        return {"first": clock_times[0], "last": clock_times[-1], "basis": "log clock text only"}
    return None


def exclusion_reason(name: str) -> Optional[str]:
    lower = Path(name).name.lower()
    if lower in {"credentials.json.bak", "policy.json.bak", "remote.json", "bridge.json"}:
        return "explicit_sensitive_config_or_backup_exclusion"
    if lower.endswith(".merge-bak") or lower.startswith("ybh-"):
        return "raw_YBH_merge_backup_exclusion"
    if lower.startswith("tips-backup-") or lower.endswith(".tips.json"):
        return "raw_tips_backup_exclusion"
    if lower.endswith((".exe", ".cipx")):
        return "binary_release_artifact_not_text_evidence"
    if lower == "sha256sums.txt":
        return "source_manifest_hash_only_not_copied"
    return None


def relative_posix(path: Path, base: Path) -> str:
    return path.relative_to(base).as_posix()


def md_escape(value: object) -> str:
    return str(value).replace("|", "\\|").replace("\r", " ").replace("\n", " ")


def build_markdown(index: Dict[str, object], checksum_name: str) -> str:
    artifacts = index["artifacts"]
    excluded = index["excluded_sources"]
    scan = index["scan_summary"]
    lines = [
        "# 部署证据索引 v{0} / {1}".format(index["version"], index["evidence_date"]),
        "",
        "- 证据用途：`main + release/1.0.0.21`；本次仅在当前分支写文件，未执行分支融合、提交、推送、部署或 bat。",
        "- 来源目录：`{0}`".format(index["source_root"]),
        "- 生成时间：`{0}`".format(index["generated_at"]),
        "- 脱敏工具：`{0}`，SHA256 `{1}`".format(index["tool"]["path"], index["tool"]["sha256"]),
        "- 原始师生提示、YBH/merge 备份及凭据配置均未复制；排除项只保留元数据和 SHA256。",
        "",
        "## 复跑",
        "",
        "```bash",
        "python tools/sanitize_deploy_evidence.py",
        "python tools/sanitize_deploy_evidence.py --apply",
        "```",
        "",
        "默认 dry-run 不写证据；`--apply` 才会重写本目录。脚本源码或输出出现未解决的疑似敏感内容时拒绝入库。",
        "",
        "## 入库清单",
        "",
        "| 证据文件 | 来源 | 来源修改时间 | 日志时间范围 | 来源 SHA256 | 脱敏后 SHA256 |",
        "| --- | --- | --- | --- | --- | --- |",
    ]
    for artifact in artifacts:
        time_range = artifact.get("log_time_range")
        time_text = "—" if not time_range else "{0} ~ {1}".format(time_range["first"], time_range["last"])
        lines.append("| `{0}` | `{1}` | `{2}` | `{3}` | `{4}` | `{5}` |".format(
            md_escape(artifact["path"]), md_escape(artifact["source_file"]),
            md_escape(artifact["source_modified_at"]), md_escape(time_text),
            artifact["source_sha256"], artifact["sha256"],
        ))
    lines.extend([
        "",
        "## 排除清单",
        "",
        "| 来源文件 | 原因 | 来源修改时间 | SHA256 |",
        "| --- | --- | --- | --- |",
    ])
    for item in excluded:
        lines.append("| `{0}` | `{1}` | `{2}` | `{3}` |".format(
            md_escape(item["source_file"]), md_escape(item["reason"]),
            md_escape(item["source_modified_at"]), item["sha256"],
        ))
    lines.extend([
        "",
        "### 明确排除但来源目录不存在",
        "",
    ])
    absent = index["explicit_exclusions"]["not_present"]
    if absent:
        for name in absent:
            lines.append("- `{0}`：未发现，不复制。".format(name))
    else:
        lines.append("- 无。")
    lines.extend([
        "",
        "## 扫描结果（仅计数，不记录匹配值）",
        "",
        "| 类别 | 原始拟入库文本 | 脱敏后拟入库文本 |",
        "| --- | ---: | ---: |",
    ])
    for category in sorted(ALL_CATEGORIES):
        lines.append("| {0} | {1} | {2} |".format(
            category, scan["source_candidates"].get(category, 0),
            scan["sanitized_artifacts"].get(category, 0),
        ))
    lines.extend([
        "| 脱敏工具源码 | {0} | {0} |".format(scan["tool_source"].get("total", 0)),
        "",
        "- 未解决高风险残留：`{0}`。".format(scan["unresolved_high_risk_total"]),
        "- 未解决学生姓名模式残留：`{0}`。".format(scan["unresolved_student_name_total"]),
        "- 脚本源码凭据门禁：{0}。".format(
            "无凭据脚本快照入库" if not scan["script_secret_gate_exclusions"] else
            "有脚本因疑似凭据被排除：" + "、".join(scan["script_secret_gate_exclusions"])
        ),
        "",
        "## 脱敏规则",
        "",
    ])
    for rule in RULES:
        lines.append("- `{0}`：{1}".format(rule["id"], rule["description"]))
    lines.extend([
        "",
        "## 完整性",
        "",
        "- 本目录所有证据、索引和本文的 SHA256 见 `{0}`；该清单不包含自身。".format(checksum_name),
        "- `evidence-index.json` 是机器可读主索引，记录逐文件来源、时间、版本、规则、扫描计数和排除原因。",
        "- 哈希用于完整性与溯源，不代表原始备份已被脱敏或获准入库。",
        "",
    ])
    return "\n".join(lines)


def atomic_write(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.is_symlink():
        raise EvidenceError("Refusing to overwrite symlink: {0}".format(path))
    descriptor, temporary = tempfile.mkstemp(prefix=".evidence-", dir=str(path.parent))
    try:
        with os.fdopen(descriptor, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(content)
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def parse_args(argv: Optional[List[str]] = None) -> argparse.Namespace:
    repo_root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=repo_root.parent.parent / "CI-deploy-log")
    parser.add_argument("--output", type=Path, default=repo_root / "docs" / "deploy-evidence" / ("v" + VERSION) / EVIDENCE_DATE)
    parser.add_argument("--apply", action="store_true", help="Write sanitized evidence; default is dry-run.")
    return parser.parse_args(argv)


def run(args: argparse.Namespace) -> int:
    repo_root = Path(__file__).resolve().parents[1]
    source_root = args.source.resolve()
    output_root = args.output.resolve()
    evidence_root = (repo_root / "docs" / "deploy-evidence").resolve()
    tool_path = Path(__file__).resolve()
    if not source_root.is_dir():
        raise EvidenceError("Source directory does not exist: {0}".format(source_root))
    try:
        output_root.relative_to(evidence_root)
    except ValueError:
        raise EvidenceError("Output must stay under docs/deploy-evidence: {0}".format(output_root))
    if source_root == output_root or source_root in output_root.parents or output_root in source_root.parents:
        raise EvidenceError("Source and output directories must not overlap.")

    tool_bytes = tool_path.read_bytes()
    tool_text, _ = decode_text(tool_bytes)
    tool_findings = scan_text(tool_text)
    if tool_findings:
        raise EvidenceError("Sanitizer source failed safety scan: {0}".format(summarize(tool_findings)))

    files = sorted(path for path in source_root.rglob("*") if path.is_file())
    inventory = []
    source_by_relative = {}
    for path in files:
        relative = relative_posix(path, source_root)
        source_by_relative[relative] = path
        inventory.append({
            "source_file": relative,
            "bytes": path.stat().st_size,
            "source_modified_at": iso_time(path.stat().st_mtime),
            "sha256": sha256_file(path),
        })

    artifacts = []
    excluded = []
    source_scan_counts = collections.Counter()
    output_scan_counts = collections.Counter()
    unresolved_high_risk = 0
    unresolved_student_names = 0
    script_gate_exclusions = []
    planned_paths = set()

    for name in LOG_FILES + SCRIPT_FILES:
        path = source_by_relative.get(name)
        if path is None:
            excluded.append({
                "source_file": name,
                "reason": "allowlisted_source_missing",
                "source_modified_at": None,
                "sha256": None,
                "bytes": None,
            })
            continue
        metadata = next(item for item in inventory if item["source_file"] == name)
        is_log = name.endswith(".log")
        if path.stat().st_size > 4 * 1024 * 1024:
            excluded.append(dict(metadata, reason="candidate_exceeds_4MiB_text_limit"))
            continue
        data = path.read_bytes()
        if b"\x00" in data[:4096] and not data.startswith((b"\xff\xfe", b"\xfe\xff")):
            excluded.append(dict(metadata, reason="candidate_appears_binary"))
            continue
        raw_text, encoding = decode_text(data)
        raw_findings = scan_text(raw_text)
        source_scan_counts.update(summarize(raw_findings))
        raw_summary = summarize(raw_findings)
        blocking_source = [] if is_log else sorted(set(raw_summary) & HIGH_RISK_CATEGORIES)
        if blocking_source:
            script_gate_exclusions.append(name)
            excluded.append(dict(
                metadata,
                reason="script_source_secret_gate",
                source_scan=raw_summary,
                blocking_categories=blocking_source,
            ))
            continue
        sanitized, redactions = sanitize_text(raw_text, is_log=is_log)
        output_findings = scan_text(sanitized)
        output_summary = summarize(output_findings)
        output_scan_counts.update(output_summary)
        residual = residual_categories(output_findings)
        if residual:
            unresolved_high_risk += sum(output_summary.get(category, 0) for category in HIGH_RISK_CATEGORIES)
            unresolved_student_names += output_summary.get("student_name", 0)
            excluded.append(dict(
                metadata,
                reason="sanitized_output_residual_sensitive_pattern",
                source_scan=raw_summary,
                output_scan=output_summary,
                unresolved_categories=residual,
            ))
            continue
        if is_log:
            output_relative = "logs/{0}.sanitized.log".format(Path(name).stem)
        elif name.endswith(".bat"):
            output_relative = "scripts/{0}.sanitized.bat".format(Path(name).stem)
        else:
            output_relative = "scripts/{0}.sanitized.ps1".format(Path(name).stem)
        output_bytes = sanitized.encode("utf-8")
        artifacts.append({
            "path": output_relative,
            "kind": "sanitized_log" if is_log else "sanitized_script_snapshot",
            "source_file": name,
            "source_modified_at": metadata["source_modified_at"],
            "source_bytes": metadata["bytes"],
            "source_sha256": metadata["sha256"],
            "source_encoding": encoding,
            "log_time_range": extract_time_range(sanitized) if is_log else None,
            "version": VERSION,
            "sha256": sha256_bytes(output_bytes),
            "bytes": len(output_bytes),
            "applied_rule_ids": applied_rules(redactions, is_log),
            "redactions": redactions,
            "source_scan": raw_summary,
            "output_scan": output_summary,
            "content": sanitized,
        })
        planned_paths.add(output_relative)

    included_names = {artifact["source_file"] for artifact in artifacts}
    already_excluded = {item["source_file"] for item in excluded}
    for metadata in inventory:
        name = metadata["source_file"]
        if name in included_names or name in already_excluded:
            continue
        reason = exclusion_reason(name)
        if reason is None:
            reason = "not_in_candidate_allowlist"
        excluded.append(dict(metadata, reason=reason))
    excluded.sort(key=lambda item: item["source_file"])

    explicit_names = ["Credentials.json.bak", "Policy.json.bak", "remote.json", "bridge.json"]
    explicit_present = []
    explicit_absent = []
    inventory_names = {Path(item["source_file"]).name.lower() for item in inventory}
    for name in explicit_names:
        target = explicit_present if name.lower() in inventory_names else explicit_absent
        target.append(name)

    existing_generated = []
    if output_root.exists():
        for folder in ("logs", "scripts"):
            base = output_root / folder
            if base.exists():
                existing_generated.extend(
                    relative_posix(path, output_root)
                    for path in base.rglob("*") if path.is_file()
                )
    stale = sorted(set(existing_generated) - planned_paths)
    if stale:
        raise EvidenceError("Stale generated evidence requires manual review: {0}".format(", ".join(stale)))

    scan_summary = {
        "source_candidates": dict(sorted(source_scan_counts.items())),
        "sanitized_artifacts": dict(sorted(output_scan_counts.items())),
        "tool_source": summarize(tool_findings),
        "unresolved_high_risk_total": unresolved_high_risk,
        "unresolved_student_name_total": unresolved_student_names,
        "script_secret_gate_exclusions": script_gate_exclusions,
        "diagnostics_policy": "Counts and categories only; matched values and snippets are never recorded or printed.",
    }
    index = {
        "schema_version": 1,
        "version": VERSION,
        "evidence_date": EVIDENCE_DATE,
        "target_branches": TARGET_BRANCHES,
        "integration_status": "Evidence written on the current branch only; no merge, commit, push, tag, release or deployment performed by this tool.",
        "generated_at": dt.datetime.now(dt.timezone.utc).astimezone().isoformat(timespec="seconds"),
        "source_root": str(source_root),
        "output_root": str(output_root),
        "tool": {
            "path": relative_posix(tool_path, repo_root),
            "sha256": sha256_bytes(tool_bytes),
            "default_mode": "dry-run",
            "apply_flag": "--apply",
        },
        "reproduce_commands": [
            "python tools/sanitize_deploy_evidence.py",
            "python tools/sanitize_deploy_evidence.py --apply",
        ],
        "sanitization_rules": RULES,
        "candidate_allowlist": list(LOG_FILES + SCRIPT_FILES),
        "explicit_exclusions": {
            "patterns": explicit_names + ["YBH-* / *.merge-bak", "tips-backup-* / *.tips.json"],
            "present": explicit_present,
            "not_present": explicit_absent,
            "policy": "Metadata and SHA256 only; raw content is not decoded, copied or scanned for admission.",
        },
        "artifacts": [],
        "excluded_sources": excluded,
        "scan_summary": scan_summary,
        "checksum_manifest": "SHA256SUMS.txt",
    }
    for artifact in artifacts:
        index["artifacts"].append({key: value for key, value in artifact.items() if key != "content"})

    index_json = json.dumps(index, ensure_ascii=False, indent=2) + "\n"
    checksum_entries = [(artifact["path"], artifact["sha256"]) for artifact in artifacts]
    index_json_bytes = index_json.encode("utf-8")
    checksum_entries.append(("evidence-index.json", sha256_bytes(index_json_bytes)))
    markdown = build_markdown(index, "SHA256SUMS.txt")
    markdown_bytes = markdown.encode("utf-8")
    checksum_entries.append(("evidence-index.md", sha256_bytes(markdown_bytes)))
    checksum_text = "".join("{0}  {1}\n".format(digest, name) for name, digest in checksum_entries)

    generated_texts = {
        "evidence-index.json": index_json,
        "evidence-index.md": markdown,
        "SHA256SUMS.txt": checksum_text,
    }
    for artifact in artifacts:
        generated_texts[artifact["path"]] = artifact["content"]
    generated_residuals = {}
    for name, text in generated_texts.items():
        residual = residual_categories(scan_text(text))
        if residual:
            generated_residuals[name] = residual
    if generated_residuals:
        raise EvidenceError("Generated text failed final safety scan: {0}".format(generated_residuals))

    print("MODE={0}".format("APPLY" if args.apply else "DRY-RUN (no evidence files written)"))
    print("SOURCE={0}".format(source_root))
    print("OUTPUT={0}".format(output_root))
    for artifact in index["artifacts"]:
        print("INCLUDE {0} | source_sha256={1} | output_sha256={2} | source_scan={3} | output_scan={4}".format(
            artifact["path"], artifact["source_sha256"], artifact["sha256"],
            json.dumps(artifact["source_scan"], ensure_ascii=False, sort_keys=True),
            json.dumps(artifact["output_scan"], ensure_ascii=False, sort_keys=True),
        ))
    for item in excluded:
        print("EXCLUDE {0} | reason={1} | sha256={2}".format(
            item["source_file"], item["reason"], item["sha256"] or "unavailable"
        ))
    for name in explicit_absent:
        print("EXCLUDE {0} | reason=not_present | sha256=unavailable".format(name))
    print("SUMMARY include={0} exclude={1} unresolved_high_risk={2} unresolved_student_names={3}".format(
        len(artifacts), len(excluded), unresolved_high_risk, unresolved_student_names
    ))
    print("INDEX_SHA256={0}".format(sha256_bytes(index_json_bytes)))
    print("MARKDOWN_SHA256={0}".format(sha256_bytes(markdown_bytes)))
    print("CHECKSUMS_SHA256={0}".format(sha256_bytes(checksum_text.encode("utf-8"))))

    if not args.apply:
        return 0
    for artifact in artifacts:
        atomic_write(output_root / artifact["path"], artifact["content"])
    for name in ("evidence-index.json", "evidence-index.md", "SHA256SUMS.txt"):
        atomic_write(output_root / name, generated_texts[name])
    print("WROTE={0} sanitized artifacts plus indexes/checksums".format(len(artifacts)))
    return 0


def main() -> int:
    try:
        return run(parse_args())
    except (EvidenceError, OSError, UnicodeError) as error:
        print("ERROR: {0}".format(error), file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
