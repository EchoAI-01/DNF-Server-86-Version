#!/usr/bin/env python3
"""Generate and merge the legacy documentation migration ledger (TSV).

Pure Python 3 standard library implementation.
Scans:
  1. server-docs: <repo-root>/Docs (recursive *.md)
  2. server-document-root: <repo-root>/Document top-level (*.md as file, subdirs as dir summary)
  3. workspace-document-root: E:\\Project\\DNF\\Document top-level *.md (if present)

Writes UTF-8 TSV to knowledge/migration/ledger.tsv, preserving any existing rows
whose status is not 'pending'.
"""

from __future__ import annotations

import argparse
import csv
import re
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

COLUMNS = (
    "source_group",
    "source_path",
    "kind",
    "suggested_domain",
    "suggested_action",
    "status",
    "target_path",
    "notes",
)

DATE_RE = re.compile(r"(?<!\d)20\d{6}(?!\d)")

# Ordered domain keyword rules (matched against lowercased filename/path stem).
# More specific business domains come before broader architecture keywords.
DOMAIN_RULES: list[tuple[str, tuple[str, ...]]] = [
    (
        "contracts",
        (
            "契约",
            "黑钻",
            "contract",
            "premium",
        ),
    ),
    (
        "auction",
        (
            "拍卖行",
            "拍卖",
            "auction",
            "金币寄售",
        ),
    ),
    (
        "shop",
        (
            "商城",
            "cera",
            "礼包",
            "加百利",
            "商店",
            "shop",
            "itemsale",
            "nametagshop",
        ),
    ),
    (
        "mail",
        (
            "邮箱",
            "邮件",
            "mail",
        ),
    ),
    (
        "creature",
        (
            "宠物",
            "creature",
        ),
    ),
    (
        "drops",
        (
            "掉落",
            "翻牌",
            "罐子",
            "drop",
            "真紫",
            "假紫",
            "sealedtreasure",
            "goldsilverhorn",
            "封印",
        ),
    ),
    (
        "activities",
        (
            "活动",
            "activity",
            "activities",
            "在线奖励",
            "幸运角色",
            "luckystar",
            "joust",
            "heras",
            "taukingdom",
            "tau-kingdom",
        ),
    ),
    (
        "party-p2p",
        (
            "组队",
            "party",
            "p2p",
            "假人",
            "陪练",
            "志愿兵",
        ),
    ),
    (
        "quest",
        (
            "任务",
            "quest",
            "achievement",
            "成就",
            "awakening",
            "觉醒",
            "左右槽开启",
        ),
    ),
    (
        "dungeon",
        (
            "副本",
            "地下城",
            "塔",
            "虚弱",
            "dungeon",
            "tower",
            "anton",
            "安图恩",
            "abyss",
            "深渊",
            "revivecoin",
            "复活币",
            "sainthorn",
            "nextround",
        ),
    ),
    (
        "inventory",
        (
            "背包",
            "仓库",
            "物品",
            "inventory",
            "item",
            "equipment",
            "装备",
            "avatar",
            "时装",
            "装扮",
            "collectionbox",
            "收集箱",
            "materialbag",
            "cargo",
            "title",
            "称号",
            "消耗品",
            "consumable",
            "craft",
            "reseal",
            "socket",
            "amplification",
        ),
    ),
    (
        "architecture",
        (
            "架构",
            "规范",
            "接入",
            "时钟",
            "architecture",
            "clock",
            "refactor",
            "startup",
            "host",
            "database",
            "schema",
            "migration",
            "buildandtest",
            "networking",
            "protocol",
            "baseline",
            "guidelines",
            "领域",
            "事务",
            "端口",
            "crap",
            "benchmark",
            "docker",
            "deployment",
            "login-session",
            "gateapi",
            "gm-",
            "gm工具",
        ),
    ),
]

RETIRE_KEYWORDS = (
    "验收",
    "acceptance",
    "closeout",
    "deployment",
    "调查",
    "investigation",
    "排查",
    "diagnosis",
    "research",
    "临时",
    "实验",
    "实测",
    "followup",
    "handoff",
    "crash",
    "audit",
    "复核",
    "清理",
    "盘点",
    "核对",
    "issue",
    "fix",
    "verification",
    "prototype",
    "可行性",
    "普查",
    "贴吧",
    "开源帖",
    "pr207",
)

EPHEMERAL_DIR_NAMES = {
    "tasks",
    "outputs",
    "verification",
    "investigations",
    "deployments",
    "evidence",
    "releases",
    "repository-split-verification",
}


@dataclass
class LedgerRow:
    source_group: str
    source_path: str
    kind: str
    suggested_domain: str
    suggested_action: str
    status: str = "pending"
    target_path: str = ""
    notes: str = ""

    def key(self) -> tuple[str, str]:
        return (self.source_group, self.source_path)

    def to_list(self) -> list[str]:
        return [
            self.source_group,
            self.source_path,
            self.kind,
            self.suggested_domain,
            self.suggested_action,
            self.status,
            self.target_path,
            self.notes,
        ]


def infer_domain(name: str) -> str:
    lower = name.lower()
    for domain, keywords in DOMAIN_RULES:
        for kw in keywords:
            if kw in lower:
                return domain
    return "unclassified"


def infer_action(name: str, kind: str) -> str:
    lower = name.lower()
    if kind == "dir":
        if lower.rstrip("/") in EPHEMERAL_DIR_NAMES:
            return "retire-after-distill"
    if DATE_RE.search(name):
        return "retire-after-distill"
    for kw in RETIRE_KEYWORDS:
        if kw in lower:
            return "retire-after-distill"
    return "migrate"


def count_dir_contents(directory: Path) -> tuple[int, int]:
    """Return (total_files, markdown_files) inside directory recursively."""
    total = 0
    md_count = 0
    for item in directory.rglob("*"):
        if item.is_file():
            total += 1
            if item.suffix.lower() == ".md":
                md_count += 1
    return total, md_count


def scan_sources(
    repo_root: Path,
    workspace_doc_root: Path | None,
) -> list[LedgerRow]:
    rows: list[LedgerRow] = []

    # 1. server-docs: <repo-root>/Docs recursive *.md
    docs_dir = repo_root / "Docs"
    if docs_dir.is_dir():
        for md in sorted(docs_dir.rglob("*.md"), key=lambda p: p.as_posix().lower()):
            rel = md.relative_to(repo_root).as_posix()
            rows.append(
                LedgerRow(
                    source_group="server-docs",
                    source_path=rel,
                    kind="file",
                    suggested_domain=infer_domain(rel),
                    suggested_action=infer_action(md.name, "file"),
                )
            )

    # 2. server-document-root: <repo-root>/Document top-level only
    doc_dir = repo_root / "Document"
    if doc_dir.is_dir():
        entries = sorted(doc_dir.iterdir(), key=lambda p: (not p.is_dir(), p.name.lower()))
        for entry in entries:
            if entry.is_dir():
                rel = entry.relative_to(repo_root).as_posix() + "/"
                total_files, md_files = count_dir_contents(entry)
                rows.append(
                    LedgerRow(
                        source_group="server-document-root",
                        source_path=rel,
                        kind="dir",
                        suggested_domain=infer_domain(entry.name),
                        suggested_action=infer_action(entry.name, "dir"),
                        notes=f"dir summary: {total_files} files ({md_files} .md)",
                    )
                )
            elif entry.is_file() and entry.suffix.lower() == ".md":
                rel = entry.relative_to(repo_root).as_posix()
                rows.append(
                    LedgerRow(
                        source_group="server-document-root",
                        source_path=rel,
                        kind="file",
                        suggested_domain=infer_domain(entry.name),
                        suggested_action=infer_action(entry.name, "file"),
                    )
                )

    # 3. workspace-document-root: E:\Project\DNF\Document top-level *.md
    if workspace_doc_root is not None and workspace_doc_root.is_dir():
        for entry in sorted(workspace_doc_root.iterdir(), key=lambda p: p.name.lower()):
            if entry.is_file() and entry.suffix.lower() == ".md":
                rel = f"Document/{entry.name}"
                rows.append(
                    LedgerRow(
                        source_group="workspace-document-root",
                        source_path=rel,
                        kind="file",
                        suggested_domain=infer_domain(entry.name),
                        suggested_action=infer_action(entry.name, "file"),
                    )
                )

    return rows


def load_existing_ledger(path: Path) -> dict[tuple[str, str], LedgerRow]:
    if not path.is_file():
        return {}
    existing: dict[tuple[str, str], LedgerRow] = {}
    with path.open("r", encoding="utf-8", newline="") as fh:
        reader = csv.DictReader(fh, delimiter="\t")
        for raw in reader:
            sg = (raw.get("source_group") or "").strip()
            sp = (raw.get("source_path") or "").strip()
            if not sg or not sp:
                continue
            row = LedgerRow(
                source_group=sg,
                source_path=sp,
                kind=(raw.get("kind") or "file").strip(),
                suggested_domain=(raw.get("suggested_domain") or "unclassified").strip(),
                suggested_action=(raw.get("suggested_action") or "migrate").strip(),
                status=(raw.get("status") or "pending").strip() or "pending",
                target_path=(raw.get("target_path") or "").strip(),
                notes=(raw.get("notes") or "").strip(),
            )
            existing[row.key()] = row
    return existing


def merge_rows(
    scanned: list[LedgerRow],
    existing: dict[tuple[str, str], LedgerRow],
) -> list[LedgerRow]:
    merged: list[LedgerRow] = []
    seen_keys: set[tuple[str, str]] = set()

    for fresh in scanned:
        key = fresh.key()
        seen_keys.add(key)
        prev = existing.get(key)
        if prev is not None and prev.status != "pending":
            # Preserve manually triaged/migrated/retired rows
            merged.append(prev)
        else:
            merged.append(fresh)

    # Also retain historical non-pending rows whose source files were already retired/moved
    for key, prev in existing.items():
        if key not in seen_keys and prev.status != "pending":
            merged.append(prev)

    group_order = {
        "server-docs": 0,
        "server-document-root": 1,
        "workspace-document-root": 2,
    }
    merged.sort(
        key=lambda r: (
            group_order.get(r.source_group, 99),
            0 if r.kind == "dir" else 1,
            r.source_path.lower(),
        )
    )
    return merged


def write_ledger(path: Path, rows: list[LedgerRow]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as fh:
        writer = csv.writer(fh, delimiter="\t", lineterminator="\n")
        writer.writerow(COLUMNS)
        for row in rows:
            writer.writerow(row.to_list())


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    default_repo_root = Path(__file__).resolve().parents[2]
    default_workspace_doc = Path(r"E:\Project\DNF\Document")
    parser = argparse.ArgumentParser(
        description="Generate or refresh knowledge/migration/ledger.tsv from legacy doc sources."
    )
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=default_repo_root,
        help=f"Repository root path (default: {default_repo_root})",
    )
    parser.add_argument(
        "--workspace-doc-root",
        type=Path,
        default=default_workspace_doc,
        help=f"Workspace top-level Document directory (default: {default_workspace_doc})",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=None,
        help="Output TSV path (default: <repo-root>/knowledge/migration/ledger.tsv)",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    repo_root = args.repo_root.resolve()
    workspace_doc_root = args.workspace_doc_root.resolve() if args.workspace_doc_root else None
    output_path = (
        args.output.resolve()
        if args.output is not None
        else repo_root / "knowledge" / "migration" / "ledger.tsv"
    )

    existing = load_existing_ledger(output_path)
    scanned = scan_sources(repo_root, workspace_doc_root)
    merged = merge_rows(scanned, existing)
    write_ledger(output_path, merged)

    by_group = Counter(r.source_group for r in merged)
    by_action = Counter(r.suggested_action for r in merged)
    by_domain = Counter(r.suggested_domain for r in merged)
    by_status = Counter(r.status for r in merged)

    print(f"Wrote {len(merged)} rows to {output_path}")
    print("By source_group:", dict(sorted(by_group.items())))
    print("By suggested_action:", dict(sorted(by_action.items())))
    print("By status:", dict(sorted(by_status.items())))
    print("By suggested_domain:", dict(sorted(by_domain.items())))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
