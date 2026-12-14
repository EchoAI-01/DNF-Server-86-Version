#!/usr/bin/env python3
"""Knowledge base validator and index generator (Python 3 standard library only).

Scans knowledge/architecture/ and knowledge/domains/ for Markdown documents with
YAML-like frontmatter, validates schema / uniqueness / internal links / code_roots,
and generates:
  - knowledge/INDEX.md
  - knowledge/domains/index.md
  - knowledge/protocol-map.md
"""

from __future__ import annotations

import argparse
import re
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any
from urllib.parse import unquote

REQUIRED_FIELDS = (
    "id",
    "title",
    "layer",
    "domain",
    "status",
    "protocols",
    "code_roots",
    "evidence",
    "updated",
)
LIST_FIELDS = {"protocols", "code_roots"}
VALID_LAYERS = {"domain", "architecture", "reference"}
VALID_STATUSES = {"active", "draft", "stub", "deprecated"}

STATUS_ORDER = ("active", "draft", "stub", "deprecated")

GENERATED_REL_PATHS = {
    "INDEX.md",
    "domains/index.md",
    "protocol-map.md",
}

# Match Markdown links [text](target) while ignoring images ![alt](target)
MD_LINK_RE = re.compile(r"(?<!!)\[([^\]]*)\]\(([^)]+)\)")
FENCE_RE = re.compile(r"^\s*(`{3,}|~{3,})")

# Protocol token patterns
PROTO_NOTI_RE = re.compile(r"^(?:NOTI|S2C)[:\-]?(?:0x)?([0-9A-Fa-f]{1,4})$", re.IGNORECASE)
PROTO_CMD_RE = re.compile(r"^CMD[:\-]?(?:0x)?([0-9A-Fa-f]{1,4})$", re.IGNORECASE)
PROTO_C2S_RE = re.compile(r"^(?:C2S|CS)[:\-]?(?:0x)?([0-9A-Fa-f]{1,4})$", re.IGNORECASE)
PROTO_HEX_RE = re.compile(r"^0x([0-9A-Fa-f]{1,4})$", re.IGNORECASE)


@dataclass
class DocRecord:
    path: Path
    rel_to_knowledge: str
    frontmatter: dict[str, Any]
    body: str
    body_start_line: int

    @property
    def doc_id(self) -> str:
        return str(self.frontmatter.get("id", "")).strip()

    @property
    def title(self) -> str:
        return str(self.frontmatter.get("title", "")).strip()

    @property
    def layer(self) -> str:
        return str(self.frontmatter.get("layer", "")).strip()

    @property
    def domain(self) -> str:
        return str(self.frontmatter.get("domain", "")).strip()

    @property
    def status(self) -> str:
        return str(self.frontmatter.get("status", "")).strip()

    @property
    def protocols(self) -> list[str]:
        val = self.frontmatter.get("protocols", [])
        return val if isinstance(val, list) else ([str(val)] if val else [])

    @property
    def code_roots(self) -> list[str]:
        val = self.frontmatter.get("code_roots", [])
        return val if isinstance(val, list) else ([str(val)] if val else [])

    @property
    def updated(self) -> str:
        return str(self.frontmatter.get("updated", "")).strip()


@dataclass
class ValidationResult:
    errors: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)

    @property
    def ok(self) -> bool:
        return len(self.errors) == 0


def strip_inline_comment(text: str) -> str:
    """Remove trailing # comments outside single/double quotes."""
    in_single = False
    in_double = False
    escaped = False
    for i, ch in enumerate(text):
        if escaped:
            escaped = False
            continue
        if in_double:
            if ch == "\\":
                escaped = True
            elif ch == '"':
                in_double = False
            continue
        if in_single:
            if ch == "'":
                in_single = False
            continue
        if ch == '"':
            in_double = True
        elif ch == "'":
            in_single = True
        elif ch == "#" and (i == 0 or text[i - 1].isspace()):
            return text[:i].rstrip()
    return text.rstrip()


def unquote_scalar(raw: str) -> str:
    """Strip surrounding whitespace and matching single/double quotes."""
    val = raw.strip()
    if len(val) >= 2 and val[0] == '"' and val[-1] == '"':
        inner = val[1:-1]
        inner = inner.replace('\\"', '"').replace("\\\\", "\\")
        return inner
    if len(val) >= 2 and val[0] == "'" and val[-1] == "'":
        inner = val[1:-1]
        inner = inner.replace("''", "'")
        return inner
    return val


def parse_inline_list(raw: str) -> list[str]:
    """Parse a YAML-like inline list `[a, b, "c, d"]`."""
    inner = raw.strip()
    if not (inner.startswith("[") and inner.endswith("]")):
        raise ValueError(f"Invalid inline list: {raw!r}")
    content = inner[1:-1].strip()
    if not content:
        return []

    items: list[str] = []
    buf: list[str] = []
    in_single = False
    in_double = False
    escaped = False

    for ch in content:
        if escaped:
            buf.append(ch)
            escaped = False
            continue
        if in_double:
            if ch == "\\":
                buf.append(ch)
                escaped = True
            elif ch == '"':
                buf.append(ch)
                in_double = False
            else:
                buf.append(ch)
            continue
        if in_single:
            if ch == "'":
                buf.append(ch)
                in_single = False
            else:
                buf.append(ch)
            continue
        if ch == '"':
            in_double = True
            buf.append(ch)
        elif ch == "'":
            in_single = True
            buf.append(ch)
        elif ch == ",":
            item = unquote_scalar("".join(buf))
            if item != "":
                items.append(item)
            buf = []
        else:
            buf.append(ch)

    if in_single or in_double:
        raise ValueError(f"Unclosed quote in inline list: {raw!r}")

    tail = unquote_scalar("".join(buf))
    if tail != "":
        items.append(tail)
    return items


def parse_frontmatter(text: str, file_label: str) -> tuple[dict[str, Any], str, int]:
    """Parse YAML-like frontmatter from a Markdown document.

    Returns (frontmatter_dict, body_text, body_start_line_1based).
    """
    if text.startswith("\ufeff"):
        text = text[1:]

    lines = text.splitlines()
    if not lines or lines[0].strip() != "---":
        raise ValueError(f"{file_label}: missing frontmatter opening '---' on line 1")

    end_idx = None
    for idx in range(1, len(lines)):
        stripped = lines[idx].strip()
        if stripped in ("---", "..."):
            end_idx = idx
            break

    if end_idx is None:
        raise ValueError(f"{file_label}: missing frontmatter closing '---'")

    fm_lines = lines[1:end_idx]
    body = "\n".join(lines[end_idx + 1 :])
    body_start_line = end_idx + 2

    data: dict[str, Any] = {}
    i = 0
    while i < len(fm_lines):
        raw_line = fm_lines[i]
        cleaned = strip_inline_comment(raw_line)
        if not cleaned.strip():
            i += 1
            continue

        if raw_line[0].isspace():
            raise ValueError(
                f"{file_label}:{i + 2}: unexpected indented line outside list: {raw_line!r}"
            )

        if ":" not in cleaned:
            raise ValueError(
                f"{file_label}:{i + 2}: expected 'key: value', got {raw_line!r}"
            )

        key_part, val_part = cleaned.split(":", 1)
        key = key_part.strip()
        if not key:
            raise ValueError(f"{file_label}:{i + 2}: empty key in frontmatter")
        val_str = val_part.strip()

        if val_str == "":
            # Look ahead for indented `- item` multi-line list
            items: list[str] = []
            j = i + 1
            while j < len(fm_lines):
                next_raw = fm_lines[j]
                next_clean = strip_inline_comment(next_raw)
                if not next_clean.strip():
                    j += 1
                    continue
                m = re.match(r"^\s+-\s*(.*)$", next_clean)
                if m:
                    item_val = unquote_scalar(m.group(1))
                    if item_val != "":
                        items.append(item_val)
                    j += 1
                else:
                    break
            if items:
                data[key] = items
                i = j
            else:
                data[key] = [] if key in LIST_FIELDS else ""
                i += 1
        elif val_str.startswith("["):
            if not val_str.endswith("]"):
                raise ValueError(
                    f"{file_label}:{i + 2}: unclosed inline list for key '{key}': {val_str!r}"
                )
            data[key] = parse_inline_list(val_str)
            i += 1
        else:
            data[key] = unquote_scalar(val_str)
            i += 1

    return data, body, body_start_line


def discover_markdown_files(knowledge_dir: Path) -> list[Path]:
    """Scan knowledge/architecture/ and knowledge/domains/ for .md files."""
    files: list[Path] = []
    for sub in ("architecture", "domains"):
        root = knowledge_dir / sub
        if not root.exists():
            continue
        for md in sorted(root.rglob("*.md")):
            rel = md.relative_to(knowledge_dir).as_posix()
            if rel in GENERATED_REL_PATHS:
                continue
            files.append(md)
    return files


def strip_inline_code(line: str) -> str:
    """Remove inline `...` code spans so links inside code are ignored."""
    return re.sub(r"`[^`]*`", "", line)


def extract_relative_links(body: str, body_start_line: int) -> list[tuple[int, str]]:
    """Extract (line_no, raw_target) for Markdown links outside fenced/inline code."""
    results: list[tuple[int, str]] = []
    in_fence = False
    fence_char = ""
    fence_len = 0

    for offset, line in enumerate(body.splitlines()):
        line_no = body_start_line + offset
        m_fence = FENCE_RE.match(line)
        if m_fence:
            marker = m_fence.group(1)
            if not in_fence:
                in_fence = True
                fence_char = marker[0]
                fence_len = len(marker)
            elif marker[0] == fence_char and len(marker) >= fence_len:
                in_fence = False
            continue
        if in_fence:
            continue

        cleaned = strip_inline_code(line)
        for match in MD_LINK_RE.finditer(cleaned):
            raw_target = match.group(2).strip()
            # Handle optional title in [text](path "title")
            if raw_target.startswith("<") and ">" in raw_target:
                target = raw_target[1 : raw_target.index(">")].strip()
            else:
                target = raw_target.split()[0] if raw_target else ""
            if not target:
                continue
            lower = target.lower()
            if (
                lower.startswith("http://")
                or lower.startswith("https://")
                or lower.startswith("mailto:")
                or target.startswith("#")
            ):
                continue
            results.append((line_no, target))
    return results


def validate_docs(
    docs: list[DocRecord],
    repo_root: Path,
    result: ValidationResult,
) -> None:
    """Validate frontmatter fields, ID uniqueness, internal links, and code_roots."""
    seen_ids: dict[str, str] = {}

    for doc in docs:
        fm = doc.frontmatter
        label = doc.rel_to_knowledge

        # 1. Required fields
        for req in REQUIRED_FIELDS:
            if req not in fm:
                result.errors.append(f"{label}: missing required frontmatter field '{req}'")

        # Non-empty scalar checks
        for scalar_key in ("id", "title", "layer", "domain", "status", "updated"):
            if scalar_key in fm:
                val = fm[scalar_key]
                if not isinstance(val, str) or not val.strip():
                    result.errors.append(
                        f"{label}: field '{scalar_key}' must be a non-empty string"
                    )

        # Evidence: non-empty string or list
        if "evidence" in fm:
            ev = fm["evidence"]
            if isinstance(ev, str):
                if not ev.strip():
                    result.errors.append(f"{label}: field 'evidence' must not be empty")
            elif isinstance(ev, list):
                if not ev:
                    result.warnings.append(f"{label}: field 'evidence' is an empty list")
            else:
                result.errors.append(f"{label}: field 'evidence' must be a string or list")

        # List fields
        for list_key in ("protocols", "code_roots"):
            if list_key in fm and not isinstance(fm[list_key], list):
                result.errors.append(
                    f"{label}: field '{list_key}' must be a list (e.g. [] or [a, b])"
                )

        # 2. Unique ID
        if doc.doc_id:
            if doc.doc_id in seen_ids:
                result.errors.append(
                    f"{label}: duplicate id '{doc.doc_id}' (already used in {seen_ids[doc.doc_id]})"
                )
            else:
                seen_ids[doc.doc_id] = label

        # 3. Enum checks
        if doc.layer and doc.layer not in VALID_LAYERS:
            result.errors.append(
                f"{label}: invalid layer '{doc.layer}' (expected one of {sorted(VALID_LAYERS)})"
            )
        if doc.status and doc.status not in VALID_STATUSES:
            result.errors.append(
                f"{label}: invalid status '{doc.status}' (expected one of {sorted(VALID_STATUSES)})"
            )

        # 4. Internal relative Markdown links
        for line_no, target in extract_relative_links(doc.body, doc.body_start_line):
            path_part = target.split("#", 1)[0].split("?", 1)[0]
            if not path_part:
                continue
            decoded = unquote(path_part)
            resolved = (doc.path.parent / decoded).resolve()
            if not resolved.exists():
                result.errors.append(
                    f"{label}:{line_no}: broken relative link '{target}'"
                )

        # 5. code_roots existence check
        for code_root in doc.code_roots:
            candidate = repo_root / code_root
            if not candidate.exists():
                result.warnings.append(
                    f"{label}: code_root path does not exist in repo: '{code_root}'"
                )


def normalize_protocol_key(raw: str) -> tuple[int, int, str, str]:
    """Return (group_order, numeric_val, kind_order_key, display_key) for sorting.

    Canonical display forms:
      - Client-to-server / bare hex: 0xXXXX
      - Server-to-client CMD: CMD-0xXXXX
      - Server-to-client NOTI: NOTI-0xXXXX
      - Non-hex identifiers: preserved as-is, sorted alphabetically after hex opcodes
    """
    token = raw.strip()
    m = PROTO_NOTI_RE.match(token)
    if m:
        val = int(m.group(1), 16)
        return (0, val, "2_NOTI", f"NOTI-0x{val:04X}")
    m = PROTO_CMD_RE.match(token)
    if m:
        val = int(m.group(1), 16)
        return (0, val, "1_CMD", f"CMD-0x{val:04X}")
    m = PROTO_C2S_RE.match(token)
    if m:
        val = int(m.group(1), 16)
        return (0, val, "0_C2S", f"0x{val:04X}")
    m = PROTO_HEX_RE.match(token)
    if m:
        val = int(m.group(1), 16)
        return (0, val, "0_C2S", f"0x{val:04X}")
    return (1, 0, token.lower(), token)


def resolve_protocol_doc(display_key: str, repo_root: Path) -> str | None:
    """Return path relative to knowledge/ (e.g. ../protocol/...) if protocol doc exists."""
    proto_game = repo_root / "protocol" / "game"
    c2s_dir = proto_game / "client-to-server"
    s2c_dir = proto_game / "server-to-client"

    candidates: list[Path] = []
    if display_key.startswith("NOTI-0x"):
        candidates.append(s2c_dir / f"{display_key}.md")
    elif display_key.startswith("CMD-0x"):
        candidates.append(s2c_dir / f"{display_key}.md")
    elif display_key.startswith("0x"):
        candidates.append(c2s_dir / f"{display_key}.md")
        candidates.append(s2c_dir / f"NOTI-{display_key}.md")
        candidates.append(s2c_dir / f"CMD-{display_key}.md")

    for cand in candidates:
        if cand.exists():
            rel = cand.relative_to(repo_root).as_posix()
            return f"../{rel}"
    return None


def md_escape(text: str) -> str:
    return text.replace("|", "\\|").replace("\n", " ").strip()


def group_domain_docs(docs: list[DocRecord]) -> list[dict[str, Any]]:
    """Aggregate documents under knowledge/domains/ into per-domain summaries."""
    by_slug: dict[str, list[DocRecord]] = defaultdict(list)
    for doc in docs:
        if not doc.rel_to_knowledge.startswith("domains/"):
            continue
        parts = doc.rel_to_knowledge.split("/")
        if len(parts) >= 3:
            slug = parts[1]
        else:
            slug = doc.domain or Path(parts[1]).stem
        by_slug[slug].append(doc)

    summaries: list[dict[str, Any]] = []
    for slug in sorted(by_slug):
        group = sorted(by_slug[slug], key=lambda d: d.rel_to_knowledge)
        # Pick primary doc: README.md / overview.md / index.md first
        primary = group[0]
        for pref in ("README.md", "overview.md", "index.md"):
            for d in group:
                if d.path.name.lower() == pref.lower():
                    primary = d
                    break
            else:
                continue
            break

        protocols_set: dict[str, tuple[int, int, str, str]] = {}
        code_roots_set: set[str] = set()
        for d in group:
            for p in d.protocols:
                norm = normalize_protocol_key(p)
                protocols_set[norm[3]] = norm
            for cr in d.code_roots:
                code_roots_set.add(cr)

        sorted_protos = [k for _, k in sorted((v, k) for k, v in protocols_set.items())]
        sorted_roots = sorted(code_roots_set)

        summaries.append(
            {
                "slug": slug,
                "primary": primary,
                "title": primary.title or slug,
                "status": primary.status or "draft",
                "count": len(group),
                "protocols": sorted_protos,
                "code_roots": sorted_roots,
                "docs": group,
            }
        )
    return summaries


def render_index_md(docs: list[DocRecord], domain_summaries: list[dict[str, Any]]) -> str:
    """Render knowledge/INDEX.md."""
    status_counts = Counter(d.status for d in docs)
    arch_docs = sorted(
        [d for d in docs if d.rel_to_knowledge.startswith("architecture/")],
        key=lambda d: d.rel_to_knowledge,
    )

    lines: list[str] = [
        "# Knowledge Base Index",
        "",
        "> 本文件由 `knowledge/scripts/build-index.py` 自动生成，请勿手工编辑。",
        "",
        "## 状态概览",
        "",
        f"- 文档总数：**{len(docs)}**（架构规范：{len(arch_docs)}，业务领域文档：{len(docs) - len(arch_docs)}，业务域数：{len(domain_summaries)}）",
        "",
        "| 状态 | 数量 |",
        "| --- | ---: |",
    ]
    for st in STATUS_ORDER:
        lines.append(f"| `{st}` | {status_counts.get(st, 0)} |")

    lines.extend(
        [
            "",
            "## 常用入口",
            "",
            "- [资料库说明](README.md)",
            "- [业务领域注册表](domains/index.md)",
            "- [协议反查表](protocol-map.md)",
            "- [旧文档迁移台账说明](migration/README.md)",
            "- [协议权威目录](../protocol/catalog.md)",
            "",
            "## 架构与跨领域规范",
            "",
        ]
    )

    if arch_docs:
        lines.extend(
            [
                "| ID | 标题 | 状态 | 代码入口 | 更新日期 |",
                "| --- | --- | --- | --- | --- |",
            ]
        )
        for d in arch_docs:
            roots = ", ".join(f"`{md_escape(r)}`" for r in d.code_roots[:3])
            if len(d.code_roots) > 3:
                roots += f" 等 {len(d.code_roots)} 项"
            lines.append(
                f"| `{md_escape(d.doc_id)}` | [{md_escape(d.title)}]({d.rel_to_knowledge}) "
                f"| `{md_escape(d.status)}` | {roots or '-'} | {md_escape(d.updated)} |"
            )
    else:
        lines.append("_暂无架构文档。_")

    lines.extend(
        [
            "",
            "## 业务领域",
            "",
        ]
    )

    if domain_summaries:
        lines.extend(
            [
                "| 域目录 | 标题 | 状态 | 文档数 | 关联协议 |",
                "| --- | --- | --- | ---: | --- |",
            ]
        )
        for dom in domain_summaries:
            primary: DocRecord = dom["primary"]
            protos = ", ".join(f"`{p}`" for p in dom["protocols"][:5])
            if len(dom["protocols"]) > 5:
                protos += f" 等 {len(dom['protocols'])} 条"
            lines.append(
                f"| `{dom['slug']}` | [{md_escape(dom['title'])}]({primary.rel_to_knowledge}) "
                f"| `{md_escape(dom['status'])}` | {dom['count']} | {protos or '-'} |"
            )
    else:
        lines.append("_暂无业务领域文档。_")

    lines.append("")
    return "\n".join(lines)


def render_domains_index_md(domain_summaries: list[dict[str, Any]]) -> str:
    """Render knowledge/domains/index.md."""
    lines: list[str] = [
        "# 业务领域注册表",
        "",
        "> 本文件由 `knowledge/scripts/build-index.py` 自动生成，请勿手工编辑。",
        "",
        "返回 [Knowledge Base 总地图](../INDEX.md) | 查看 [协议反查表](../protocol-map.md)",
        "",
    ]

    if domain_summaries:
        lines.extend(
            [
                "| 域目录 | 标题 | 状态 | 文档数 | 关联协议 | 代码入口 |",
                "| --- | --- | --- | ---: | --- | --- |",
            ]
        )
        for dom in domain_summaries:
            primary: DocRecord = dom["primary"]
            rel_from_domains = primary.rel_to_knowledge.removeprefix("domains/")
            protos = ", ".join(f"`{p}`" for p in dom["protocols"][:6])
            if len(dom["protocols"]) > 6:
                protos += f" 等 {len(dom['protocols'])} 条"
            roots = ", ".join(f"`{md_escape(r)}`" for r in dom["code_roots"][:3])
            if len(dom["code_roots"]) > 3:
                roots += f" 等 {len(dom['code_roots'])} 项"
            lines.append(
                f"| `{dom['slug']}` | [{md_escape(dom['title'])}]({rel_from_domains}) "
                f"| `{md_escape(dom['status'])}` | {dom['count']} "
                f"| {protos or '-'} | {roots or '-'} |"
            )
    else:
        lines.append("_暂无已登记的业务领域。_")

    lines.append("")
    return "\n".join(lines)


def render_protocol_map_md(docs: list[DocRecord], repo_root: Path) -> str:
    """Render knowledge/protocol-map.md."""
    proto_entries: dict[str, tuple[tuple[int, int, str, str], list[DocRecord]]] = {}
    for doc in docs:
        for raw_proto in doc.protocols:
            norm = normalize_protocol_key(raw_proto)
            display_key = norm[3]
            if display_key not in proto_entries:
                proto_entries[display_key] = (norm, [])
            if doc not in proto_entries[display_key][1]:
                proto_entries[display_key][1].append(doc)

    sorted_items = sorted(proto_entries.items(), key=lambda kv: kv[1][0])

    lines: list[str] = [
        "# 协议反查表",
        "",
        "> 本文件由 `knowledge/scripts/build-index.py` 自动生成，请勿手工编辑。",
        "",
        "返回 [Knowledge Base 总地图](INDEX.md) | 查看 [业务领域注册表](domains/index.md)",
        "",
    ]

    if sorted_items:
        lines.extend(
            [
                "| 协议号 | 协议库文档 | 关联 Knowledge 文档 |",
                "| --- | --- | --- |",
            ]
        )
        for display_key, (_, linked_docs) in sorted_items:
            proto_rel = resolve_protocol_doc(display_key, repo_root)
            proto_cell = (
                f"[{Path(proto_rel).name}]({proto_rel})" if proto_rel else "-"
            )
            doc_links = ", ".join(
                f"[{md_escape(d.title)}]({d.rel_to_knowledge})"
                for d in sorted(linked_docs, key=lambda x: x.rel_to_knowledge)
            )
            lines.append(f"| `{md_escape(display_key)}` | {proto_cell} | {doc_links} |")
    else:
        lines.append("_暂无声明关联协议的文档。_")

    lines.append("")
    return "\n".join(lines)


def write_utf8(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8", newline="\n")


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    default_repo_root = Path(__file__).resolve().parents[2]
    parser = argparse.ArgumentParser(
        description="Validate knowledge/ frontmatter & links and generate index files."
    )
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=default_repo_root,
        help=f"Repository root path (default: {default_repo_root})",
    )
    parser.add_argument(
        "--check",
        action="store_true",
        help="Validate only without writing generated index files; exit non-zero on error.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    repo_root = args.repo_root.resolve()
    knowledge_dir = repo_root / "knowledge"

    if not knowledge_dir.exists():
        print(f"[ERROR] knowledge directory not found: {knowledge_dir}", file=sys.stderr)
        return 1

    result = ValidationResult()
    docs: list[DocRecord] = []

    for md_path in discover_markdown_files(knowledge_dir):
        rel = md_path.relative_to(knowledge_dir).as_posix()
        try:
            text = md_path.read_text(encoding="utf-8")
            fm, body, body_start_line = parse_frontmatter(text, rel)
            docs.append(
                DocRecord(
                    path=md_path,
                    rel_to_knowledge=rel,
                    frontmatter=fm,
                    body=body,
                    body_start_line=body_start_line,
                )
            )
        except Exception as exc:
            result.errors.append(str(exc))

    validate_docs(docs, repo_root, result)

    for warn in result.warnings:
        print(f"[WARN] {warn}", file=sys.stderr)
    for err in result.errors:
        print(f"[ERROR] {err}", file=sys.stderr)

    if not result.ok:
        print(
            f"Validation failed: {len(result.errors)} error(s), {len(result.warnings)} warning(s).",
            file=sys.stderr,
        )
        return 1

    if args.check:
        print(
            f"Validation passed: {len(docs)} document(s), {len(result.warnings)} warning(s)."
        )
        return 0

    domain_summaries = group_domain_docs(docs)
    write_utf8(knowledge_dir / "INDEX.md", render_index_md(docs, domain_summaries))
    write_utf8(
        knowledge_dir / "domains" / "index.md",
        render_domains_index_md(domain_summaries),
    )
    write_utf8(
        knowledge_dir / "protocol-map.md",
        render_protocol_map_md(docs, repo_root),
    )

    print(
        f"Generated index files for {len(docs)} document(s) "
        f"({len(domain_summaries)} domain(s), {len(result.warnings)} warning(s))."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
