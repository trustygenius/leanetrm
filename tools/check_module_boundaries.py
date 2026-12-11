#!/usr/bin/env python3
"""Stage 0 core-and-product-modules ownership map validator and boundary guard (D570).

Enforces the module layer rules and Stage 0 non-regression baselines across:
- `OpenEtrm.Shared` isolation (zero references to application layers or modules)
- Shared backend `.cs` files naming module types, partial-core members, product codes, or SQL objects
- Shared web files (`web/src/`) importing module files or naming module product codes
- Cross-module backend and web references (`module A -> module B`)
- Database migration ownership headers (`> migrationCutoff`), direction rules,
  shared-table product columns/foreign keys, and shared SQL function branches.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from collections import defaultdict
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_MAP_PATH = ROOT / "docs" / "module-ownership.json"

IDENT_RE = re.compile(r"\b[A-Za-z_][A-Za-z0-9_]*\b")
QUALIFIED_RE = re.compile(r"\b([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z_][A-Za-z0-9_]*)\b")
SQL_QUALIFIED_RE = re.compile(r"\b([a-z_][a-z0-9_]*)\.([a-z_][a-z0-9_]*)\b")

CS_NAMESPACE_RE = re.compile(r"\bnamespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*(?:;|\{)")
CS_USING_STATIC_RE = re.compile(r"\busing\s+static\s+([A-Za-z_][A-Za-z0-9_.]*)\s*;")
CS_USING_ALIAS_RE = re.compile(
    r"\busing\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([A-Za-z_][A-Za-z0-9_.]*)\s*;"
)
CS_USING_NS_RE = re.compile(
    r"\busing\s+(?!static\b)(?!var\b)(?!\()([A-Za-z_][A-Za-z0-9_.]*)\s*;"
)
CS_MEMBER_DECL_RE = re.compile(
    r"\b(?:public|internal)\s+"
    r"(?:(?:static|readonly|virtual|override|sealed|async|extern|unsafe|new|required)\s+)*"
    r"[A-Za-z_][A-Za-z0-9_<>,.\[\]?\s]*?\s+"
    r"([A-Z][A-Za-z0-9_]*)\s*(?:\(|=>|\{|;)"
)
CS_SHARED_FORBIDDEN_NS_PREFIXES = (
    "OpenEtrm.Api",
    "OpenEtrm.MarketData",
    "OpenEtrm.Rates",
    "OpenEtrm.Automation",
    "OpenEtrm.Security",
    "OpenEtrm.Worker",
)

GENERIC_MEMBER_NAMES = frozenset(
    {
        "Id",
        "Name",
        "Value",
        "Count",
        "Read",
        "Load",
        "Save",
        "Create",
        "Build",
        "Validate",
        "Equals",
        "GetHashCode",
        "ToString",
        "Default",
        "Empty",
        "None",
        "Parse",
        "Format",
        "Run",
    }
)

TS_IMPORT_RE = re.compile(
    r"""(?:^|[;\n])\s*(?:import|export)\s+(?:type\s+)?"""
    r"""(?:(?:\*(?:\s+as\s+[A-Za-z_$][\w$]*)?|\{[^;{}]*\}|[A-Za-z_$][\w$]*(?:\s*,\s*(?:\{[^;{}]*\}|\*\s+as\s+[A-Za-z_$][\w$]*))?)\s+from\s+)?"""
    r"""["']([^"']+)["']"""
    r"""|\bimport\s*\(\s*["']([^"']+)["']\s*\)"""
)

MIGRATION_NAME_RE = re.compile(r"^([0-9]{4})_[a-z0-9_]+\.sql$")
MIGRATION_MODULE_HEADER_RE = re.compile(
    r"^\s*--\s*module\s*:\s*([a-z][a-z0-9_]*)\s*$", re.IGNORECASE
)

SQL_CREATE_TABLE_RE = re.compile(
    r"^\s*CREATE\s+(?:(TEMP|TEMPORARY)\s+)?(?:UNLOGGED\s+)?TABLE\s+"
    r"(?:IF\s+NOT\s+EXISTS\s+)?([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_DROP_TABLE_RE = re.compile(
    r"^\s*DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_ALTER_TABLE_RE = re.compile(
    r"^\s*ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_ALTER_ADD_COLUMN_RE = re.compile(
    r"\bADD\s+(?:COLUMN\s+)?(?:IF\s+NOT\s+EXISTS\s+)?([a-z_][a-z0-9_]*)\s+"
    r"(?!CONSTRAINT\b|FOREIGN\b|PRIMARY\b|UNIQUE\b|CHECK\b|EXCLUDE\b)",
    re.IGNORECASE,
)
SQL_ALTER_DROP_COLUMN_RE = re.compile(
    r"\bDROP\s+(?:COLUMN\s+)?(?:IF\s+EXISTS\s+)?"
    r"(?!CONSTRAINT\b|FOREIGN\b|PRIMARY\b|UNIQUE\b|CHECK\b|EXCLUDE\b|DEFAULT\b|NOT\b|EXPRESSION\b|IDENTITY\b)"
    r"([a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_ALTER_SET_SCHEMA_RE = re.compile(
    r"\bSET\s+SCHEMA\s+([a-z_][a-z0-9_]*)\b", re.IGNORECASE
)
SQL_CREATE_FUNCTION_RE = re.compile(
    r"^\s*CREATE\s+(?:OR\s+REPLACE\s+)?FUNCTION\s+"
    r"([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\s*\(",
    re.IGNORECASE,
)
SQL_DROP_FUNCTION_RE = re.compile(
    r"^\s*DROP\s+FUNCTION\s+(?:IF\s+EXISTS\s+)?([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\s*(\()?",
    re.IGNORECASE,
)
SQL_CREATE_POLICY_RE = re.compile(
    r"^\s*CREATE\s+POLICY\s+([a-z_][a-z0-9_]*)\s+ON\s+([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_DROP_POLICY_RE = re.compile(
    r"^\s*DROP\s+POLICY\s+(?:IF\s+EXISTS\s+)?([a-z_][a-z0-9_]*)\s+ON\s+"
    r"([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b",
    re.IGNORECASE,
)
SQL_REFERENCES_RE = re.compile(
    r"\bREFERENCES\s+([a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*)\b", re.IGNORECASE
)
SQL_SINGLE_QUOTED_RE = re.compile(r"'((?:''|[^'])*)'")

WEB_STATIC_FILES = (
    "web/src/index.html",
    "web/src/app.css",
    "web/src/blotter.html",
    "web/src/position.html",
)


CS_LEX_RE = re.compile(
    r"//[^\n]*"
    r"|/\*[^*]*(?:\*(?!/)[^*]*)*\*/"
    r'|("{3,})[\s\S]*?\1'
    r'|"(?:\\.|[^"\\])*"'
    r"|'(?:\\.|[^'\\])*'"
    r'|@(?:"(?:""|[^"])*"|\$"(?:""|[^"])*")'
    r'|\$(?:\$*("{3,})[\s\S]*?\2|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*")'
)
TS_LEX_RE = re.compile(
    r"//[^\n]*"
    r"|/\*[^*]*(?:\*(?!/)[^*]*)*\*/"
    r'|"(?:\\.|[^"\\])*"'
    r"|'(?:\\.|[^'\\])*'"
    r"|`(?:\\.|[^`\\])*`"
)
SQL_LEX_RE = re.compile(
    r"--[^\n]*"
    r"|/\*[^*]*(?:\*(?!/)[^*]*)*\*/"
    r"|'(?:''|[^'])*'"
    r"|\$\$[^$]*(?:\$(?!\$)[^$]*)*\$\$"
    r"|\$([A-Za-z_][A-Za-z0-9_]*)\$[\s\S]*?\$\1\$"
)
SQL_SPLIT_RE = re.compile(
    r"'(?:''|[^'])*'"
    r"|\$\$[^$]*(?:\$(?!\$)[^$]*)*\$\$"
    r"|\$([A-Za-z_][A-Za-z0-9_]*)\$[\s\S]*?\$\1\$"
    r"|;"
)


@dataclass(frozen=True)
class CSharpFileInfo:
    """Parsed structural summary of one C# source file."""

    path: str
    namespace: str
    usings: frozenset[str]
    aliases: dict[str, str]
    static_usings: frozenset[str]
    top_level_types: frozenset[str]
    partial_core_members: frozenset[tuple[str, str]]
    identifiers: frozenset[str]
    qualified_pairs: frozenset[tuple[str, str]]
    string_literals: frozenset[str]
    sql_identifiers: frozenset[str]


@dataclass(frozen=True)
class WebFileInfo:
    """Parsed structural summary of one web client source file."""

    path: str
    imports: tuple[str, ...]
    string_literals: frozenset[str]
    raw_text: str


@dataclass(frozen=True)
class BoundaryReport:
    """Measured Stage 0 coupling and boundary findings across a repository."""

    shared_layer_violations: list[str]
    shared_backend_mentions: dict[str, dict[str, list[str]]]
    shared_web_mentions: dict[str, dict[str, list[str]]]
    cross_module_backend: dict[str, dict[str, dict[str, list[str]]]]
    cross_module_web: dict[str, dict[str, dict[str, list[str]]]]
    migration_header_errors: list[str]
    migration_direction_errors: list[str]
    shared_sql_table_exceptions: list[dict[str, str]]
    shared_sql_function_exceptions: dict[str, dict[str, list[str]]]
    sql_tables_by_owner: dict[str, list[str]]
    sql_functions_by_owner: dict[str, list[str]]
    sql_policies_by_owner: dict[str, list[str]]


def load_ownership_map(path: Path = DEFAULT_MAP_PATH) -> dict[str, Any]:
    """Load the checked-in JSON module ownership map."""
    return json.loads(path.read_text(encoding="utf-8"))


def strip_csharp_comments_and_strings(text: str) -> tuple[str, list[str]]:
    """Strip C# comments and extract string literals in one regex pass."""
    strings: list[str] = []

    def replace(match: re.Match[str]) -> str:
        tok = match.group(0)
        if tok.startswith("//"):
            return ""
        if tok.startswith("/*"):
            return " "
        if tok.startswith("'"):
            return "''"
        if '"""' in tok[:5]:
            first = tok.find('"""')
            quotes = 0
            idx = first
            while idx < len(tok) and tok[idx] == '"':
                quotes += 1
                idx += 1
            strings.append(tok[idx : len(tok) - quotes])
            return '""'
        if tok.startswith(('@"', '$@"', '@$"')):
            start = tok.find('"') + 1
            strings.append(tok[start:-1].replace('""', '"'))
            return '""'
        start = tok.find('"') + 1
        strings.append(tok[start:-1])
        return '""'

    code = CS_LEX_RE.sub(replace, text)
    return code, strings


CS_BRACE_OR_TYPE_RE = re.compile(
    r"\{|\}|\b(?:class|record(?:\s+struct|\s+class)?|struct|interface|enum)\s+([A-Z][A-Za-z0-9_]*)\b"
)
CS_BLOCK_NS_RE = re.compile(r"\bnamespace\s+[A-Za-z_][A-Za-z0-9_.]*\s*\{")


def _extract_csharp_types_and_partial_members(
    code: str, core_partial_types: frozenset[str]
) -> tuple[frozenset[str], frozenset[tuple[str, str]]]:
    """Extract top-level non-private types and (CoreType, Member) pairs in partial core blocks."""
    top_depth = 1 if CS_BLOCK_NS_RE.search(code) else 0

    types: set[str] = set()
    partial_members: set[tuple[str, str]] = set()
    partial_block_ranges: list[tuple[str, int, int]] = []

    depth = 0
    pending_partial_core: str | None = None
    active_partial_core: str | None = None
    active_partial_depth: int | None = None
    active_partial_start: int | None = None

    for match in CS_BRACE_OR_TYPE_RE.finditer(code):
        token = match.group(0)
        if token == "{":
            depth += 1
            if pending_partial_core is not None and active_partial_depth is None:
                active_partial_core = pending_partial_core
                active_partial_depth = depth
                active_partial_start = match.end()
                pending_partial_core = None
        elif token == "}":
            if active_partial_depth is not None and depth == active_partial_depth:
                assert active_partial_core is not None
                assert active_partial_start is not None
                partial_block_ranges.append(
                    (active_partial_core, active_partial_start, match.start())
                )
                active_partial_core = None
                active_partial_depth = None
                active_partial_start = None
            depth = max(0, depth - 1)
        elif depth == top_depth:
            line_start = code.rfind("\n", 0, match.start()) + 1
            prefix = code[line_start : match.start()]
            # Ignore generic constraints like `where T : class` or `new()`
            if "where " in prefix or ":" in prefix:
                continue
            prefix_words = set(IDENT_RE.findall(prefix))
            name = match.group(1)
            if "partial" in prefix_words and name in core_partial_types:
                pending_partial_core = name
            elif "private" not in prefix_words and "file" not in prefix_words:
                types.add(name)

    for core_name, start, end in partial_block_ranges:
        body = code[start:end]
        inner_depth = 0
        line_chunks: list[str] = []
        for ch in body:
            if ch == "{":
                inner_depth += 1
                line_chunks.append("{" if inner_depth == 1 else " ")
            elif ch == "}":
                inner_depth = max(0, inner_depth - 1)
                line_chunks.append("}" if inner_depth == 0 else " ")
            elif inner_depth == 0:
                line_chunks.append(ch)
            else:
                line_chunks.append(" ")
        flat_body = "".join(line_chunks)
        for m in CS_MEMBER_DECL_RE.finditer(flat_body):
            member_name = m.group(1)
            if (
                member_name not in GENERIC_MEMBER_NAMES
                and member_name not in core_partial_types
            ):
                partial_members.add((core_name, member_name))

    return frozenset(types), frozenset(partial_members)


def parse_csharp_file(
    rel_path: str, text: str, core_partial_types: frozenset[str]
) -> CSharpFileInfo:
    """Parse namespace, imports, types, identifiers, and string literals from C# source."""
    code, strings = strip_csharp_comments_and_strings(text)
    ns_match = CS_NAMESPACE_RE.search(code)
    namespace = ns_match.group(1) if ns_match else ""
    usings = frozenset(CS_USING_NS_RE.findall(code))
    aliases = {alias: target for alias, target in CS_USING_ALIAS_RE.findall(code)}
    static_usings = frozenset(CS_USING_STATIC_RE.findall(code))
    top_types, partial_members = _extract_csharp_types_and_partial_members(
        code, core_partial_types
    )
    identifiers = frozenset(IDENT_RE.findall(code))
    qualified_pairs = frozenset(QUALIFIED_RE.findall(code))
    sql_ids: set[str] = set()
    for literal in strings:
        for schema, obj in SQL_QUALIFIED_RE.findall(literal):
            sql_ids.add(f"{schema}.{obj}")
    return CSharpFileInfo(
        path=rel_path,
        namespace=namespace,
        usings=usings,
        aliases=aliases,
        static_usings=static_usings,
        top_level_types=top_types,
        partial_core_members=partial_members,
        identifiers=identifiers,
        qualified_pairs=qualified_pairs,
        string_literals=frozenset(strings),
        sql_identifiers=frozenset(sql_ids),
    )


def strip_ts_comments_and_strings(text: str) -> tuple[str, list[str]]:
    """Strip TypeScript comments and extract string literals in one regex pass."""
    strings: list[str] = []

    def replace(match: re.Match[str]) -> str:
        tok = match.group(0)
        if tok.startswith("//"):
            return ""
        if tok.startswith("/*"):
            return " "
        if tok.startswith("`"):
            inner = tok[1:-1]
            # Extract static text outside ${...} plus any quoted strings inside expressions.
            for seg in re.split(r"\$\{[^}]*\}", inner):
                if seg:
                    strings.append(seg)
            for expr in re.findall(r"\$\{([^}]*)\}", inner):
                for lit in re.findall(
                    r'"((?:\\.|[^"\\])*)"|\'((?:\\.|[^\'\\])*)\'', expr
                ):
                    val = lit[0] or lit[1]
                    if val:
                        strings.append(val)
            return '""'
        val = tok[1:-1]
        strings.append(val)
        return tok if "\n" not in tok else '""'

    code = TS_LEX_RE.sub(replace, text)
    return code, strings


def parse_web_file(rel_path: str, text: str) -> WebFileInfo:
    """Parse imports and string literals from a web source file."""
    if not rel_path.endswith(".ts"):
        literals = frozenset(re.findall(r'["\']([^"\']+)["\']', text))
        return WebFileInfo(
            path=rel_path, imports=(), string_literals=literals, raw_text=text
        )
    code, strings = strip_ts_comments_and_strings(text)
    base_dir = Path(rel_path).parent
    resolved_imports: list[str] = []
    for match in TS_IMPORT_RE.finditer(code):
        spec = match.group(1) or match.group(2)
        if not spec or not spec.startswith("."):
            continue
        target = (base_dir / spec).as_posix()
        norm = Path("/root", target)
        parts: list[str] = []
        for part in norm.parts[2:]:
            if part == ".":
                continue
            if part == "..":
                if parts:
                    parts.pop()
            else:
                parts.append(part)
        rel_target = "/".join(parts)
        if rel_target.endswith(".js"):
            rel_target = rel_target[:-3] + ".ts"
        elif not rel_target.endswith(".ts"):
            rel_target = rel_target + ".ts"
        resolved_imports.append(rel_target)
    return WebFileInfo(
        path=rel_path,
        imports=tuple(resolved_imports),
        string_literals=frozenset(strings),
        raw_text=text,
    )


def strip_sql_comments(sql: str) -> str:
    """Remove SQL line and block comments while preserving quotes and dollar-quotes."""

    def replace(match: re.Match[str]) -> str:
        tok = match.group(0)
        if tok.startswith("--"):
            return ""
        if tok.startswith("/*"):
            return " "
        return tok

    return SQL_LEX_RE.sub(replace, sql)


def split_sql_statements(sql: str) -> list[str]:
    """Split comment-stripped SQL text into top-level semicolon-delimited statements."""
    statements: list[str] = []
    start = 0
    for match in SQL_SPLIT_RE.finditer(sql):
        if match.group(0) == ";":
            stmt = sql[start : match.start()].strip()
            if stmt:
                statements.append(stmt)
            start = match.end()
    tail = sql[start:].strip()
    if tail:
        statements.append(tail)
    return statements


def extract_migration_header_owners(sql: str) -> list[str]:
    """Return every `-- module: <owner>` declaration in the leading comment block."""
    owners: list[str] = []
    for idx, line in enumerate(sql.splitlines()):
        stripped = (line.lstrip("\ufeff") if idx == 0 else line).strip()
        if not stripped:
            continue
        if not stripped.startswith("--"):
            break
        match = MIGRATION_MODULE_HEADER_RE.match(stripped)
        if match:
            owners.append(match.group(1).lower())
    return owners


def _extract_create_table_columns(statement: str) -> list[str]:
    """Extract column names from the top-level parenthesized body of CREATE TABLE."""
    open_idx = statement.find("(")
    if open_idx == -1:
        return []
    depth = 0
    body_end = -1
    for idx in range(open_idx, len(statement)):
        ch = statement[idx]
        if ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
            if depth == 0:
                body_end = idx
                break
    if body_end == -1:
        return []
    body = statement[open_idx + 1 : body_end]
    # Split on top-level commas inside CREATE TABLE (...)
    items: list[str] = []
    cur: list[str] = []
    d = 0
    for ch in body:
        if ch == "(":
            d += 1
            cur.append(ch)
        elif ch == ")":
            d = max(0, d - 1)
            cur.append(ch)
        elif ch == "," and d == 0:
            items.append("".join(cur).strip())
            cur = []
        else:
            cur.append(ch)
    if cur:
        items.append("".join(cur).strip())
    columns: list[str] = []
    constraint_starts = (
        "constraint",
        "primary",
        "foreign",
        "unique",
        "check",
        "exclude",
        "like",
    )
    for item in items:
        if not item:
            continue
        first = item.split(None, 1)[0].strip('"').lower()
        if first in constraint_starts or not re.fullmatch(r"[a-z_][a-z0-9_]*", first):
            continue
        columns.append(first)
    return columns


def _extract_function_signature_key(statement: str, func_name: str) -> str:
    """Extract a normalized `schema.name(arg_count)` key to preserve overloaded functions."""
    idx = statement.lower().find(func_name.lower())
    if idx == -1:
        return func_name
    open_idx = statement.find("(", idx + len(func_name))
    if open_idx == -1:
        return func_name
    depth = 0
    close_idx = -1
    for i in range(open_idx, len(statement)):
        if statement[i] == "(":
            depth += 1
        elif statement[i] == ")":
            depth -= 1
            if depth == 0:
                close_idx = i
                break
    if close_idx == -1:
        return func_name
    raw_args = statement[open_idx + 1 : close_idx].strip()
    if not raw_args:
        return f"{func_name}()"
    # Count top-level argument commas
    d = 0
    arg_count = 1
    for ch in raw_args:
        if ch == "(":
            d += 1
        elif ch == ")":
            d = max(0, d - 1)
        elif ch == "," and d == 0:
            arg_count += 1
    return f"{func_name}/{arg_count}"


def _classify_path(
    rel_path: str,
    shared_dirs: tuple[str, ...],
    mod_dirs: dict[str, tuple[str, ...]],
    mod_files: dict[str, frozenset[str]],
    host_files: frozenset[str] = frozenset(),
) -> str:
    """Classify a repo-relative source file path into shared, host, a module, or core."""
    for d in shared_dirs:
        if rel_path == d or rel_path.startswith(d + "/"):
            return "shared"
    if rel_path in host_files:
        return "host"
    for mod, files in mod_files.items():
        if rel_path in files:
            return mod
    for mod, dirs in mod_dirs.items():
        for d in dirs:
            if rel_path == d or rel_path.startswith(d + "/"):
                return mod
    return "core"


def _namespace_can_see_type(
    info: CSharpFileInfo, type_name: str, declaring_ns: str
) -> bool:
    """Return True if `info` can resolve top-level `type_name` from `declaring_ns`."""
    if type_name not in info.identifiers:
        return False
    if info.namespace == declaring_ns:
        return True
    if declaring_ns in info.usings:
        return True
    if declaring_ns and info.namespace.startswith(declaring_ns + "."):
        return True
    if f"{declaring_ns}.{type_name}" in info.static_usings:
        return True
    if declaring_ns:
        last_seg = declaring_ns.rsplit(".", 1)[-1]
        if (last_seg, type_name) in info.qualified_pairs:
            return True
    for alias, target in info.aliases.items():
        if target == declaring_ns and (alias, type_name) in info.qualified_pairs:
            return True
        if target == f"{declaring_ns}.{type_name}" and alias in info.identifiers:
            return True
    return False


def _product_column_owner(
    col_name: str, module_names: tuple[str, ...], allowlist: frozenset[str]
) -> str | None:
    """Return the module if a column name on a shared table encodes a module product."""
    if col_name in allowlist:
        return None
    tokens = col_name.lower().split("_")
    token_set = set(tokens)
    mapping = {
        "lng": {"lng"},
        "crude": {"crude", "parcel"},
        "gas": {"gas", "swing"},
        "power": {"ppa", "rec", "iso", "tou"},
    }
    for mod in module_names:
        markers = mapping.get(mod, {mod})
        if token_set & markers:
            return mod
    if "operating" in token_set and "side" in token_set and "power" in module_names:
        return "power"
    if "heat" in token_set and "rate" in token_set and "power" in module_names:
        return "power"
    return None


def validate_ownership_map(root: Path, ownership: dict[str, Any]) -> list[str]:
    """Validate structure, path existence, uniqueness, and completeness of the map."""
    errors: list[str] = []
    if ownership.get("schemaVersion") != 1:
        errors.append("schemaVersion must be 1")
    modules = ownership.get("modules")
    if not isinstance(modules, dict) or not modules:
        return [*errors, "modules must be a non-empty object"]

    core_codes = set(ownership.get("coreCommodityReferenceCodes", []))
    seen_backend_files: dict[str, str] = {}
    seen_backend_dirs: dict[str, str] = {}
    seen_web_files: dict[str, str] = {}
    seen_web_dirs: dict[str, str] = {}
    seen_migrations: dict[str, str] = {}
    seen_codes: dict[str, str] = {}
    seen_families: dict[str, str] = {}
    seen_routes: dict[str, str] = {}
    seen_dom_markers: dict[str, str] = {}

    for mod, cfg in modules.items():
        if not re.fullmatch(r"[a-z][a-z0-9_]*", mod) or mod in ("core", "shared"):
            errors.append(f"Invalid module code: {mod}")
            continue
        for family in cfg.get("productFamilies", []):
            if family in seen_families:
                errors.append(
                    f"Product family {family!r} claimed by both {seen_families[family]} and {mod}"
                )
            seen_families[family] = mod
        for code in cfg.get("productCodes", []):
            if code in core_codes:
                errors.append(
                    f"Product code {code!r} in module {mod} overlaps coreCommodityReferenceCodes"
                )
            if code in seen_codes:
                errors.append(
                    f"Product code {code!r} claimed by both {seen_codes[code]} and {mod}"
                )
            seen_codes[code] = mod
        for route in cfg.get("routePrefixes", []):
            if route in seen_routes:
                errors.append(
                    f"Route prefix {route!r} claimed by both {seen_routes[route]} and {mod}"
                )
            seen_routes[route] = mod
        for marker in cfg.get("webDomMarkers", []):
            if marker in seen_dom_markers:
                errors.append(
                    f"Web DOM marker {marker!r} claimed by both {seen_dom_markers[marker]} and {mod}"
                )
            seen_dom_markers[marker] = mod
        for rel in cfg.get("backendDirectories", []):
            if rel in seen_backend_dirs:
                errors.append(
                    f"Backend directory {rel} claimed by both {seen_backend_dirs[rel]} and {mod}"
                )
            seen_backend_dirs[rel] = mod
            if not (root / rel).is_dir():
                errors.append(f"Missing backend directory for {mod}: {rel}")
        for rel in cfg.get("backendFiles", []):
            if rel in seen_backend_files:
                errors.append(
                    f"Backend file {rel} claimed by both {seen_backend_files[rel]} and {mod}"
                )
            seen_backend_files[rel] = mod
            if not (root / rel).is_file():
                errors.append(f"Missing backend file for {mod}: {rel}")
        for rel in cfg.get("webDirectories", []):
            if rel in seen_web_dirs:
                errors.append(
                    f"Web directory {rel} claimed by both {seen_web_dirs[rel]} and {mod}"
                )
            seen_web_dirs[rel] = mod
            if not (root / rel).is_dir():
                errors.append(f"Missing web directory for {mod}: {rel}")
        for rel in cfg.get("webFiles", []):
            if rel in seen_web_files:
                errors.append(
                    f"Web file {rel} claimed by both {seen_web_files[rel]} and {mod}"
                )
            seen_web_files[rel] = mod
            if not (root / rel).is_file():
                errors.append(f"Missing web file for {mod}: {rel}")
        for mig in cfg.get("migrations", []):
            if mig in seen_migrations:
                errors.append(
                    f"Migration {mig} claimed by both {seen_migrations[mig]} and {mod}"
                )
            seen_migrations[mig] = mod
            if not (root / "db" / "migrations" / mig).is_file():
                errors.append(f"Missing migration for {mod}: {mig}")
        for field in ("checkScripts", "browserScenarios", "documents"):
            for rel in cfg.get(field, []):
                if not (root / rel).exists():
                    errors.append(f"Missing {field} entry for {mod}: {rel}")

    shared_dirs = tuple(
        ownership.get("sharedLayerDirectories", ["src/OpenEtrm.Shared"])
    )
    seen_host_backend: set[str] = set()
    for rel in ownership.get("hostBackendFiles", []):
        if rel in seen_host_backend:
            errors.append(f"Duplicate hostBackendFiles entry: {rel}")
        seen_host_backend.add(rel)
        if not (root / rel).is_file():
            errors.append(f"Missing hostBackendFiles entry: {rel}")
        if any(rel == d or rel.startswith(d + "/") for d in shared_dirs):
            errors.append(
                f"Host backend file {rel} may not live in sharedLayerDirectories"
            )
        if rel in seen_backend_files:
            errors.append(
                f"Host backend file {rel} overlaps module {seen_backend_files[rel]} backendFiles"
            )
        for d, mod in seen_backend_dirs.items():
            if rel == d or rel.startswith(d + "/"):
                errors.append(
                    f"Host backend file {rel} overlaps module {mod} backendDirectories ({d})"
                )

    seen_host_web: set[str] = set()
    for rel in ownership.get("hostWebFiles", []):
        if rel in seen_host_web:
            errors.append(f"Duplicate hostWebFiles entry: {rel}")
        seen_host_web.add(rel)
        if not (root / rel).is_file():
            errors.append(f"Missing hostWebFiles entry: {rel}")
        if rel in seen_web_files:
            errors.append(
                f"Host web file {rel} overlaps module {seen_web_files[rel]} webFiles"
            )
        for d, mod in seen_web_dirs.items():
            if rel == d or rel.startswith(d + "/"):
                errors.append(
                    f"Host web file {rel} overlaps module {mod} webDirectories ({d})"
                )

    return errors


def analyze_repository(root: Path, ownership: dict[str, Any]) -> BoundaryReport:
    """Analyze backend, web, and SQL migrations against the ownership map."""
    modules: dict[str, Any] = ownership["modules"]
    module_names = tuple(modules.keys())
    shared_dirs = tuple(
        ownership.get("sharedLayerDirectories", ["src/OpenEtrm.Shared"])
    )
    host_backend_files = frozenset(ownership.get("hostBackendFiles", []))
    host_web_files = frozenset(ownership.get("hostWebFiles", []))
    core_partial_types = frozenset(ownership.get("corePartialTypes", []))
    schema_mirrors: dict[str, str] = ownership.get("sqlSchemaMirrors", {})
    migration_cutoff = int(ownership.get("migrationCutoff", 0))
    core_col_allowlist = frozenset(ownership.get("coreTableColumnAllowlist", []))

    mod_backend_dirs = {
        m: tuple(cfg.get("backendDirectories", [])) for m, cfg in modules.items()
    }
    mod_backend_files = {
        m: frozenset(cfg.get("backendFiles", [])) for m, cfg in modules.items()
    }
    mod_web_dirs = {
        m: tuple(cfg.get("webDirectories", [])) for m, cfg in modules.items()
    }
    mod_web_files = {
        m: frozenset(cfg.get("webFiles", [])) for m, cfg in modules.items()
    }
    mod_product_codes = {
        m: frozenset(cfg.get("productCodes", [])) for m, cfg in modules.items()
    }
    mig_owner_map: dict[str, str] = {}
    for m, cfg in modules.items():
        for mig_name in cfg.get("migrations", []):
            mig_owner_map[mig_name] = m

    # Explicit SQL object ownership overrides: object_name -> owner
    sql_object_overrides: dict[str, str] = {}
    for obj_name in ownership.get("coreSqlObjectOverrides", {}):
        sql_object_overrides[obj_name.lower()] = "core"
    for m, cfg in modules.items():
        for obj_name in cfg.get("sqlObjectOverrides", {}):
            sql_object_overrides[obj_name.lower()] = m

    # 1. Analyze SQL migrations first so backend checks also know module SQL tables/functions.
    (
        migration_header_errors,
        migration_direction_errors,
        shared_sql_table_exceptions,
        shared_sql_function_exceptions,
        table_owners,
        function_owners,
        policy_owners,
    ) = _analyze_sql(
        root=root,
        module_names=module_names,
        migration_cutoff=migration_cutoff,
        mig_owner_map=mig_owner_map,
        sql_object_overrides=sql_object_overrides,
        schema_mirrors=schema_mirrors,
        mod_product_codes=mod_product_codes,
        core_col_allowlist=core_col_allowlist,
    )

    mod_sql_objects: dict[str, frozenset[str]] = {
        m: frozenset(
            {obj for obj, owner in table_owners.items() if owner == m}
            | {obj for obj, owner in function_owners.items() if owner == m}
        )
        for m in module_names
    }

    # 2. Analyze backend C# files.
    cs_files: dict[str, CSharpFileInfo] = {}
    cs_owners: dict[str, str] = {}
    src_root = root / "src"
    if src_root.is_dir():
        for path in sorted(src_root.rglob("*.cs")):
            rel = path.relative_to(root).as_posix()
            if "/obj/" in rel or "/bin/" in rel:
                continue
            owner = _classify_path(
                rel,
                shared_dirs,
                mod_backend_dirs,
                mod_backend_files,
                host_backend_files,
            )
            cs_owners[rel] = owner
            cs_files[rel] = parse_csharp_file(
                rel, path.read_text(encoding="utf-8"), core_partial_types
            )

    mod_route_prefixes = {
        m: tuple(cfg.get("routePrefixes", [])) for m, cfg in modules.items()
    }
    mod_web_dom_markers = {
        m: tuple(cfg.get("webDomMarkers", [])) for m, cfg in modules.items()
    }

    # Index module top-level types and partial core members
    mod_types: dict[str, dict[str, set[str]]] = {
        m: defaultdict(set) for m in module_names
    }
    mod_partial_members: dict[str, set[tuple[str, str]]] = {
        m: set() for m in module_names
    }
    for rel, info in cs_files.items():
        owner = cs_owners[rel]
        if owner in modules:
            for t in info.top_level_types:
                mod_types[owner][t].add(info.namespace)
            mod_partial_members[owner].update(info.partial_core_members)

    shared_layer_violations: list[str] = []
    shared_backend_mentions: dict[str, dict[str, list[str]]] = {
        m: {} for m in module_names
    }
    cross_module_backend: dict[str, dict[str, dict[str, list[str]]]] = {}

    for rel, info in cs_files.items():
        owner = cs_owners[rel]
        if owner == "shared":
            referenced_namespaces = (
                info.usings | info.static_usings | set(info.aliases.values())
            )
            bad_usings = sorted(
                u
                for u in referenced_namespaces
                if any(
                    u == p or u.startswith(p + ".")
                    for p in CS_SHARED_FORBIDDEN_NS_PREFIXES
                )
            )
            if bad_usings:
                shared_layer_violations.append(
                    f"{rel}: OpenEtrm.Shared may not reference application namespaces {bad_usings}"
                )
            for mod in module_names:
                reasons = _find_csharp_module_mentions(
                    info,
                    mod,
                    mod_types[mod],
                    mod_partial_members[mod],
                    mod_product_codes[mod],
                    mod_route_prefixes[mod],
                    mod_sql_objects[mod],
                )
                if reasons:
                    shared_layer_violations.append(
                        f"{rel}: OpenEtrm.Shared references module {mod} ({', '.join(reasons[:5])})"
                    )
            continue

        if owner == "host":
            continue

        if owner == "core":
            for mod in module_names:
                reasons = _find_csharp_module_mentions(
                    info,
                    mod,
                    mod_types[mod],
                    mod_partial_members[mod],
                    mod_product_codes[mod],
                    mod_route_prefixes[mod],
                    mod_sql_objects[mod],
                )
                if reasons:
                    shared_backend_mentions[mod][rel] = reasons
            continue

        # owner is a module: check cross-module references to other modules
        for target in module_names:
            if target == owner:
                continue
            reasons = _find_csharp_module_mentions(
                info,
                target,
                mod_types[target],
                mod_partial_members[target],
                mod_product_codes[target],
                mod_route_prefixes[target],
                mod_sql_objects[target],
            )
            if reasons:
                cross_module_backend.setdefault(owner, {}).setdefault(rel, {})[
                    target
                ] = reasons

    # 3. Analyze web client files.
    web_files: dict[str, WebFileInfo] = {}
    web_owners: dict[str, str] = {}
    web_root = root / "web" / "src"
    if web_root.is_dir():
        for path in sorted(web_root.rglob("*.ts")):
            rel = path.relative_to(root).as_posix()
            if "/vendor/" in rel:
                continue
            web_owners[rel] = _classify_path(
                rel, (), mod_web_dirs, mod_web_files, host_web_files
            )
            web_files[rel] = parse_web_file(rel, path.read_text(encoding="utf-8"))
        for static_rel in WEB_STATIC_FILES:
            static_path = root / static_rel
            if static_path.is_file():
                web_owners[static_rel] = "core"
                web_files[static_rel] = parse_web_file(
                    static_rel, static_path.read_text(encoding="utf-8")
                )

    shared_web_mentions: dict[str, dict[str, list[str]]] = {m: {} for m in module_names}
    cross_module_web: dict[str, dict[str, dict[str, list[str]]]] = {}

    for rel, info in web_files.items():
        owner = web_owners[rel]
        if owner == "host":
            continue
        if owner == "core":
            for mod in module_names:
                reasons = _find_web_module_mentions(
                    info,
                    mod,
                    web_owners,
                    mod_product_codes[mod],
                    mod_route_prefixes[mod],
                    mod_web_dom_markers[mod],
                )
                if reasons:
                    shared_web_mentions[mod][rel] = reasons
        else:
            for target in module_names:
                if target == owner:
                    continue
                reasons = _find_web_module_mentions(
                    info,
                    target,
                    web_owners,
                    mod_product_codes[target],
                    mod_route_prefixes[target],
                    mod_web_dom_markers[target],
                )
                if reasons:
                    cross_module_web.setdefault(owner, {}).setdefault(rel, {})[
                        target
                    ] = reasons

    sql_tables_by_owner: dict[str, list[str]] = defaultdict(list)
    for tbl, o in sorted(table_owners.items()):
        sql_tables_by_owner[o].append(tbl)
    sql_functions_by_owner: dict[str, list[str]] = defaultdict(list)
    for fn, o in sorted(function_owners.items()):
        sql_functions_by_owner[o].append(fn)
    sql_policies_by_owner: dict[str, list[str]] = defaultdict(list)
    for (tbl, pol), o in sorted(policy_owners.items()):
        sql_policies_by_owner[o].append(f"{tbl}:{pol}")

    return BoundaryReport(
        shared_layer_violations=shared_layer_violations,
        shared_backend_mentions=shared_backend_mentions,
        shared_web_mentions=shared_web_mentions,
        cross_module_backend=cross_module_backend,
        cross_module_web=cross_module_web,
        migration_header_errors=migration_header_errors,
        migration_direction_errors=migration_direction_errors,
        shared_sql_table_exceptions=shared_sql_table_exceptions,
        shared_sql_function_exceptions=shared_sql_function_exceptions,
        sql_tables_by_owner=dict(sql_tables_by_owner),
        sql_functions_by_owner=dict(sql_functions_by_owner),
        sql_policies_by_owner=dict(sql_policies_by_owner),
    )


def _member_names_module(member_name: str, target_mod: str) -> bool:
    """Return True if a partial-core member identifier explicitly names `target_mod`."""
    lower = member_name.lower()
    markers = {
        "lng": ("lng",),
        "crude": ("crude", "parcel"),
        "gas": ("gas", "swing", "parkloan", "parkcustody"),
        "power": ("power", "ppa", "recforward", "heatrate", "iso"),
    }.get(target_mod, (target_mod,))
    return any(marker in lower for marker in markers)


def _find_csharp_module_mentions(
    info: CSharpFileInfo,
    target_mod: str,
    target_types: dict[str, set[str]],
    target_partial_members: set[tuple[str, str]],
    target_codes: frozenset[str],
    target_route_prefixes: tuple[str, ...],
    target_sql_objects: frozenset[str],
) -> list[str]:
    """Return sorted human-readable reasons `info` references a target module."""
    reasons: list[str] = []
    matched_types: list[str] = []
    for type_name, namespaces in target_types.items():
        if type_name not in info.identifiers:
            continue
        if any(_namespace_can_see_type(info, type_name, ns) for ns in namespaces):
            matched_types.append(type_name)
    for t in sorted(matched_types):
        reasons.append(f"type:{t}")

    matched_partials: set[str] = set()
    for core_type, member in target_partial_members:
        if (core_type, member) in info.qualified_pairs:
            matched_partials.add(f"{core_type}.{member}")
        elif member in info.identifiers and _member_names_module(member, target_mod):
            matched_partials.add(member)
    for member in sorted(matched_partials):
        reasons.append(f"partial:{member}")

    for code in sorted(info.string_literals & target_codes):
        reasons.append(f"code:{code}")

    if target_route_prefixes:
        hit_routes: set[str] = set()
        for lit in info.string_literals:
            for prefix in target_route_prefixes:
                if lit == prefix or lit.startswith(prefix) or f"/{prefix}" in lit:
                    hit_routes.add(prefix)
        for prefix in sorted(hit_routes):
            reasons.append(f"route:{prefix}")

    for sql_obj in sorted(info.sql_identifiers & target_sql_objects):
        reasons.append(f"sql:{sql_obj}")

    return reasons


def _find_web_module_mentions(
    info: WebFileInfo,
    target_mod: str,
    web_owners: dict[str, str],
    target_codes: frozenset[str],
    target_route_prefixes: tuple[str, ...],
    target_dom_markers: tuple[str, ...],
) -> list[str]:
    """Return sorted human-readable reasons a web file references a target module."""
    reasons: list[str] = []
    for imp in info.imports:
        if web_owners.get(imp) == target_mod:
            reasons.append(f"import:{imp}")
    for code in sorted(info.string_literals & target_codes):
        reasons.append(f"code:{code}")
    if target_route_prefixes:
        hit_routes: set[str] = set()
        for lit in info.string_literals:
            for prefix in target_route_prefixes:
                if lit == prefix or lit.startswith(prefix):
                    hit_routes.add(prefix)
        for prefix in sorted(hit_routes):
            reasons.append(f"route:{prefix}")
    if not info.path.endswith(".ts") and target_dom_markers:
        for marker in sorted(m for m in target_dom_markers if m in info.raw_text):
            reasons.append(f"dom:{marker}")
    return reasons


def _analyze_sql(
    *,
    root: Path,
    module_names: tuple[str, ...],
    migration_cutoff: int,
    mig_owner_map: dict[str, str],
    sql_object_overrides: dict[str, str],
    schema_mirrors: dict[str, str],
    mod_product_codes: dict[str, frozenset[str]],
    core_col_allowlist: frozenset[str],
) -> tuple[
    list[str],
    list[str],
    list[dict[str, str]],
    dict[str, dict[str, list[str]]],
    dict[str, str],
    dict[str, str],
    dict[tuple[str, str], str],
]:
    """Analyze SQL migration headers, ownership, direction rules, and shared SQL exceptions."""
    mig_dir = root / "db" / "migrations"
    migrations = sorted(mig_dir.glob("*.sql")) if mig_dir.is_dir() else []

    header_errors: list[str] = []
    direction_errors: list[str] = []

    table_owners: dict[str, str] = {}
    table_columns: dict[str, set[str]] = defaultdict(set)
    table_fks: dict[str, set[str]] = defaultdict(set)
    # function_sig -> (func_name, owner, latest_statement)
    live_functions: dict[str, tuple[str, str, str]] = {}
    fn_owners_by_name: dict[str, str] = {}
    policy_owners: dict[tuple[str, str], str] = {}

    valid_owners = {"core", *module_names}
    mirror_pairs = list(schema_mirrors.items())

    def resolve_table_owner(tbl: str) -> str | None:
        if tbl in sql_object_overrides:
            return sql_object_overrides[tbl]
        if tbl in table_owners:
            return table_owners[tbl]
        schema, _, name = tbl.partition(".")
        if schema in schema_mirrors:
            mirrored = f"{schema_mirrors[schema]}.{name}"
            if mirrored in sql_object_overrides:
                return sql_object_overrides[mirrored]
            if mirrored in table_owners:
                return table_owners[mirrored]
        return None

    for mig_path in migrations:
        name = mig_path.name
        m = MIGRATION_NAME_RE.match(name)
        if not m:
            continue
        number = int(m.group(1))
        raw = mig_path.read_text(encoding="utf-8-sig")
        header_owners = extract_migration_header_owners(raw)
        is_new = number > migration_cutoff

        if is_new:
            if not header_owners:
                header_errors.append(
                    f"db/migrations/{name}: new migration (> {migration_cutoff:04d}) "
                    f"must declare `-- module: <{'|'.join(sorted(valid_owners))}>` in its header"
                )
                mig_owner = "core"
            elif len(header_owners) > 1:
                header_errors.append(
                    f"db/migrations/{name}: multiple `-- module:` headers declared ({header_owners})"
                )
                mig_owner = (
                    header_owners[0] if header_owners[0] in valid_owners else "core"
                )
            elif header_owners[0] not in valid_owners:
                header_errors.append(
                    f"db/migrations/{name}: unknown module header `{header_owners[0]}`; "
                    f"expected one of {sorted(valid_owners)}"
                )
                mig_owner = "core"
            else:
                mig_owner = header_owners[0]
                if name in mig_owner_map and mig_owner_map[name] != mig_owner:
                    header_errors.append(
                        f"db/migrations/{name}: header `{mig_owner}` disagrees with "
                        f"ownership map `{mig_owner_map[name]}`"
                    )
        else:
            mig_owner = mig_owner_map.get(name, "core")
            if len(header_owners) > 1:
                header_errors.append(
                    f"db/migrations/{name}: multiple `-- module:` headers declared ({header_owners})"
                )
            elif len(header_owners) == 1 and header_owners[0] != mig_owner:
                header_errors.append(
                    f"db/migrations/{name}: header `{header_owners[0]}` disagrees with "
                    f"ownership map `{mig_owner}`"
                )

        cleaned = strip_sql_comments(raw)
        statements = split_sql_statements(cleaned)

        for stmt in statements:
            # CREATE TABLE
            ct = SQL_CREATE_TABLE_RE.match(stmt)
            if ct:
                if ct.group(1):
                    if is_new:
                        _check_new_statement_body_refs(
                            name,
                            mig_owner,
                            stmt,
                            resolve_table_owner,
                            fn_owners_by_name,
                            mod_product_codes,
                            direction_errors,
                        )
                    continue  # TEMP / TEMPORARY table
                tbl = ct.group(2).lower()
                existing = resolve_table_owner(tbl)
                obj_owner = sql_object_overrides.get(tbl, existing or mig_owner)
                if is_new and existing is not None and existing != mig_owner:
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): creates/recreates "
                        f"table `{tbl}` owned by `{existing}`"
                    )
                table_owners[tbl] = obj_owner
                for col in _extract_create_table_columns(stmt):
                    table_columns[tbl].add(col)
                for ref in SQL_REFERENCES_RE.finditer(stmt):
                    target = ref.group(1).lower()
                    table_fks[tbl].add(target)
                if is_new:
                    _check_new_statement_body_refs(
                        name,
                        mig_owner,
                        stmt,
                        resolve_table_owner,
                        fn_owners_by_name,
                        mod_product_codes,
                        direction_errors,
                        ignore_objs=frozenset({tbl}),
                    )
                continue

            # DROP TABLE
            dt = SQL_DROP_TABLE_RE.match(stmt)
            if dt:
                tbl = dt.group(1).lower()
                existing = resolve_table_owner(tbl)
                if is_new and existing is not None and existing != mig_owner:
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): drops table `{tbl}` owned by `{existing}`"
                    )
                table_owners.pop(tbl, None)
                table_columns.pop(tbl, None)
                table_fks.pop(tbl, None)
                continue

            # ALTER TABLE
            at = SQL_ALTER_TABLE_RE.match(stmt)
            if at:
                tbl = at.group(1).lower()
                existing = resolve_table_owner(tbl)
                if is_new and existing is not None and existing != mig_owner:
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): alters table `{tbl}` owned by `{existing}`"
                    )
                for col_m in SQL_ALTER_ADD_COLUMN_RE.finditer(stmt):
                    table_columns[tbl].add(col_m.group(1).lower())
                for drop_m in SQL_ALTER_DROP_COLUMN_RE.finditer(stmt):
                    table_columns[tbl].discard(drop_m.group(1).lower())
                for ref in SQL_REFERENCES_RE.finditer(stmt):
                    target = ref.group(1).lower()
                    table_fks[tbl].add(target)
                if is_new:
                    _check_new_statement_body_refs(
                        name,
                        mig_owner,
                        stmt,
                        resolve_table_owner,
                        fn_owners_by_name,
                        mod_product_codes,
                        direction_errors,
                        ignore_objs=frozenset({tbl}),
                    )
                ss = SQL_ALTER_SET_SCHEMA_RE.search(stmt)
                if ss and tbl in table_owners:
                    new_tbl = f"{ss.group(1).lower()}.{tbl.split('.', 1)[1]}"
                    table_owners[new_tbl] = table_owners.pop(tbl)
                    table_columns[new_tbl] = table_columns.pop(tbl, set())
                    table_fks[new_tbl] = table_fks.pop(tbl, set())
                continue

            # CREATE [OR REPLACE] FUNCTION
            cf = SQL_CREATE_FUNCTION_RE.match(stmt)
            if cf:
                fn = cf.group(1).lower()
                if fn.startswith("pg_temp."):
                    if is_new:
                        _check_new_statement_body_refs(
                            name,
                            mig_owner,
                            stmt,
                            resolve_table_owner,
                            fn_owners_by_name,
                            mod_product_codes,
                            direction_errors,
                        )
                    continue
                sig = _extract_function_signature_key(stmt, fn)
                existing_owner = sql_object_overrides.get(
                    fn,
                    live_functions[sig][1]
                    if sig in live_functions
                    else fn_owners_by_name.get(fn),
                )
                if (
                    is_new
                    and existing_owner is not None
                    and existing_owner != mig_owner
                ):
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): replaces function `{fn}` owned by `{existing_owner}`"
                    )
                fn_owner = sql_object_overrides.get(fn, existing_owner or mig_owner)
                live_functions[sig] = (fn, fn_owner, stmt)
                fn_owners_by_name[fn] = fn_owner
                if is_new:
                    _check_new_statement_body_refs(
                        name,
                        mig_owner,
                        stmt,
                        resolve_table_owner,
                        fn_owners_by_name,
                        mod_product_codes,
                        direction_errors,
                    )
                continue

            # DROP FUNCTION
            df = SQL_DROP_FUNCTION_RE.match(stmt)
            if df:
                fn = df.group(1).lower()
                if fn.startswith("pg_temp."):
                    continue
                if df.group(2):
                    sigs = [_extract_function_signature_key(stmt, fn)]
                else:
                    sigs = [
                        k
                        for k, (entry_fn, _, _) in live_functions.items()
                        if entry_fn == fn
                    ]
                for sig in sigs:
                    existing_entry = live_functions.get(sig)
                    if is_new and existing_entry and existing_entry[1] != mig_owner:
                        direction_errors.append(
                            f"db/migrations/{name} ({mig_owner}): drops function `{fn}` owned by `{existing_entry[1]}`"
                        )
                    live_functions.pop(sig, None)
                continue

            # CREATE POLICY
            cp = SQL_CREATE_POLICY_RE.match(stmt)
            if cp:
                pol = cp.group(1).lower()
                tbl = cp.group(2).lower()
                tbl_owner = resolve_table_owner(tbl)
                if is_new and tbl_owner is not None and tbl_owner != mig_owner:
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): creates policy `{pol}` on table `{tbl}` owned by `{tbl_owner}`"
                    )
                policy_owners[(tbl, pol)] = sql_object_overrides.get(
                    f"{tbl}:{pol}", tbl_owner or mig_owner
                )
                if is_new:
                    _check_new_statement_body_refs(
                        name,
                        mig_owner,
                        stmt,
                        resolve_table_owner,
                        fn_owners_by_name,
                        mod_product_codes,
                        direction_errors,
                        ignore_objs=frozenset({tbl}),
                    )
                continue

            # DROP POLICY
            dp = SQL_DROP_POLICY_RE.match(stmt)
            if dp:
                pol = dp.group(1).lower()
                tbl = dp.group(2).lower()
                tbl_owner = resolve_table_owner(tbl)
                if is_new and tbl_owner is not None and tbl_owner != mig_owner:
                    direction_errors.append(
                        f"db/migrations/{name} ({mig_owner}): drops policy `{pol}` on table `{tbl}` owned by `{tbl_owner}`"
                    )
                policy_owners.pop((tbl, pol), None)
                continue

            # Any other statement in a new migration (e.g. DO block, INSERT/UPDATE, CREATE VIEW)
            if is_new:
                _check_new_statement_body_refs(
                    name,
                    mig_owner,
                    stmt,
                    resolve_table_owner,
                    fn_owners_by_name,
                    mod_product_codes,
                    direction_errors,
                )

    # Mirror trading_ledger.* owners from trading.* so backend SQL checks see both.
    for mirror_schema, source_schema in mirror_pairs:
        for tbl, owner in list(table_owners.items()):
            s, _, n = tbl.partition(".")
            if s == source_schema:
                mirrored = f"{mirror_schema}.{n}"
                table_owners.setdefault(mirrored, owner)

    # Build canonical function owner map (distinct schema.name -> owner)
    function_owners: dict[str, str] = {}
    for fn, owner, _ in live_functions.values():
        if fn in sql_object_overrides:
            function_owners[fn] = sql_object_overrides[fn]
        else:
            function_owners.setdefault(fn, owner)

    # Whole-schema check 1: shared (core) table product columns & core->module FKs
    shared_table_exceptions: list[dict[str, str]] = []
    seen_exc: set[tuple[str, str, str, str]] = set()
    for tbl, owner in sorted(table_owners.items()):
        if owner != "core":
            continue
        for target in sorted(table_fks.get(tbl, set())):
            target_owner = resolve_table_owner(target)
            if target_owner and target_owner != "core":
                key = ("fk", tbl, target, target_owner)
                if key not in seen_exc:
                    seen_exc.add(key)
                    shared_table_exceptions.append(
                        {
                            "kind": "fk",
                            "table": tbl,
                            "detail": target,
                            "module": target_owner,
                        }
                    )
        for col in sorted(table_columns.get(tbl, set())):
            col_mod = _product_column_owner(col, module_names, core_col_allowlist)
            if col_mod is not None:
                key = ("column", tbl, col, col_mod)
                if key not in seen_exc:
                    seen_exc.add(key)
                    shared_table_exceptions.append(
                        {
                            "kind": "column",
                            "table": tbl,
                            "detail": col,
                            "module": col_mod,
                        }
                    )

    # Whole-schema check 2: shared (core) SQL functions referencing module tables/functions/codes
    mod_tables_by_mod: dict[str, set[str]] = {m: set() for m in module_names}
    for tbl, o in table_owners.items():
        if o in mod_tables_by_mod:
            mod_tables_by_mod[o].add(tbl)
    mod_funcs_by_mod: dict[str, set[str]] = {m: set() for m in module_names}
    for fn, o in function_owners.items():
        if o in mod_funcs_by_mod:
            mod_funcs_by_mod[o].add(fn)

    shared_func_exceptions: dict[str, dict[str, list[str]]] = {}
    for _, (fn, owner, body) in sorted(live_functions.items()):
        resolved_owner = sql_object_overrides.get(fn, owner)
        if resolved_owner != "core":
            continue
        refs = {f"{s}.{o}" for s, o in SQL_QUALIFIED_RE.findall(body.lower())}
        refs.discard(fn)
        literals = {
            m.group(1).replace("''", "'") for m in SQL_SINGLE_QUOTED_RE.finditer(body)
        }
        for mod in module_names:
            reasons: list[str] = []
            for t in sorted(refs & mod_tables_by_mod[mod]):
                reasons.append(f"table:{t}")
            for f in sorted(refs & mod_funcs_by_mod[mod]):
                reasons.append(f"function:{f}")
            for c in sorted(literals & mod_product_codes[mod]):
                reasons.append(f"code:{c}")
            if reasons:
                existing = shared_func_exceptions.setdefault(fn, {}).setdefault(mod, [])
                existing.extend(r for r in reasons if r not in existing)
                existing.sort()

    return (
        header_errors,
        direction_errors,
        shared_table_exceptions,
        shared_func_exceptions,
        table_owners,
        function_owners,
        policy_owners,
    )


def _check_new_migration_ref(
    mig_name: str,
    mig_owner: str,
    target_obj: str,
    target_owner: str | None,
    errors: list[str],
) -> None:
    """Enforce reference direction on a new migration's FK target."""
    if target_owner is None:
        return
    if mig_owner == "core" and target_owner != "core":
        errors.append(
            f"db/migrations/{mig_name} (core): references module `{target_owner}` object `{target_obj}`"
        )
    elif mig_owner != "core" and target_owner not in ("core", mig_owner):
        errors.append(
            f"db/migrations/{mig_name} ({mig_owner}): references other module `{target_owner}` object `{target_obj}`"
        )


def _check_new_statement_body_refs(
    mig_name: str,
    mig_owner: str,
    stmt: str,
    resolve_table_owner: Callable[[str], str | None],
    func_owners: dict[str, str],
    mod_product_codes: dict[str, frozenset[str]],
    errors: list[str],
    *,
    ignore_objs: frozenset[str] = frozenset(),
) -> None:
    """Enforce reference direction inside a new migration's statement or function body."""
    refs = {f"{s}.{o}" for s, o in SQL_QUALIFIED_RE.findall(stmt.lower())} - ignore_objs
    for obj in sorted(refs):
        target_owner = resolve_table_owner(obj) or func_owners.get(obj)
        _check_new_migration_ref(mig_name, mig_owner, obj, target_owner, errors)
    literals = {
        m.group(1).replace("''", "'") for m in SQL_SINGLE_QUOTED_RE.finditer(stmt)
    }
    for mod, codes in mod_product_codes.items():
        if mod == mig_owner:
            continue
        hit_codes = sorted(literals & codes)
        if hit_codes:
            errors.append(
                f"db/migrations/{mig_name} ({mig_owner}): references module `{mod}` "
                f"product code(s) {hit_codes}"
            )


def check_violations(report: BoundaryReport, ownership: dict[str, Any]) -> list[str]:
    """Compare measured report against Stage 0 baselines and return all violations."""
    violations: list[str] = []
    violations.extend(report.shared_layer_violations)
    violations.extend(report.migration_header_errors)
    violations.extend(report.migration_direction_errors)

    baselines: dict[str, Any] = ownership.get("baselines", {})
    modules = ownership["modules"]

    # 1. Shared backend mentions: actual <= baseline per module
    base_backend: dict[str, list[str]] = baselines.get("sharedBackendMentions", {})
    for mod in modules:
        allowed = set(base_backend.get(mod, []))
        actual = report.shared_backend_mentions.get(mod, {})
        for path in sorted(set(actual) - allowed):
            reasons = ", ".join(actual[path][:6])
            violations.append(
                f"New shared backend mention of `{mod}` in {path} ({reasons})"
            )
        if len(actual) > len(allowed):
            violations.append(
                f"Shared backend mention count for `{mod}` rose: {len(actual)} > {len(allowed)}"
            )

    # 2. Shared web mentions: actual <= baseline per module
    base_web: dict[str, list[str]] = baselines.get("sharedWebMentions", {})
    for mod in modules:
        allowed = set(base_web.get(mod, []))
        actual = report.shared_web_mentions.get(mod, {})
        for path in sorted(set(actual) - allowed):
            reasons = ", ".join(actual[path][:6])
            violations.append(
                f"New shared web mention of `{mod}` in {path} ({reasons})"
            )
        if len(actual) > len(allowed):
            violations.append(
                f"Shared web mention count for `{mod}` rose: {len(actual)} > {len(allowed)}"
            )

    # 3. Cross-module backend references
    base_cross_be: dict[str, dict[str, list[str]]] = baselines.get(
        "crossModuleBackendReferences", {}
    )
    for src_mod, files in sorted(report.cross_module_backend.items()):
        allowed_src = base_cross_be.get(src_mod, {})
        for path, targets in sorted(files.items()):
            allowed_targets = set(allowed_src.get(path, []))
            for dst_mod in sorted(set(targets) - allowed_targets):
                reasons = ", ".join(targets[dst_mod][:6])
                violations.append(
                    f"New cross-module backend reference `{src_mod}` -> `{dst_mod}` in {path} ({reasons})"
                )

    # 4. Cross-module web references
    base_cross_web: dict[str, dict[str, list[str]]] = baselines.get(
        "crossModuleWebReferences", {}
    )
    for src_mod, files in sorted(report.cross_module_web.items()):
        allowed_src = base_cross_web.get(src_mod, {})
        for path, targets in sorted(files.items()):
            allowed_targets = set(allowed_src.get(path, []))
            for dst_mod in sorted(set(targets) - allowed_targets):
                reasons = ", ".join(targets[dst_mod][:6])
                violations.append(
                    f"New cross-module web reference `{src_mod}` -> `{dst_mod}` in {path} ({reasons})"
                )

    # 5. Shared SQL table exceptions
    allowed_table_exc = {
        (e["kind"], e["table"], e["detail"], e["module"])
        for e in baselines.get("sharedSqlTableExceptions", [])
    }
    for item in report.shared_sql_table_exceptions:
        key = (item["kind"], item["table"], item["detail"], item["module"])
        if key not in allowed_table_exc:
            violations.append(
                f"New shared SQL table {item['kind']} exception: `{item['table']}` -> "
                f"`{item['detail']}` (module `{item['module']}`)"
            )

    # 6. Shared SQL function exceptions
    base_fn_exc: dict[str, list[str]] = baselines.get("sharedSqlFunctionExceptions", {})
    for fn, mods in sorted(report.shared_sql_function_exceptions.items()):
        allowed_mods = set(base_fn_exc.get(fn, []))
        for mod in sorted(set(mods) - allowed_mods):
            reasons = ", ".join(mods[mod][:6])
            violations.append(
                f"New shared SQL function branch on `{mod}` in `{fn}` ({reasons})"
            )

    return violations


def check_require_zero(report: BoundaryReport, module: str) -> list[str]:
    """Return every remaining shared or cross-module reference involving `module`."""
    failures: list[str] = []
    for path, reasons in sorted(report.shared_backend_mentions.get(module, {}).items()):
        failures.append(
            f"Shared backend file still mentions `{module}`: {path} ({', '.join(reasons[:5])})"
        )
    for path, reasons in sorted(report.shared_web_mentions.get(module, {}).items()):
        failures.append(
            f"Shared web file still mentions `{module}`: {path} ({', '.join(reasons[:5])})"
        )
    for path, targets in sorted(report.cross_module_backend.get(module, {}).items()):
        for dst, reasons in sorted(targets.items()):
            failures.append(
                f"Module `{module}` still references `{dst}` in {path} ({', '.join(reasons[:5])})"
            )
    for src, files in sorted(report.cross_module_backend.items()):
        if src == module:
            continue
        for path, targets in sorted(files.items()):
            if module in targets:
                failures.append(
                    f"Module `{src}` still references `{module}` in {path} ({', '.join(targets[module][:5])})"
                )
    for path, targets in sorted(report.cross_module_web.get(module, {}).items()):
        for dst, reasons in sorted(targets.items()):
            failures.append(
                f"Module `{module}` web still references `{dst}` in {path} ({', '.join(reasons[:5])})"
            )
    for src, files in sorted(report.cross_module_web.items()):
        if src == module:
            continue
        for path, targets in sorted(files.items()):
            if module in targets:
                failures.append(
                    f"Module `{src}` web still references `{module}` in {path} ({', '.join(targets[module][:5])})"
                )
    return failures


def render_summary(report: BoundaryReport, ownership: dict[str, Any]) -> str:
    """Format a compact Stage 0 summary table of measured module coupling."""
    lines = ["Module boundary summary:"]
    lines.append(
        f"{'Module':8s} {'Shared BE':>10s} {'Shared Web':>11s} {'Cross-Mod BE':>13s} "
        f"{'Cross-Mod Web':>14s} {'SQL Tables':>11s} {'SQL Funcs':>10s} {'Core SQL Fns':>13s}"
    )
    for mod in ownership["modules"]:
        sh_be = len(report.shared_backend_mentions.get(mod, {}))
        sh_web = len(report.shared_web_mentions.get(mod, {}))
        xm_be = sum(len(t) for t in report.cross_module_backend.get(mod, {}).values())
        xm_web = sum(len(t) for t in report.cross_module_web.get(mod, {}).values())
        tables = len(report.sql_tables_by_owner.get(mod, []))
        funcs = len(report.sql_functions_by_owner.get(mod, []))
        core_fns = sum(
            1 for mods in report.shared_sql_function_exceptions.values() if mod in mods
        )
        lines.append(
            f"{mod:8s} {sh_be:10d} {sh_web:11d} {xm_be:13d} "
            f"{xm_web:14d} {tables:11d} {funcs:10d} {core_fns:13d}"
        )
    lines.append(
        f"Core SQL: {len(report.sql_tables_by_owner.get('core', []))} tables, "
        f"{len(report.sql_functions_by_owner.get('core', []))} functions, "
        f"{len(report.sql_policies_by_owner.get('core', []))} policies"
    )
    lines.append(
        f"Shared SQL table exceptions: {len(report.shared_sql_table_exceptions)}; "
        f"Shared SQL function exceptions: {len(report.shared_sql_function_exceptions)}"
    )
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    """Run the Stage 0 module boundary check CLI."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--map",
        type=Path,
        default=DEFAULT_MAP_PATH,
        help="Path to module-ownership.json",
    )
    parser.add_argument(
        "--summary",
        action="store_true",
        help="Print per-module measured coupling summary",
    )
    parser.add_argument(
        "--module",
        help="Print detailed shared/cross-module mentions for one module",
    )
    parser.add_argument(
        "--require-zero",
        help="Fail unless the named module has zero shared and cross-module mentions",
    )
    args = parser.parse_args(argv)

    ownership = load_ownership_map(args.map)
    map_errors = validate_ownership_map(ROOT, ownership)
    if map_errors:
        print("Ownership map validation failed:", file=sys.stderr)
        for err in map_errors:
            print(f"  - {err}", file=sys.stderr)
        return 1

    report = analyze_repository(ROOT, ownership)
    if args.summary:
        print(render_summary(report, ownership))
    if args.module:
        mod = args.module
        print(
            f"\nShared backend mentions for `{mod}` ({len(report.shared_backend_mentions.get(mod, {}))}):"
        )
        for path, reasons in sorted(
            report.shared_backend_mentions.get(mod, {}).items()
        ):
            print(f"  {path}: {', '.join(reasons[:6])}")
        print(
            f"\nShared web mentions for `{mod}` ({len(report.shared_web_mentions.get(mod, {}))}):"
        )
        for path, reasons in sorted(report.shared_web_mentions.get(mod, {}).items()):
            print(f"  {path}: {', '.join(reasons[:6])}")
        print(f"\nCross-module backend references from `{mod}`:")
        for path, targets in sorted(report.cross_module_backend.get(mod, {}).items()):
            for dst, reasons in sorted(targets.items()):
                print(f"  {path} -> {dst}: {', '.join(reasons[:6])}")

    violations = check_violations(report, ownership)
    if args.require_zero:
        violations.extend(check_require_zero(report, args.require_zero))
    if violations:
        print("Module boundary check failed:", file=sys.stderr)
        for v in violations:
            print(f"  - {v}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
