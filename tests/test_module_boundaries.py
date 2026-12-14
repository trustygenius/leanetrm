"""Stage 0 core-and-product-modules ownership map and boundary guard checks (D570)."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

import check_module_boundaries as boundaries


def write_files(root: Path, files: dict[str, str]) -> None:
    """Materialize a synthetic repository tree under root."""
    for rel, content in files.items():
        path = root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")


def synthetic_map(
    *,
    migration_cutoff: int = 2,
    shared_backend_baselines: dict[str, list[str]] | None = None,
    shared_web_baselines: dict[str, list[str]] | None = None,
    cross_backend_baselines: dict[str, dict[str, list[str]]] | None = None,
    cross_web_baselines: dict[str, dict[str, list[str]]] | None = None,
    sql_table_exceptions: list[dict[str, str]] | None = None,
    sql_function_exceptions: dict[str, list[str]] | None = None,
) -> dict[str, Any]:
    """Return a minimal synthetic ownership map with two modules (lng, crude)."""
    return {
        "schemaVersion": 1,
        "auditDate": "2026-12-07",
        "migrationCutoff": migration_cutoff,
        "sharedLayerDirectories": ["src/OpenEtrm.Shared"],
        "coreCommodityReferenceCodes": ["lng", "crude"],
        "corePartialTypes": ["SideValuationContext"],
        "sqlSchemaMirrors": {"trading_ledger": "trading"},
        "modules": {
            "lng": {
                "displayName": "LNG",
                "productFamilies": ["physical_lng"],
                "productCodes": ["physical_lng", "future_lng_cargo_v1"],
                "backendDirectories": ["src/OpenEtrm.MarketData/Lng"],
                "backendFiles": [
                    "src/OpenEtrm.MarketData/Trading/LngScheduleContext.cs",
                    "src/OpenEtrm.Api/LngStore.cs",
                ],
                "webDirectories": [],
                "webFiles": ["web/src/lng-view.ts"],
                "migrations": ["0002_lng_tables.sql"],
                "sqlObjectOverrides": {},
                "checkScripts": [],
                "browserScenarios": [],
                "documents": [],
            },
            "crude": {
                "displayName": "Crude",
                "productFamilies": ["physical_crude"],
                "productCodes": ["physical_crude"],
                "backendDirectories": ["src/OpenEtrm.MarketData/Crude"],
                "backendFiles": ["src/OpenEtrm.Api/CrudeStore.cs"],
                "webDirectories": [],
                "webFiles": ["web/src/crude-view.ts"],
                "migrations": [],
                "sqlObjectOverrides": {},
                "checkScripts": [],
                "browserScenarios": [],
                "documents": [],
            },
        },
        "coreSqlObjectOverrides": {},
        "coreTableColumnAllowlist": [],
        "baselines": {
            "sharedBackendMentions": shared_backend_baselines
            if shared_backend_baselines is not None
            else {"lng": [], "crude": []},
            "sharedWebMentions": shared_web_baselines
            if shared_web_baselines is not None
            else {"lng": [], "crude": []},
            "crossModuleBackendReferences": cross_backend_baselines
            if cross_backend_baselines is not None
            else {},
            "crossModuleWebReferences": cross_web_baselines
            if cross_web_baselines is not None
            else {},
            "sharedSqlTableExceptions": sql_table_exceptions
            if sql_table_exceptions is not None
            else [],
            "sharedSqlFunctionExceptions": sql_function_exceptions
            if sql_function_exceptions is not None
            else {},
        },
    }


def base_synthetic_files() -> dict[str, str]:
    """Return a clean synthetic repository with zero violations."""
    return {
        "src/OpenEtrm.Shared/Money.cs": (
            "namespace OpenEtrm.Shared;\npublic sealed record Money(decimal Amount);\n"
        ),
        "src/OpenEtrm.MarketData/Trading/SideValuationContext.cs": (
            "namespace OpenEtrm.MarketData.Trading;\n"
            "public sealed partial class SideValuationContext {}\n"
        ),
        "src/OpenEtrm.MarketData/Lng/LngCargo.cs": (
            "namespace OpenEtrm.MarketData.Lng;\n"
            "public sealed record LngCargo(string Code);\n"
            "public sealed record OwnedQuantity(decimal Value);\n"
        ),
        "src/OpenEtrm.MarketData/Trading/LngScheduleContext.cs": (
            "using OpenEtrm.MarketData.Lng;\n"
            "namespace OpenEtrm.MarketData.Trading;\n"
            "public sealed partial class SideValuationContext {\n"
            "  internal LngCargo? LngExecution { get; init; }\n"
            "  public static SideValuationContext ForPhysicalLng() => new();\n"
            "}\n"
        ),
        "src/OpenEtrm.Api/LngStore.cs": (
            "using OpenEtrm.MarketData.Lng;\n"
            "namespace OpenEtrm.Api;\n"
            "public sealed class LngStore { public LngCargo? Load() => null; }\n"
        ),
        "src/OpenEtrm.MarketData/Crude/CrudeParcel.cs": (
            "namespace OpenEtrm.MarketData.Crude;\n"
            "public sealed record CrudeParcel(decimal OwnedQuantity);\n"
        ),
        "src/OpenEtrm.Api/CrudeStore.cs": (
            "namespace OpenEtrm.Api;\npublic sealed class CrudeStore {}\n"
        ),
        "src/OpenEtrm.Api/CoreService.cs": (
            "namespace OpenEtrm.Api;\n"
            'public sealed class CoreService { public const string Commodity = "lng"; }\n'
        ),
        "web/src/lng-view.ts": "export function renderLng(): string { return 'ok'; }\n",
        "web/src/crude-view.ts": "export function renderCrude(): string { return 'ok'; }\n",
        "web/src/app.ts": "export const commodity = 'lng';\n",
        "db/migrations/0001_core_base.sql": (
            "CREATE TABLE trading.trades (id uuid PRIMARY KEY);\n"
            "CREATE FUNCTION trading.core_check() RETURNS boolean LANGUAGE sql AS $$ SELECT true; $$;\n"
        ),
        "db/migrations/0002_lng_tables.sql": (
            "CREATE TABLE trading.lng_trades (\n"
            "  id uuid PRIMARY KEY REFERENCES trading.trades(id)\n"
            ");\n"
            "CREATE FUNCTION trading.lng_read() RETURNS boolean LANGUAGE sql AS $$\n"
            "  SELECT EXISTS (SELECT 1 FROM trading.lng_trades);\n"
            "$$;\n"
        ),
    }


class ModuleBoundaryEngineTests(unittest.TestCase):
    def test_clean_synthetic_repository_passes_and_avoids_property_false_positives(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_files(root, base_synthetic_files())
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertEqual(violations, [], "\n".join(violations))
            self.assertEqual(report.cross_module_backend, {})

    def test_shared_layer_cannot_reference_application_or_modules(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Shared/Leaky.cs"] = (
                "using OpenEtrm.MarketData.Lng;\n"
                "namespace OpenEtrm.Shared;\n"
                "public sealed class Leaky { public LngCargo? Cargo { get; set; } }\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("OpenEtrm.Shared/Leaky.cs" in v for v in violations),
                violations,
            )

    def test_shared_backend_cannot_add_new_module_type_or_partial_member_reference(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/CoreLeakyType.cs"] = (
                "namespace OpenEtrm.Api;\n"
                "public sealed class CoreLeakyType { public LngStore? Store { get; set; } }\n"
            )
            files["src/OpenEtrm.MarketData/Trading/CoreLeakyPartial.cs"] = (
                "namespace OpenEtrm.MarketData.Trading;\n"
                "public static class CoreLeakyPartial {\n"
                "  public static bool Has(SideValuationContext c) => c.LngExecution is not null;\n"
                "}\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("CoreLeakyType.cs" in v and "lng" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("CoreLeakyPartial.cs" in v and "lng" in v for v in violations),
                violations,
            )

    def test_shared_backend_cannot_add_module_product_code_but_allows_core_commodity_codes(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/CoreProductSwitch.cs"] = (
                "namespace OpenEtrm.Api;\n"
                'public static class CoreProductSwitch { public static bool IsLng(string p) => p == "physical_lng"; }\n'
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("CoreProductSwitch.cs" in v and "lng" in v for v in violations),
                violations,
            )
            self.assertFalse(any("CoreService.cs" in v for v in violations), violations)

    def test_cross_module_backend_and_web_references_rejected_when_unlisted(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/LngStore.cs"] = (
                "namespace OpenEtrm.Api;\n"
                "public sealed class LngStore { public CrudeStore? Helper { get; set; } }\n"
            )
            files["src/OpenEtrm.MarketData/Crude/CrudeParcel.cs"] = (
                "namespace OpenEtrm.MarketData.Crude;\n"
                "public sealed record CrudeParcel(Lng.OwnedQuantity? Leak);\n"
            )
            files["web/src/lng-view.ts"] = (
                "import {renderCrude} from './crude-view.js';\n"
                "export const x = renderCrude;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("LngStore.cs" in v and "crude" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("CrudeParcel.cs" in v and "lng" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("lng-view.ts" in v and "crude" in v for v in violations),
                violations,
            )

    def test_shared_web_cannot_add_module_import_or_product_code(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["web/src/app.ts"] = (
                "import {renderLng} from './lng-view.js';\n"
                "export const kind = 'physical_crude';\n"
                "export const f = renderLng;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("web/src/app.ts" in v and "lng" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("web/src/app.ts" in v and "crude" in v for v in violations),
                violations,
            )

    def test_new_migration_requires_valid_module_header_and_enforces_direction(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["db/migrations/0003_missing_header.sql"] = (
                "CREATE TABLE trading.core_extra (id uuid PRIMARY KEY);\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("0003_missing_header.sql" in v for v in violations),
                violations,
            )

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["db/migrations/0003_crude_touches_core_and_lng.sql"] = (
                "-- module: crude\n"
                "ALTER TABLE trading.trades ADD COLUMN crude_side_id uuid REFERENCES trading.lng_trades(id);\n"
                "CREATE OR REPLACE FUNCTION trading.core_check() RETURNS boolean LANGUAGE sql AS $$ SELECT false; $$;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("0003_crude_touches_core_and_lng.sql" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("trading.trades" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("trading.core_check" in v for v in violations),
                violations,
            )

    def test_new_core_migration_cannot_reference_module_table_or_product_code(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["db/migrations/0003_core_branches_on_lng.sql"] = (
                "-- module: core\n"
                "CREATE FUNCTION trading.core_branch(p text) RETURNS boolean LANGUAGE sql AS $$\n"
                "  SELECT p = 'physical_lng' AND EXISTS (SELECT 1 FROM trading.lng_trades);\n"
                "$$;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("trading.core_branch" in v and "lng" in v for v in violations),
                violations,
            )

    def test_removing_baseline_coupling_passes_and_require_zero_checks_extraction(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/CoreService.cs"] = (
                "namespace OpenEtrm.Api;\n"
                'public static class CoreService { public const string P = "physical_lng"; }\n'
            )
            write_files(root, files)
            ownership = synthetic_map(
                shared_backend_baselines={
                    "lng": [
                        "src/OpenEtrm.Api/CoreService.cs",
                        "src/OpenEtrm.Api/RemovedMention.cs",
                    ],
                    "crude": [],
                }
            )
            report = boundaries.analyze_repository(root, ownership)
            # Only CoreService.cs remains (subset of baseline); ratchet passes.
            self.assertEqual(boundaries.check_violations(report, ownership), [])
            # Requiring zero for LNG fails while CoreService.cs still mentions LNG.
            zero_failures = boundaries.check_require_zero(report, "lng")
            self.assertTrue(
                any("CoreService.cs" in msg for msg in zero_failures),
                zero_failures,
            )
            # Requiring zero for crude passes cleanly.
            self.assertEqual(boundaries.check_require_zero(report, "crude"), [])

    def test_ownership_map_rejects_missing_paths_and_duplicate_claims(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_files(root, base_synthetic_files())
            ownership = synthetic_map()
            ownership["modules"]["lng"]["backendFiles"].append(
                "src/OpenEtrm.Api/DoesNotExist.cs"
            )
            ownership["modules"]["crude"]["productCodes"].append("physical_lng")
            errors = boundaries.validate_ownership_map(root, ownership)
            self.assertTrue(any("DoesNotExist.cs" in e for e in errors), errors)
            self.assertTrue(any("physical_lng" in e for e in errors), errors)

    def test_route_prefixes_and_static_web_dom_markers_are_enforced(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/CoreRoutes.cs"] = (
                "namespace OpenEtrm.Api;\n"
                'public static class CoreRoutes { public const string Path = "lng/cash/read"; }\n'
            )
            files["web/src/index.html"] = '<section id="lng-page"></section>\n'
            write_files(root, files)
            ownership = synthetic_map()
            ownership["modules"]["lng"]["routePrefixes"] = ["lng/cash/"]
            ownership["modules"]["lng"]["webDomMarkers"] = ['id="lng-page"']
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any(
                    "CoreRoutes.cs" in v and "route:lng/cash/" in v for v in violations
                ),
                violations,
            )
            self.assertTrue(
                any(
                    "web/src/index.html" in v and 'id="lng-page"' in v
                    for v in violations
                ),
                violations,
            )

    def test_generic_partial_members_do_not_false_positive_across_layers(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.MarketData/Trading/LngScheduleContext.cs"] = (
                "using OpenEtrm.MarketData.Lng;\n"
                "namespace OpenEtrm.MarketData.Trading;\n"
                "public sealed partial class SideValuationContext {\n"
                "  internal LngCargo? LngExecution { get; init; }\n"
                "  public static string Preview() => string.Empty;\n"
                "}\n"
            )
            files["src/OpenEtrm.Shared/Other.cs"] = (
                "namespace OpenEtrm.Shared;\n"
                "public sealed class Other { public static string Preview() => string.Empty; }\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            self.assertEqual(boundaries.check_violations(report, ownership), [])

    def test_pg_temp_helper_in_new_migration_cannot_bypass_cross_module_direction(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["db/migrations/0003_crude_temp_bypass.sql"] = (
                "-- module: crude\n"
                "CREATE FUNCTION pg_temp.crude_sneak() RETURNS boolean LANGUAGE sql AS $$\n"
                "  SELECT EXISTS (SELECT 1 FROM trading.lng_trades);\n"
                "$$;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any(
                    "0003_crude_temp_bypass.sql" in v and "trading.lng_trades" in v
                    for v in violations
                ),
                violations,
            )

    def test_new_migration_policy_check_and_default_cannot_bypass_direction(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["db/migrations/0003_core_policy_and_check_leak.sql"] = (
                "-- module: core\n"
                "CREATE POLICY core_pol ON trading.trades\n"
                "  USING (EXISTS (SELECT 1 FROM trading.lng_trades WHERE id = trading.trades.id));\n"
                "ALTER TABLE trading.trades ADD COLUMN note text CHECK (note <> 'physical_lng');\n"
                "CREATE TABLE trading.core_extra (\n"
                "  id uuid PRIMARY KEY,\n"
                "  flag boolean DEFAULT trading.lng_read()\n"
                ");\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("trading.lng_trades" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("physical_lng" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("trading.lng_read" in v for v in violations),
                violations,
            )

    def test_shared_layer_static_and_alias_usings_are_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Shared/AliasLeak.cs"] = (
                "using ApiAlias = OpenEtrm.Api.CoreService;\n"
                "namespace OpenEtrm.Shared;\n"
                "public sealed class AliasLeak { public string C => ApiAlias.Commodity; }\n"
            )
            files["src/OpenEtrm.Shared/StaticLeak.cs"] = (
                "using static OpenEtrm.Api.CoreService;\n"
                "namespace OpenEtrm.Shared;\n"
                "public sealed class StaticLeak { public string C => Commodity; }\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("AliasLeak.cs" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("StaticLeak.cs" in v for v in violations),
                violations,
            )

    def test_ts_export_star_and_incoming_cross_module_web_require_zero(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["web/src/app.ts"] = "export * from './lng-view.js';\n"
            files["web/src/crude-view.ts"] = (
                "export * from './lng-view.js';\n"
                "export function renderCrude(): string { return 'ok'; }\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any("web/src/app.ts" in v and "lng" in v for v in violations),
                violations,
            )
            self.assertTrue(
                any("web/src/crude-view.ts" in v and "lng" in v for v in violations),
                violations,
            )
            zero_failures = boundaries.check_require_zero(report, "lng")
            self.assertTrue(
                any("crude-view.ts" in msg for msg in zero_failures),
                zero_failures,
            )

    def test_duplicate_migration_headers_bom_long_header_and_drop_column_function(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            # Duplicate conflicting headers must fail
            files["db/migrations/0003_dup_headers.sql"] = (
                "-- module: core\n"
                "-- module: lng\n"
                "CREATE TABLE trading.core_extra (id uuid PRIMARY KEY);\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            violations = boundaries.check_violations(report, ownership)
            self.assertTrue(
                any(
                    "0003_dup_headers.sql" in v and "multiple" in v.lower()
                    for v in violations
                ),
                violations,
            )

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            # Pre-existing product column on core table + BOM + >20-line header dropping it
            files["db/migrations/0001_core_base.sql"] = (
                "CREATE TABLE trading.trades (id uuid PRIMARY KEY, lng_legacy_code text);\n"
                "CREATE FUNCTION trading.core_check() RETURNS boolean LANGUAGE sql AS $$ SELECT true; $$;\n"
            )
            long_comments = "\n".join(f"-- comment line {i}" for i in range(22))
            files["db/migrations/0003_core_cleanup.sql"] = (
                "\ufeff"
                f"{long_comments}\n"
                "-- module: core\n"
                "ALTER TABLE trading.trades DROP COLUMN IF EXISTS lng_legacy_code;\n"
                "DROP FUNCTION IF EXISTS trading.core_check;\n"
            )
            write_files(root, files)
            ownership = synthetic_map()
            report = boundaries.analyze_repository(root, ownership)
            self.assertEqual(boundaries.check_violations(report, ownership), [])
            self.assertEqual(report.shared_sql_table_exceptions, [])
            self.assertNotIn(
                "trading.core_check", report.sql_functions_by_owner.get("core", [])
            )

    def test_ownership_map_rejects_duplicate_routes_and_dom_markers(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_files(root, base_synthetic_files())
            ownership = synthetic_map()
            ownership["modules"]["lng"]["routePrefixes"] = ["shared/op/"]
            ownership["modules"]["crude"]["routePrefixes"] = ["shared/op/"]
            ownership["modules"]["lng"]["webDomMarkers"] = ['id="dup"']
            ownership["modules"]["crude"]["webDomMarkers"] = ['id="dup"']
            errors = boundaries.validate_ownership_map(root, ownership)
            self.assertTrue(any("shared/op/" in e for e in errors), errors)
            self.assertTrue(any('id="dup"' in e for e in errors), errors)

    def test_host_layer_files_may_compose_modules_without_flagging_core(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = base_synthetic_files()
            files["src/OpenEtrm.Api/HostModules.cs"] = (
                "namespace OpenEtrm.Api;\n"
                "public static class HostModules { public static LngStore Make() => new(); }\n"
            )
            files["web/src/host-modules.ts"] = "import './lng-view.js';\n"
            write_files(root, files)
            ownership = synthetic_map()
            ownership["hostBackendFiles"] = ["src/OpenEtrm.Api/HostModules.cs"]
            ownership["hostWebFiles"] = ["web/src/host-modules.ts"]
            self.assertEqual(boundaries.validate_ownership_map(root, ownership), [])
            report = boundaries.analyze_repository(root, ownership)
            self.assertEqual(boundaries.check_violations(report, ownership), [])
            self.assertEqual(boundaries.check_require_zero(report, "lng"), [])
            # Missing or overlapping host files are rejected by validate_ownership_map.
            bad = synthetic_map()
            bad["hostBackendFiles"] = [
                "src/OpenEtrm.Api/LngStore.cs",
                "src/OpenEtrm.Api/MissingHost.cs",
            ]
            bad_errors = boundaries.validate_ownership_map(root, bad)
            self.assertTrue(any("LngStore.cs" in e for e in bad_errors), bad_errors)
            self.assertTrue(any("MissingHost.cs" in e for e in bad_errors), bad_errors)


class RepositoryModuleBoundaryTests(unittest.TestCase):
    def test_repository_ownership_map_is_valid_and_complete(self) -> None:
        ownership = boundaries.load_ownership_map(
            ROOT / "docs" / "module-ownership.json"
        )
        errors = boundaries.validate_ownership_map(ROOT, ownership)
        self.assertEqual(errors, [], "\n".join(errors))

    def test_repository_module_boundaries_hold_at_or_below_stage0_baselines(
        self,
    ) -> None:
        ownership = boundaries.load_ownership_map(
            ROOT / "docs" / "module-ownership.json"
        )
        report = boundaries.analyze_repository(ROOT, ownership)
        violations = boundaries.check_violations(report, ownership)
        self.assertEqual(violations, [], "\n".join(violations))

    def test_ownership_map_json_is_canonical_and_sorted(self) -> None:
        raw = (ROOT / "docs" / "module-ownership.json").read_text(encoding="utf-8")
        data = json.loads(raw)
        for mod_name, mod in data["modules"].items():
            for field in (
                "productFamilies",
                "productCodes",
                "routePrefixes",
                "webDomMarkers",
                "backendDirectories",
                "backendFiles",
                "webDirectories",
                "webFiles",
                "migrations",
                "checkScripts",
                "browserScenarios",
                "documents",
            ):
                values = mod[field]
                self.assertEqual(
                    values,
                    sorted(set(values)),
                    f"modules.{mod_name}.{field} must be unique and sorted",
                )


if __name__ == "__main__":
    unittest.main()
