"""Behavior checks for the local/CI verification entry point."""
import hashlib
import io
import os
import re
import subprocess
import sys
import tempfile
import threading
import unittest
import xml.etree.ElementTree as ET
from collections.abc import Callable
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from check_all import ALL_GROUPS, GROUPS, run_checks
import check_all

LIFECYCLE_NATIVE={f'tools/{name}.py' for name in (
    'check_lifecycle_actions','check_lifecycle_swaps','check_cross_trade_netting','check_futures_physical_delivery','check_futures_delivery_settings',
    'check_selected_physical_authority','check_physical_delivery_authority','check_physical_margin_qualification',
    'check_lifecycle_option_scheduling','check_lifecycle_option_expiries',
    'check_lifecycle_scheduling','check_lifecycle_scheduled_bookings',
    'check_gas_source_ancestors','check_gas_physical_known','check_gas_cashout_projection','check_gas_accepted_projection','check_gas_quantity_reconciliation',
    'check_gas_quantity_reconciliation_batches','check_gas_mixed_quantity_reconciliation','check_gas_lifecycle_agents','check_gas_mixed_quantity_browser','check_gas_owned_quantity_choices','check_physical_option_value','check_cash_accumulation','check_gas_principal_carrying',
    'check_risk_fit_authority','check_lifecycle_browser','check_retained_swap_schedule_reads')}
GAS_AMENDMENTS={f'tools/{name}.py' for name in (
    'check_gas_park_loan','check_gas_park_loan_upgrade','check_gas_park_loan_worker','check_gas_park_loan_browser',
    'check_gas_park_loan_balance_fee','check_gas_balance_fee_upgrade','check_gas_balance_fee_worker','check_gas_balance_fee_browser',
    'check_gas_fee_existing_origins','check_gas_fee_browser','check_gas_loan_quantity_browser',
    'check_gas_loan_quantity_reconciliation','check_gas_owned_fact_acknowledgements','check_gas_owned_title_acknowledgements','check_gas_read_authority','check_gas_operator_quantity_browser',
    'check_gas_operator_existing_origins','check_gas_operator_upgrade','check_gas_operator_native_upgrade')}
LIFECYCLE_PORTFOLIO={f'tools/{name}.py' for name in (
    'check_lifecycle_risk_jobs','check_lifecycle_risk_scope','check_lifecycle_final_scope',
    'check_lifecycle_projection_horizon','check_lifecycle_projection_horizon_upgrade','check_lifecycle_swap_worker','check_lifecycle_future_worker',
    'check_lifecycle_economic_browser','check_physical_futures_value','check_gas_projection_scope',
    'check_gas_operator_physical_value','check_gas_operator_ordinary_value','check_gas_known_cashout')}
OPTION_VALUE_APPS={'tools/check_lifecycle_valuation_browser.py'}
AGENT_SETTINGS_BROWSER={'tools/check_agent_operating_settings.py'}
STORAGE_FACILITY={f'tools/{name}.py' for name in ('check_storage_facility','check_storage_facility_browser')}
TRANSPORT_CAPACITY={f'tools/{name}.py' for name in ('check_gas_transport_capacity','check_gas_transport_capacity_upgrade','check_gas_transport_capacity_browser')}
TRANSPORT_ROUTE={f'tools/{name}.py' for name in ('check_gas_transport_route','check_gas_transport_route_upgrade','check_gas_transport_route_browser')}
OPERATING_FACILITIES={'tools/check_operating_facilities.py','tools/check_operating_schedule_storage.py','tools/check_operating_trades.py','tools/check_rec_inventory.py','tools/check_rec_forward_storage.py','tools/check_heat_rate_call_storage.py','tools/check_spread_mark_storage.py','tools/check_gas_storage_contract_storage.py'}
POINT_TRADER_MARKS={f'tools/check_point_trader_marks{suffix}.py' for suffix in ('', '_upgrade', '_browser')}


def gas_helpers(group, helpers):
    if group == 'all':
        return helpers
    if group == 'gas-native':
        return {helper for helper in helpers if not helper.endswith('_browser.py')}
    if group == 'gas-browser':
        return {helper for helper in helpers if helper.endswith('_browser.py')}
    return set()


class CheckAllTests(unittest.TestCase):
    def test_retained_risk_artifacts_and_workload_authority_are_required_in_ci(self):
        for group in ('all','managed','risk','database'):
            commands=[]
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/pg'),Path('/sdk'),Path('/browser'),group=group,
                           run=lambda command,**options:commands.append(command))
            for flag,suite in (('--risk-report-encoding','managed'),('--risk-report-check','risk'),('--risk-pool-workload-check','risk')):
                with self.subTest(group=group,flag=flag):
                    self.assertEqual(sum(flag in command for command in commands),int(group in ('all',suite)))
            for command in commands:
                if '--risk-report-check' in command:
                    self.assertIn('--browser-check',command)
                    self.assertEqual(command[command.index('--browser')+1],'/browser')

    def test_index_name_authorization_and_populated_upgrade_run_in_database_group(self):
        helpers = ('tools/check_index_display.py', 'tools/check_index_display_upgrade.py')
        for group in ('all', 'database', 'reference'):
            commands = []
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/stock postgres/bin'), Path('/managed sdk/dotnet'), Path('/browser executable'),
                           group=group, run=lambda command, **options: commands.append(command))
            for helper in helpers:
                expected = [sys.executable, helper, '--pg-bin', '/stock postgres/bin']
                self.assertEqual(commands.count(expected), 1 if group in ('all', 'database') else 0, (group, helper))

    def test_charge_preview_rejects_other_fixture_suites_before_startup(self):
        for flag in ('--gas-in-term-check', '--gas-delivery-quantity-check', '--gas-indexed-check'):
            with self.subTest(flag=flag):
                result = subprocess.run(
                    [sys.executable, 'tools/run_preview.py', '--pg-bin', '/unused-pg',
                     '--dotnet', '/unused-dotnet', '--check', '--gas-charges-check', flag],
                    cwd=ROOT, capture_output=True, text=True, check=False)
                self.assertEqual(result.returncode, 2, result.stderr)
                self.assertIn(f'--gas-charges-check and {flag} use different fixtures', result.stderr)

    def test_gas_jobs_separate_native_browser_and_preview_workloads(self) -> None:
        self.assertTrue({"gas", "gas-native", "gas-browser"}.issubset(GROUPS))
        workloads = {}
        for group in ("gas", "gas-native", "gas-browser"):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            workloads[group] = [
                command
                for command in commands
                if command[0] == sys.executable and command[1].startswith("tools/")
            ]
        previews = workloads["gas"]
        self.assertEqual(len(previews), 12)
        self.assertTrue(
            all(command[1] == "tools/run_preview.py" for command in previews)
        )
        preview_flags = {
            "--gas-basis-demo-check",
            "--gas-operations-check",
            "--gas-billing-check",
            "--settlement-statements-check",
            "--gas-daily-quantity-check",
            "--gas-amendments-check",
            "--gas-indexed-check",
            "--gas-in-term-check",
            "--gas-storage-extrinsic-check",
            "--gas-delivery-quantity-check",
            "--gas-pricing-check",
            "--gas-exercise-check",
            "--gas-charges-check",
        }
        self.assertEqual(
            {part for command in previews for part in command if part in preview_flags},
            preview_flags,
        )
        exercise = [
            command for command in previews if "--gas-exercise-check" in command
        ]
        self.assertEqual(len(exercise), 1)
        self.assertTrue(
            {"--gas-pricing-check", "--browser-check"}.issubset(exercise[0])
        )
        charge = [command for command in previews if "--gas-charges-check" in command]
        self.assertEqual(len(charge), 1)
        self.assertIn("--browser-check", charge[0])
        self.assertNotIn("--gas-exercise-check", charge[0])
        quantity = next(
            command
            for command in previews
            if "--gas-delivery-quantity-check" in command
        )
        self.assertIn("--browser-check", quantity)
        self.assertNotIn("--gas-composition-check", quantity)
        native = workloads["gas-native"]
        self.assertEqual(len(native), 25)
        self.assertTrue(
            all(
                command[1] != "tools/run_preview.py" and "--browser" not in command
                for command in native
            )
        )
        browsers = workloads["gas-browser"]
        self.assertEqual(len(browsers), 12)
        helpers = [
            command for command in browsers if command[1].endswith("_browser.py")
        ]
        self.assertEqual(len(helpers), 10)
        self.assertEqual(sum(command[1] == "tools/check_gas_storage_activity_browser.py" for command in helpers), 1)
        self.assertTrue(all("--browser" in command for command in helpers))
        (cashout,) = [
            command for command in browsers if "--gas-imbalance-check" in command
        ]
        self.assertTrue(
            {"--gas-imbalance-check", "--browser-check", "--browser"}.issubset(cashout)
        )
        self.assertEqual(sum("--provider-only" in command for command in browsers), 1)

    def test_swing_browser_workflow_runs_once_outside_the_long_gas_queue(self) -> None:
        expected = [
            sys.executable,
            "tools/run_preview.py",
            "--pg-bin",
            "/stock pg",
            "--dotnet",
            "/selected sdk",
            "--no-build",
            "--check",
            "--gas-swing-check",
            "--browser-check",
            "--browser",
            "/selected browser",
        ]
        self.assertEqual(len(ALL_GROUPS), 20)
        for group in ("all", *ALL_GROUPS):
            calls: list[tuple[list[str], dict]] = []
            with self.subTest(group=group), redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/stock pg"),
                    Path("/selected sdk"),
                    Path("/selected browser"),
                    group=group,
                    run=lambda command, **options: calls.append((command, options)),
                )
                selected = [
                    (command, options)
                    for command, options in calls
                    if "--gas-swing-check" in command
                ]
                self.assertEqual(
                    [command for command, _ in selected],
                    [expected] if group in ("all", "gas-browser") else [],
                )
                for _, options in selected:
                    self.assertTrue(options["check"])
                    self.assertEqual(options["env"]["CHROME_BIN"], "/selected browser")
                    self.assertEqual(options["env"]["DOTNET"], "/selected sdk")

    def test_cashout_browser_workflow_runs_once_outside_the_long_gas_queue(self):
        expected = [sys.executable, 'tools/run_preview.py', '--pg-bin', '/stock pg',
                    '--dotnet', '/selected sdk', '--no-build', '--check',
                    '--gas-imbalance-check', '--browser-check', '--browser', '/selected browser']
        for group in ('all', *ALL_GROUPS):
            selected = []
            def run(command, **options):
                if '--gas-imbalance-check' in command:
                    selected.append(command)
                    self.assertTrue(options['check'])
                    self.assertEqual(options['env']['CHROME_BIN'], '/selected browser')
                    self.assertEqual(options['env']['DOTNET'], '/selected sdk')
            with self.subTest(group=group), redirect_stdout(io.StringIO()):
                run_checks(Path('/stock pg'), Path('/selected sdk'), Path('/selected browser'),
                           group=group, run=run)
                self.assertEqual(selected, [expected] if group in ('all', 'gas-browser') else [])

    def test_point_trader_mark_native_upgrade_and_browser_are_required_once_with_selected_tools(self):
        helpers = POINT_TRADER_MARKS
        api = 'tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj'
        for group in ('all', *ALL_GROUPS):
            commands = []
            def run(command, **options):
                commands.append(command)
                found = helpers.intersection(command)
                if not found:
                    return
                helper = found.pop()
                self.assertTrue((ROOT / helper).is_file())
                self.assertEqual(command[:2], [sys.executable, helper])
                self.assertEqual(command[command.index('--pg-bin') + 1], '/stock pg')
                self.assertEqual(options['env']['DOTNET'], '/selected sdk')
                self.assertIn(['/selected sdk', 'restore', api, '--locked-mode'], commands)
                if group in ('gas-native', 'gas-browser'):
                    self.assertIn(['/selected sdk', 'build', api, '--no-restore'], commands)
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet') + 1], '/selected sdk')
                    self.assertEqual(command[command.index('--browser') + 1], '/selected browser')
                    self.assertIn('--no-build', command)
            with patch.dict(os.environ, {'DOTNET': '/unrelated sdk'}), redirect_stdout(io.StringIO()):
                run_checks(Path('/stock pg'), Path('/selected sdk'), Path('/selected browser'), group=group, run=run)
            selected = [part for command in commands for part in command if part in helpers]
            self.assertEqual(set(selected), gas_helpers(group, helpers))
            self.assertEqual(len(selected), len(gas_helpers(group, helpers)))

    def test_point_trader_mark_managed_contracts_are_required_once_in_managed(
        self,
    ) -> None:
        flags = {
            "--point-trader-mark-" + name
            for name in ("identity", "inputs", "commands", "receipts")
        }
        api = "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj"
        for group in ("all", *ALL_GROUPS):
            selected = []

            def run(
                command: list[str], *, env: dict[str, str], **options: object
            ) -> None:
                found = flags.intersection(command)
                if found:
                    flag = found.pop()
                    self.assertEqual(
                        command,
                        [
                            "/selected sdk",
                            "run",
                            "--no-build",
                            "--project",
                            api,
                            "--",
                            flag,
                        ],
                    )
                    self.assertEqual(env["DOTNET"], "/selected sdk")
                    selected.append(flag)

            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/selected sdk"),
                    Path("/browser"),
                    group=group,
                    run=run,
                )
            self.assertEqual(
                set(selected), flags if group in ("all", "managed") else set()
            )
            self.assertEqual(
                len(selected), len(flags) if group in ("all", "managed") else 0
            )

    def test_delivery_workbench_requires_native_and_actual_application_qualification(self):
        helpers={'tools/check_delivery_workbench.py','tools/check_delivery_workbench_http.py'}
        flags={'--delivery-workbench','--delivery-nomination-batch'}
        for group in ALL_GROUPS:
            commands=[]
            def run(command,**options):
                commands.append(command)
                if 'tools/check_delivery_workbench_http.py' in command:
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            selected={part for command in commands for part in command if part in helpers}
            self.assertEqual(selected,helpers if group=='physical' else set())
            selected_flags={part for command in commands for part in command if part in flags}
            self.assertEqual(selected_flags,flags if group=='managed' else set())

    def test_crude_parcels_requires_managed_and_application_qualification(self) -> None:
        """Verify crude parcel managed checks and PG19/browser qualification run in their partitions."""
        helper = "tools/check_crude_parcels.py"
        for group in ALL_GROUPS:
            commands: list[list[str]] = []

            def run(command: list[str], **_options: object) -> None:
                commands.append(command)
                if helper in command:
                    self.assertEqual(
                        command[command.index("--pg-bin") + 1], "/stock pg"
                    )
                    self.assertEqual(
                        command[command.index("--dotnet") + 1], "/selected sdk"
                    )
                    self.assertEqual(
                        command[command.index("--browser") + 1], "/selected browser"
                    )
                    self.assertIn("--no-build", command)

            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/stock pg"),
                    Path("/selected sdk"),
                    Path("/selected browser"),
                    group=group,
                    run=run,
                )
            helper_count = sum(helper in command for command in commands)
            self.assertEqual(helper_count, 1 if group == "physical" else 0, group)
            for flag in ("--crude-parcels", "--crude-parcel-costs"):
                api_flag_count = sum(flag in command for command in commands)
                self.assertEqual(api_flag_count, 1 if group == "managed" else 0, group)
            upgrade_count = sum(
                "tools/check_crude_parcel_cost_upgrade.py" in command
                for command in commands
            )
            self.assertEqual(upgrade_count, 1 if group == "physical" else 0, group)
            sources = [
                command
                for command in commands
                if "tools/check_crude_parcel_costs.py" in command
            ]
            self.assertEqual(len(sources), 2 if group == "physical" else 0, group)
            if sources:
                self.assertEqual(sum("--upgrade" in command for command in sources), 1)
                for command in sources:
                    self.assertIn("--no-build", command)
                    self.assertEqual(
                        command[command.index("--pg-bin") + 1], "/stock pg"
                    )
            f6_cmds = [
                command
                for command in commands
                if "tools/check_crude_parcel_cost_f6.py" in command
            ]
            self.assertEqual(len(f6_cmds), 1 if group == "physical" else 0, group)
            for command in f6_cmds:
                self.assertIn("--no-build", command)
                self.assertEqual(command[command.index("--pg-bin") + 1], "/stock pg")

    def test_financial_transport_requires_native_upgrade_worker_and_actual_browser(self):
        helpers = {f'tools/check_gas_transport_financial{suffix}.py'
                   for suffix in ('', '_upgrade', '_worker', '_browser', '_presence', '_presence_upgrade')}
        api = 'tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj'
        for group in ALL_GROUPS:
            commands = []
            def run(command, **options):
                commands.append(command)
                found = helpers.intersection(command)
                if not found:
                    return
                helper = found.pop()
                self.assertEqual(command[command.index('--pg-bin') + 1], '/stock pg')
                self.assertEqual(options['env']['DOTNET'], '/selected sdk')
                self.assertIn(['/selected sdk', 'restore', api, '--locked-mode'], commands)
                self.assertIn(['/selected sdk', 'build', api, '--no-restore'], commands)
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet') + 1], '/selected sdk')
                    self.assertEqual(command[command.index('--browser') + 1], '/selected browser')
                    self.assertIn('--no-build', command)
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/stock pg'), Path('/selected sdk'), Path('/selected browser'),
                           group=group, run=run)
            selected = [part for command in commands for part in command if part in helpers]
            self.assertEqual(set(selected), gas_helpers(group, helpers))
            self.assertEqual(len(selected), len(gas_helpers(group, helpers)))

    def test_financial_transport_managed_contracts_run_once_in_managed(self):
        flags = {'--gas-transport-financial-' + name for name in
                 ('commands', 'source', 'ticket', 'positions', 'adapters', 'labels', 'setup')}
        for group in ALL_GROUPS:
            selected = []
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/pg'), Path('/sdk'), Path('/browser'), group=group,
                           run=lambda command, **options: selected.extend(flags.intersection(command)))
            self.assertEqual(set(selected), flags if group == 'managed' else set())
            self.assertEqual(len(selected), len(flags) if group == 'managed' else 0)

    def test_chosen_route_native_upgrade_and_browser_are_required_with_the_selected_tools(self):
        for group in ALL_GROUPS:
            commands=[]
            def run(command,**options):
                commands.append(command)
                for helper in TRANSPORT_ROUTE.intersection(command):
                    self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                    self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                    self.assertIn(['/selected sdk','build','tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj','--no-restore'],commands)
                    if helper.endswith('_browser.py'):
                        self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                        self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                        self.assertIn('--no-build',command)
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            selected=[part for command in commands for part in command if part in TRANSPORT_ROUTE]
            self.assertEqual(set(selected),TRANSPORT_ROUTE if group=='physical' else set())
            self.assertEqual(len(selected),len(TRANSPORT_ROUTE) if group=='physical' else 0)

    def test_chosen_route_managed_contracts_are_required_once(self):
        flags={'--gas-transport-route-adapters','--gas-transport-route-source','--gas-transport-route-metadata'}
        for group in ALL_GROUPS:
            selected=[]
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/pg'),Path('/sdk'),Path('/browser'),group=group,
                    run=lambda command,**options:selected.extend(flags.intersection(command)))
            self.assertEqual(set(selected),flags if group=='managed' else set())
            self.assertEqual(len(selected),len(flags) if group=='managed' else 0)

    def test_transport_capacity_native_upgrade_and_browser_require_physical_partition_and_built_api(self):
        api='tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj'
        for group in ALL_GROUPS:
            commands=[]
            def run(command,**options):
                commands.append(command)
                found=TRANSPORT_CAPACITY.intersection(command)
                if not found:return
                helper=found.pop()
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                self.assertIn(['/selected sdk','restore',api,'--locked-mode'],commands)
                self.assertIn(['/selected sdk','build',api,'--no-restore'],commands)
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            selected=[part for command in commands for part in command if part in TRANSPORT_CAPACITY]
            self.assertEqual(set(selected),TRANSPORT_CAPACITY if group=='physical' else set())
            self.assertEqual(len(selected),len(TRANSPORT_CAPACITY) if group=='physical' else 0)

    def test_transport_capacity_managed_source_metadata_and_business_context_run_once(self):
        flags={'--gas-transport-capacity-adapters','--gas-transport-capacity-source','--gas-transport-capacity-metadata','--operational-business-context'}
        for group in ALL_GROUPS:
            selected=[]
            run_checks(Path('/pg'),Path('/sdk'),Path('/browser'),group=group,
                run=lambda command,**options:selected.extend(flags.intersection(command)))
            self.assertEqual(set(selected),flags if group=='managed' else set())
            self.assertEqual(len(selected),len(flags) if group=='managed' else 0)

    def test_custody_native_upgrade_worker_and_both_browser_roles_are_required(self):
        helpers={f'tools/{name}.py' for name in (
            'check_gas_park_custody','check_gas_park_custody_upgrade',
            'check_gas_park_custody_worker','check_gas_park_custody_browser')}
        for group in ALL_GROUPS:
            selected=[]
            def run(command,**options):
                found=helpers.intersection(command)
                if not found:return
                helper=found.pop();selected.append(command)
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            expected = gas_helpers(group, helpers)
            self.assertEqual(len(selected), len(expected) + int(group == 'gas-browser'))
            self.assertEqual({part for command in selected for part in command} & helpers, expected)
            self.assertEqual(sum('--provider-only' in command for command in selected), int(group == 'gas-browser'))

    def test_custody_managed_boundaries_run_once_in_managed_partition(self):
        flags={'--gas-park-custody','--gas-park-custody-ticket','--gas-park-custody-evidence',
            '--gas-park-custody-actions','--gas-park-custody-effects','--gas-park-custody-handler',
            '--gas-park-custody-setup','--gas-park-custody-overview','--ticket-status-routing',
            '--cash-payment-status','--gas-instant-ingress','--lifecycle-context-ingress'}
        for group in ALL_GROUPS:
            selected=[]
            run_checks(Path('/pg'),Path('/dotnet'),Path('/browser'),group=group,
                run=lambda command,**options:selected.extend(flags.intersection(command)))
            self.assertEqual(set(selected),flags if group=='managed' else set())
            self.assertEqual(len(selected),len(flags) if group=='managed' else 0)

    def test_workspace_trade_ceiling_upgrade_runs_once_in_database_partition(self):
        for group in ALL_GROUPS:
            commands=[]
            run_checks(Path('/pg'),Path('/dotnet'),Path('/browser'),group=group,
                       run=lambda command,**options:commands.append(command))
            selected=[command for command in commands if 'tools/check_workspace_trade_ceiling.py' in command]
            self.assertEqual(len(selected),int(group=='database'))

    def test_published_integration_migration_identities_are_retained(self):
        migration = ROOT / 'db/migrations/0486_workspace_trade_ceiling.sql'
        self.assertEqual(hashlib.sha256(migration.read_bytes()).hexdigest(),
                         '51fff3f1ece7eafcce7c9b43786a3db3cdcf98f579b35da138a041d395bb29c9')
        option = ROOT / 'db/migrations/0487_assistant_option_ticket.sql'
        self.assertEqual(hashlib.sha256(option.read_bytes()).hexdigest(),
                         '519086a6552c1bf4daabc5e59c86f7a640571534a0f2d2a2ac1c4bb5626d36f0')

    def test_migration_chain_has_unique_contiguous_versions(self):
        migrations = sorted((ROOT / 'db/migrations').glob('*.sql'))
        versions = [int(migration.name.split('_', 1)[0]) for migration in migrations]
        self.assertEqual(versions, list(range(1, len(migrations) + 1)),
                         'The ordered migration chain must have one file per version.')

    def test_structured_power_storage_and_http_run_in_physical_partition(self):
        for group in ALL_GROUPS:
            commands=[]
            run_checks(Path('/pg'),Path('/dotnet'),Path('/browser'),group=group,run=lambda command,**options:commands.append(command))
            selected=[command for command in commands if OPERATING_FACILITIES.intersection(command) or '--structured-power-check' in command]
            self.assertEqual(len(selected),9 if group=='physical' else 0)
            browser=[command for command in selected if '--structured-power-check' in command]
            if browser:
                self.assertIn('--browser-check',browser[0])
                self.assertEqual(browser[0][browser[0].index('--browser')+1],'/browser')

    def test_inventory_access_runs_once_in_physical_partition(self):
        for group in ALL_GROUPS:
            commands=[]
            run_checks(Path('/pg'),Path('/dotnet'),Path('/browser'),group=group,run=lambda command,**options:commands.append(command))
            self.assertEqual(sum('--inventory-access-check' in command for command in commands),int(group=='physical'))

    def test_assistant_prompt_and_demand_checks_are_required(self):
        for group in ALL_GROUPS:
            commands = []
            run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group=group,
                       run=lambda command, **options: commands.append(command))
            self.assertEqual(sum('--assistant-prompts' in command for command in commands), int(group == 'managed'))
            workspace = [c for c in commands if '--assistant-workspace-check' in c]
            self.assertEqual(len(workspace), int(group == 'assistant'))
            if workspace:
                self.assertIn('--browser-check', workspace[0])
        preview = (ROOT / 'tools/run_preview.py').read_text()
        self.assertIn("migration.name in ('0339_assistant_installation_prompts.sql','0340_assistant_requested_context.sql')", preview)
        self.assertIn('check_assistant_prompt_upgrade(query,migration)', preview)

    def test_lightweight_groups_do_not_require_postgresql_installation(self):
        with tempfile.TemporaryDirectory(prefix='openetrm-ci-tools-') as temporary:
            root = Path(temporary)
            dotnet, browser = root / 'dotnet', root / 'browser'
            dotnet.touch()
            browser.touch()
            for group in ('repository', 'frontend', 'managed'):
                with self.subTest(group=group), \
                     patch.object(sys, 'argv', ['check_all.py', '--group', group, '--pg-bin', str(root / 'missing-pg'),
                                               '--dotnet', str(dotnet), '--browser', str(browser)]), \
                     patch.object(check_all.subprocess, 'check_output', return_value='v' + (ROOT / '.node-version').read_text().strip()), \
                     patch.object(check_all, 'run_checks') as selected:
                    self.assertEqual(check_all.main(), 0)
                    self.assertEqual(selected.call_args.kwargs['group'], group)
            for group in ('all', 'database', *GROUPS):
                with self.subTest(group=group), redirect_stderr(io.StringIO()), \
                     patch.object(sys, 'argv', ['check_all.py', '--group', group, '--pg-bin', str(root / 'missing-pg'),
                                               '--dotnet', str(dotnet), '--browser', str(browser)]), \
                     patch.object(check_all, 'run_checks') as selected:
                    with self.assertRaises(SystemExit) as failure:
                        check_all.main()
                    self.assertEqual(failure.exception.code, 2)
                    selected.assert_not_called()

    def test_balance_fee_native_upgrade_worker_and_browser_run_once_in_gas_jobs(self):
        expected = {f'tools/{name}.py' for name in (
            'check_gas_park_loan_balance_fee', 'check_gas_balance_fee_upgrade',
            'check_gas_balance_fee_worker', 'check_gas_balance_fee_browser')}
        for group in GROUPS:
            selected = []
            def run(command, **options):
                helpers = expected.intersection(command)
                if not helpers:
                    return
                helper = helpers.pop()
                selected.append(helper)
                self.assertEqual(command[command.index('--pg-bin') + 1], '/stock pg')
                self.assertEqual(options['env']['DOTNET'], '/selected sdk')
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet') + 1], '/selected sdk')
                    self.assertEqual(command[command.index('--browser') + 1], '/selected browser')
                    self.assertIn('--no-build', command)
            run_checks(Path('/stock pg'), Path('/selected sdk'), Path('/selected browser'),
                       group=group, run=run)
            self.assertEqual(set(selected), gas_helpers(group, expected))
            self.assertEqual(len(selected), len(gas_helpers(group, expected)))

    def test_park_loan_qualifiers_are_required_once_in_gas_jobs(self):
        expected = {'tools/check_gas_park_loan.py', 'tools/check_gas_park_loan_upgrade.py',
                    'tools/check_gas_park_loan_browser.py', 'tools/check_gas_park_loan_worker.py'}
        for group in GROUPS:
            commands = []
            run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group=group,
                       run=lambda command, **options: commands.append(command))
            observed = [part for command in commands for part in command if part in expected]
            self.assertEqual(set(observed), gas_helpers(group, expected))
            self.assertEqual(len(observed), len(gas_helpers(group, expected)))

    def test_current_storage_native_managed_and_browser_run_once_in_physical(self):
        expected=STORAGE_FACILITY
        for group in GROUPS:
            selected=[]
            def run(command,**options):
                self.assertNotIn('tools/check_storage_facility_upgrade.py',command)
                helpers=expected.intersection(command)
                if not helpers:return
                helper=helpers.pop();selected.append(helper)
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                if helper.endswith('_browser.py'):
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            self.assertEqual(set(selected),expected if group=='physical' else set())
            self.assertEqual(len(selected),len(expected) if group=='physical' else 0)

    def test_async_workbench_checks_are_required_in_workspace_partition(self):
        for group in ALL_GROUPS:
            commands = []
            run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group=group,
                       run=lambda command, **options: commands.append(command))
            self.assertEqual(sum('--async-reads' in command for command in commands), int(group == 'managed'))
            selected = [c for c in commands if '--async-workbench-check' in c]
            self.assertEqual(len(selected), 1 if group == 'workspace' else 0)
            if selected:
                self.assertIn('--browser-check', selected[0])
                self.assertEqual(selected[0][selected[0].index('--browser')+1], '/browser')

    def test_large_preview_queues_have_separate_required_partitions(self) -> None:
        previews = {}
        for group in GROUPS:
            commands = []
            run_checks(
                Path("/pg"),
                Path("/dotnet"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            previews[group] = [c for c in commands if "tools/run_preview.py" in c]
        self.assertLessEqual(
            max(map(len, previews.values())),
            12,
            "Long preview queues must be partitioned before they exceed CI limits",
        )
        for group, flags in (
            (
                "reference",
                (
                    "--price-authoring-check",
                    "--contract-dates-check",
                    "--custom-curves-check",
                ),
            ),
            ("physical", ("--crude-lifecycle-check", "--lng-cargo-check")),
            (
                "gas",
                ("--gas-billing-check", "--gas-in-term-check", "--gas-indexed-check"),
            ),
            (
                "risk",
                (
                    "--risk-jobs-check",
                    "--historical-risk-check",
                    "--factor-history-check",
                    "--custom-curves-startup-check",
                ),
            ),
        ):
            for flag in flags:
                self.assertEqual(
                    [
                        name
                        for name, commands in previews.items()
                        if any(flag in command for command in commands)
                    ],
                    [group],
                    flag,
                )

    def test_groups_that_start_the_regional_seed_build_it_first(self) -> None:
        starts = 0
        for group in ("all", *GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/dotnet"),
                Path("/browser"),
                group=group,
                run=lambda command, *, seen=commands, **_: seen.append(command),
            )
            seeded = [
                i
                for i, command in enumerate(commands)
                if any(flag.startswith("--regional-seed") for flag in command)
            ]
            starts += len(seeded)
            build = [
                i
                for i, command in enumerate(commands)
                if command[1:2] == ["build"]
                and "tools/OpenEtrm.Seed/OpenEtrm.Seed.csproj" in command
            ]
            with self.subTest(group=group):
                self.assertEqual(len(build), bool(seeded))
                self.assertTrue(all(build[0] < i for i in seeded))
        # The seed check and the three startup checks, once in "all" and once in their own group.
        self.assertEqual(starts, 8)

    def test_calendar_and_payment_contracts_and_populated_upgrade_cannot_be_omitted(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),run=lambda command,**options:commands.append(command))
        for flag in ('--calendar-policy','--payment-date-policy','--published-clock','--gas-ticket','--calendar-authoring'):
            self.assertEqual(sum(flag in command for command in commands),1)
        self.assertEqual(sum('tools/check_payment_day_upgrade.py' in command for command in commands),1)
        self.assertEqual(sum('tools/check_calendar_upgrade.py' in command for command in commands),1)
        self.assertEqual(sum('tools/check_side_calendar_policies.py' in command for command in commands),1)
        self.assertEqual(sum('--side-calendar-check' in command for command in commands),1)

    def setUp(self):
        self.enterContext(redirect_stdout(io.StringIO()))

    def test_gas_amendment_checks_run_once_with_selected_tools(self):
        expected=GAS_AMENDMENTS
        for group in GROUPS:
            selected=[]
            def run(command,**options):
                helpers=expected.intersection(command)
                if not helpers:return
                helper=helpers.pop();selected.append(helper)
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                if helper.endswith('browser.py'):
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            self.assertEqual(set(selected),gas_helpers(group,expected))
            self.assertEqual(len(selected),len(gas_helpers(group,expected)))

    def test_gas_amendments_have_a_required_separate_partition(self):
        self.assertIn('gas',GROUPS)

    def test_operator_value_workers_use_selected_resources_once_in_portfolio(self):
        expected={'tools/check_gas_operator_physical_value.py','tools/check_gas_operator_ordinary_value.py','tools/check_gas_known_cashout.py'}
        for group in GROUPS:
            selected=[]
            def run(command,**options):
                helpers=expected.intersection(command)
                if not helpers:return
                selected.append(helpers.pop())
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                self.assertIn('--no-build',command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            self.assertEqual(set(selected),expected if group=='portfolio' else set())
            self.assertEqual(len(selected),len(expected) if group=='portfolio' else 0)

    def test_frontend_widget_checks_use_the_explicit_browser_on_every_platform(self):
        frontend = []

        def run(command, **options):
            if command == ['npm', 'test', '--prefix', 'web']:
                frontend.append(options['env'].get('CHROME_BIN'))

        with patch.dict(os.environ, {'CHROME_BIN': '/an unrelated browser'}):
            run_checks(Path('/stock postgres/bin'), Path('/managed sdk/dotnet'),
                       Path('/selected browser executable'), group='frontend', run=run)
        self.assertEqual(frontend, ['/selected browser executable'])

    def test_physical_gas_workflow_is_qualified_in_gas_partition(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='gas',run=lambda command,**options:commands.append(command))
        gas=[c for c in commands if '--gas-daily-quantity-check' in c]
        self.assertEqual(len(gas),1)
        demo=[c for c in commands if '--gas-basis-demo-check' in c]
        self.assertEqual(len(demo),1)
        self.assertIn('--browser-check',demo[0])
        for argument in ('--facility-quantity-check','--gas-composition-check','--gas-setup-check','--browser-check','--browser'):
            self.assertIn(argument,gas[0])
        amendments=[c for c in commands if '--gas-amendments-check' in c]
        self.assertEqual(len(amendments),1)
        self.assertIn('--browser-check',amendments[0])
        self.assertIn('--browser',amendments[0])
        indexed=[c for c in commands if '--gas-indexed-check' in c]
        self.assertEqual(len(indexed),1)
        self.assertIn('--browser-check',indexed[0])
        self.assertIn('--browser',indexed[0])

    def test_publication_and_contract_authoring_are_qualified_in_reference_partition(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='reference',run=lambda command,**options:commands.append(command))
        selected=[c for c in commands if '--price-authoring-check' in c]
        self.assertEqual(len(selected),1)
        self.assertIn('--browser-check',selected[0])
        self.assertEqual(selected[0][selected[0].index('--browser')+1],'/browser executable')
        database=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='database',run=lambda command,**options:database.append(command))
        for helper in ('tools/check_price_publications.py','tools/check_contract_price_terms.py'):
            self.assertTrue(any(helper in command for command in database),helper)

    def test_lng_booking_upgrade_recovery_and_worker_checks_run_in_physical_partition(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='physical',run=lambda command,**options:commands.append(command))
        cargo=[c for c in commands if '--lng-cargo-check' in c]
        self.assertEqual(len(cargo),1)
        self.assertIn('--browser-check',cargo[0])
        self.assertEqual(cargo[0][cargo[0].index('--browser')+1],'/browser executable')

    def test_manual_gas_operations_and_billing_recovery_run_in_gas_partition(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='gas',run=lambda command,**options:commands.append(command))
        for flag in ('--gas-operations-check','--gas-billing-check'):
            selected=[command for command in commands if flag in command]
            self.assertEqual(len(selected),1)
            self.assertIn('--browser-check',selected[0])
            self.assertEqual(selected[0][selected[0].index('--browser')+1],'/browser executable')

    def test_physical_crude_lifecycle_and_recovery_are_qualified_in_physical_partition(self):
        commands=[]
        run_checks(Path('/stock postgres/bin'),Path('/managed sdk/dotnet'),Path('/browser executable'),group='physical',run=lambda command,**options:commands.append(command))
        crude=[c for c in commands if '--crude-lifecycle-check' in c]
        self.assertEqual(len(crude),1)
        self.assertIn('--browser-check',crude[0])
        self.assertIn('--browser',crude[0])

    def test_indexed_crude_upgrade_cash_and_browser_run_in_physical_partition(self):
        for group in ('all', *ALL_GROUPS):
            commands=[]
            run_checks(Path('/pg'),Path('/dotnet'),Path('/browser'),group=group,run=lambda command,**options:commands.append(command))
            selected=[command for command in commands if '--indexed-crude-check' in command]
            self.assertEqual(len(selected),1 if group in ('all','physical') else 0)
            if selected:
                self.assertIn('--browser-check',selected[0])
                self.assertEqual(selected[0][selected[0].index('--browser')+1],'/browser')

    def test_hosted_diagnostic_guards_run_once_with_the_selected_browser(self):
        for group in ('all', *ALL_GROUPS):
            calls=[]
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/pg'),Path('/sdk'),Path('/selected browser'),group=group,
                           run=lambda command,**options:calls.append((command,options)))
            guards=[(command,options) for command,options in calls if 'tests/browser/hosted-fence.test.mjs' in command]
            self.assertEqual(len(guards),1 if group in ('all','repository') else 0)
            if guards:
                command,options=guards[0]
                self.assertIn('tests/browser/hosted-benchmark.test.mjs',command)
                self.assertEqual(options['env']['CHROME_BIN'],'/selected browser')

    def test_exercise_right_checks_run_once_in_managed_and_all(self) -> None:
        sdk = Path("/selected sdk/dotnet")
        market = "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj"
        expected = [
            str(sdk),
            "run",
            "--no-build",
            "--project",
            market,
            "--",
            "--exercise-rights",
        ]
        for group in ("all", *ALL_GROUPS):
            with self.subTest(group=group):
                commands = []
                run_checks(
                    Path("/pg"),
                    sdk,
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
                selected = [
                    command for command in commands if "--exercise-rights" in command
                ]
                self.assertEqual(selected, [expected] if group in ('managed', 'all') else [])

    def test_cashout_upgrade_gates_populated_receipts_with_selected_tools(self):
        for group in ('all', *ALL_GROUPS):
            commands = []
            with redirect_stdout(io.StringIO()):
                run_checks(Path('/stock database/bin'), Path('/selected sdk/dotnet'), Path('/browser'),
                           group=group, run=lambda command, **options: commands.append(command))
            upgrades = [command for command in commands if 'tools/check_gas_cashout_upgrade.py' in command]
            self.assertEqual(upgrades, [[sys.executable, 'tools/check_gas_cashout_upgrade.py',
                '--pg-bin', '/stock database/bin', '--dotnet', '/selected sdk/dotnet']]
                if group in ('all', 'gas-native') else [], group)
            if upgrades:
                target = commands.index(upgrades[0])
                action = 'build' if group == 'gas-native' else 'run'
                self.assertTrue(any(command[:2] == ['/selected sdk/dotnet', action] and
                    'tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj' in command for command in commands[:target]), group)

    def test_execution_commission_checks_gate_business_native_and_upgrade_behaviour(
        self,
    ) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            managed = [
                command for command in commands if "--execution-commissions" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--execution-commissions",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            submissions = [
                command
                for command in commands
                if "--execution-broker-submissions" in command
            ]
            self.assertEqual(
                submissions,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--execution-broker-submissions",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            previews = [
                command
                for command in commands
                if "--execution-commissions-check" in command
            ]
            self.assertEqual(len(previews), int(group in ("all", "trading")), group)
            regressions = [
                command
                for command in commands
                if "tools/check_execution_commission_regressions.py" in command
            ]
            self.assertEqual(
                regressions,
                [
                    [
                        sys.executable,
                        "tools/check_execution_commission_regressions.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "trading")
                else [],
                group,
            )

    def test_schedule_pivot_business_and_adapter_checks_run_once_in_managed(
        self,
    ) -> None:
        expected = {
            "--schedule-pivot": "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
            "--schedule-pivots": "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        }
        for group in ("all", *ALL_GROUPS):
            commands = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            for flag, project in expected.items():
                selected = [command for command in commands if flag in command]
                self.assertEqual(
                    selected,
                    [["/sdk", "run", "--no-build", "--project", project, "--", flag]]
                    if group in ("all", "managed")
                    else [],
                    (group, flag),
                )

    def test_futures_option_checks_run_in_the_gate(self) -> None:
        commands = []
        run_checks(
            Path("/stock postgres/bin"),
            Path("/managed sdk/dotnet"),
            Path("/browser executable"),
            run=lambda command, **options: commands.append(command),
        )
        market = "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj"
        runs = [
            c
            for c in commands
            if "--project" in c and c[c.index("--project") + 1] == market
        ]
        self.assertEqual(
            [c[c.index("--project") + 2 :] for c in runs],
            [
                [],
                ["--", "--futures-options"],
                ["--", "--spread-options"],
                ["--", "--unit-reuse"],
                ["--", "--exercise-rights"],
                ["--", "--gas-swing"],
                ["--", "--vol-surface"],
                ["--", "--curve-shock-defaults"],
                ["--", "--vol-surface-definitions"],
                ["--", "--vol-surface-valuation"],
                ["--", "--vol-surface-shocks"],
                ["--", "--vol-surface-sticky-moneyness"],
                ["--", "--vol-surface-model-slice-vegas"],
                ["--", "--vol-surface-svi-arbitrage"],
                ["--", "--vol-surface-otc-coordinates"],
                ["--", "--curve-vol-term-structures"],
                ["--", "--gas-storage-extrinsic"],
                ["--", "--gas-storage-in-term"],
                ["--", "--gas-storage-facility-alloc"],
                ["--", "--gas-storage-owned-bridge"],
                ["--", "--thermal-toll-extrinsic"],
                ["--", "--battery-extrinsic"],
                ["--", "--calendar-policy"],
                ["--", "--payment-date-policy"],
                ["--", "--schedule-pivot"],
                ["--", "--fx-reporting"],
                ["--", "--regional"],
                ["--", "--hybrid-monte-carlo-risk"],
                ["--", "--execution-commissions"],
                ["--", "--exchange-connectors"],
                ["--", "--margin-adapters"],
                ["--", "--p48b-slab-codec"],
                ["--", "--iso-topology"],
                ["--", "--iso-ftr"],
                ["--", "--iso-ftr-slice3"],
                ["--", "--iso-virtuals"],
                *[
                    ["--", flag]
                    for flag in (
                        "--power-flat",
                        "--power-atc",
                        "--power-product-averages",
                        "--power-interval-quantities",
                        "--ppa-sides",
                    )
                ],
            ],
        )
        restores = [
            c
            for c in commands
            if "restore" in c and c[c.index("restore") + 1] == market
        ]
        self.assertEqual(len(restores), 1)

    def test_fx_and_regional_checks_run_in_gate(self) -> None:
        """Verify FX and regional managed, upgrade and HTTP preview checks run in their CI groups."""
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            upgrade = [
                c for c in commands if "tools/check_fx_and_regional_upgrade.py" in c
            ]
            self.assertEqual(
                upgrade,
                [
                    [
                        sys.executable,
                        "tools/check_fx_and_regional_upgrade.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            fixing = [
                c for c in commands if "tools/check_fx_cash_fixing_upgrade.py" in c
            ]
            self.assertEqual(
                fixing,
                [
                    [
                        sys.executable,
                        "tools/check_fx_cash_fixing_upgrade.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            correction = [
                c for c in commands if "tools/check_fx_fixing_correction_upgrade.py" in c
            ]
            self.assertEqual(
                correction,
                [
                    [
                        sys.executable,
                        "tools/check_fx_fixing_correction_upgrade.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            markets = [
                c
                for c in commands
                if "tools/check_power_location_market_upgrade.py" in c
            ]
            self.assertEqual(
                markets,
                [
                    [
                        sys.executable,
                        "tools/check_power_location_market_upgrade.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            http_fx = [c for c in commands if "--fx-workspace-check" in c]
            self.assertEqual(
                len(http_fx),
                1 if group in ("all", "portfolio") else 0,
                group,
            )
            # The FX markets page and a person's default reporting currency are checked in a browser with the
            # workspace's HTTP checks.
            self.assertTrue(all("--browser-check" in c for c in http_fx), group)

    def test_exchange_connectors_and_margin_adapters_run_once_in_managed(self) -> None:
        expected = [
            (
                "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                "--exchange-connectors",
            ),
            (
                "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                "--margin-adapters",
            ),
            (
                "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                "--exchange-connectors",
            ),
            (
                "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                "--margin-proxies",
            ),
        ]
        for group in ("all", *ALL_GROUPS):
            commands = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            for project, flag in expected:
                selected = [
                    command
                    for command in commands
                    if project in command and flag in command
                ]
                self.assertEqual(
                    selected,
                    [["/sdk", "run", "--no-build", "--project", project, "--", flag]]
                    if group in ("all", "managed")
                    else [],
                    (group, project, flag),
                )

    def test_native_margin_consumers_use_selected_sdk_in_lifecycle_partition(self):
        helpers={f'tools/check_futures_margin_{name}.py' for name in ('sources','adoption','projection_sources')}|{'tools/check_trading_business_date.py'}
        for group in ('lifecycle','trading','standard'):
            selected=[]
            def run(command,**options):
                if helpers.intersection(command):
                    self.assertEqual(options['env']['DOTNET'],'/selected sdk/dotnet')
                    selected.append(command)
            with patch.dict(os.environ,{'DOTNET':'/unrelated sdk/dotnet'}):
                run_checks(Path('/pg'),Path('/selected sdk/dotnet'),Path('/browser'),group=group,run=run)
            self.assertEqual({value for command in selected for value in command if value in helpers},helpers if group=='lifecycle' else set())
            self.assertEqual(len(selected),4 if group=='lifecycle' else 0)

    def test_native_lifecycle_consumers_run_once_in_lifecycle_with_the_selected_sdk(self):
        for group in ('lifecycle','trading','standard'):
            selected=[]
            def run(command,**options):
                if LIFECYCLE_NATIVE.intersection(command):
                    self.assertEqual(options['env']['DOTNET'],'/selected sdk/dotnet')
                    self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                    selected.append(command)
            with patch.dict(os.environ,{'DOTNET':'/unrelated sdk/dotnet'}):
                run_checks(Path('/stock pg'),Path('/selected sdk/dotnet'),Path('/browser'),group=group,run=run)
            actual=[value for command in selected for value in command if value in LIFECYCLE_NATIVE]
            self.assertEqual(set(actual),LIFECYCLE_NATIVE if group=='lifecycle' else set())
            self.assertEqual(len(actual),len(LIFECYCLE_NATIVE) if group=='lifecycle' else 0)

    def test_each_option_model_is_qualified_once_in_lifecycle_with_selected_tools(self):
        helper='tools/check_lifecycle_valuation_browser.py'
        for group in GROUPS:
            selected=[]
            def run(command,**options):
                if helper in command:
                    self.assertEqual(options['env']['DOTNET'],'/selected sdk')
                    selected.append(command)
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            self.assertEqual(len(selected),2 if group=='lifecycle' else 0)
            if selected:
                self.assertEqual({command[command.index('--kind')+1] for command in selected},{'physical','cash'})
                for command in selected:
                    self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)

    def test_normal_agent_settings_and_gas_approval_run_once_in_assistant_with_selected_tools(self):
        for group in ('assistant','standard','trading'):
            commands=[]
            run_checks(Path('/stock pg'),Path('/selected sdk'),Path('/selected browser'),group=group,
                run=lambda command,**options:commands.append(command))
            selected=[command for command in commands if 'tools/check_agent_operating_settings.py' in command]
            self.assertEqual(len(selected),1 if group=='assistant' else 0)
            for command in selected:
                self.assertEqual(command[command.index('--pg-bin')+1],'/stock pg')
                self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                self.assertIn('--no-build',command)

    def test_economic_workers_and_real_browsers_keep_selected_tools_and_partitions(self):
        browsers={'tools/check_gas_mixed_quantity_browser.py':'lifecycle','tools/check_lifecycle_browser.py':'lifecycle','tools/check_lifecycle_economic_browser.py':'portfolio'}
        for group in ('portfolio','lifecycle','trading','standard'):
            selected=[]
            def run(command,**options):
                if LIFECYCLE_PORTFOLIO.intersection(command):selected.append(command)
                for helper,partition in browsers.items():
                    if helper not in command:continue
                    self.assertEqual(group,partition)
                    self.assertEqual(command[command.index('--dotnet')+1],'/selected sdk')
                    self.assertEqual(command[command.index('--browser')+1],'/selected browser')
                    self.assertIn('--no-build',command)
                    self.assertEqual(options['env']['OPENETRM_CHECK_BROWSER'],'/selected browser')
            with patch.dict(os.environ,{'OPENETRM_CHECK_BROWSER':'/unrelated browser'}):
                run_checks(Path('/pg'),Path('/selected sdk'),Path('/selected browser'),group=group,run=run)
            actual=[value for command in selected for value in command if value in LIFECYCLE_PORTFOLIO]
            self.assertEqual(set(actual),LIFECYCLE_PORTFOLIO if group=='portfolio' else set())
            self.assertEqual(len(actual),len(LIFECYCLE_PORTFOLIO) if group=='portfolio' else 0)

    def test_every_executable_check_project_is_restored_and_run(self) -> None:
        expected = {
            str(project.relative_to(ROOT))
            for project in (ROOT / "tests").glob("*/*.csproj")
            if ET.parse(project).findtext(".//OutputType") == "Exe"
        }
        commands = []

        def run(command: list[str], **options: object) -> None:
            self.assertEqual(options["cwd"], ROOT)
            self.assertTrue(options["check"])
            self.assertFalse(options.get("shell", False))
            commands.append(command)

        run_checks(
            Path("/stock postgres/bin"),
            Path("/managed sdk/dotnet"),
            Path("/browser executable"),
            run=run,
        )
        restored = {c[c.index("restore") + 1] for c in commands if "restore" in c}
        executed = {c[c.index("--project") + 1] for c in commands if "--project" in c}
        self.assertEqual(
            restored,
            expected
            | {
                "src/OpenEtrm.Worker/OpenEtrm.Worker.csproj",
                "tools/OpenEtrm.Seed/OpenEtrm.Seed.csproj",
            },
        )
        self.assertEqual(executed, expected)
        schedule_commands = [
            c
            for c in commands
            if "--project" in c and "Api.Checks" in c[c.index("--project") + 1]
        ]
        self.assertEqual(
            [c[-2:] for c in schedule_commands],
            [
                ["--", flag]
                for flag in (
                    "--context-resolution",
                    "--read-references",
                    "--schedules",
                    "--schedule-pivots",
                    "--swap-lifecycle-schedule-api",
                    "--power-hedge",
                    "--async-reads",
                    "--assistant-prompts",
                    "--published-clock",
                    "--calendar-authoring",
                    "--gas-ticket",
                    "--gas-payment-split",
                    "--fx-reporting-selection",
                    "--crude-indexed-commands",
                    "--crude-parcels",
                    "--crude-parcel-costs",
                    "--lng-certified-commands",
                    "--curve-mark-editor",
                    "--historical-risk",
                    "--monte-carlo-risk",
                    "--risk-report-encoding",
                    "--position-adjustment",
                    "--execution-broker-submissions",
                    "--exchange-connectors",
                    "--margin-proxies",
                    "--vol-surface-close-sweeps",
                    "--vol-surface-sticky-moneyness",
                    "--vol-surface-model-slice-vegas",
                    "--vol-surface-svi-arbitrage",
                    "--vol-surface-otc-coordinates",
                    "--curve-vol-term-structures",
                    "--gas-storage-extrinsic",
                    "--gas-storage-draft",
                    "--thermal-toll-extrinsic",
                    "--battery-extrinsic",
                    "--programmatic-api",
                    "--p48b-slab-store",
                    "--p48ab-api",
                    "--iso-topology",
                    "--perspectives",
                    "--trade-changes",
                    "--document-scanner",
                    "--office-files",
                    "--iso-ftr",
                    "--close-risk",
                    "--automation",
                    "--live-calculation",
                    "--reference-intake",
                    "--issue-tracker",
                    "--preview-data",
                    "--side-observation-compatibility",
                    "--gas-park-custody",
                    "--gas-park-custody-ticket",
                    "--gas-park-custody-evidence",
                    "--gas-park-custody-actions",
                    "--gas-park-custody-effects",
                    "--gas-park-custody-handler",
                    "--gas-park-custody-setup",
                    "--gas-park-custody-overview",
                    "--ticket-status-routing",
                    "--cash-payment-status",
                    "--gas-instant-ingress",
                    "--lifecycle-context-ingress",
                    "--gas-transport-capacity-adapters",
                    "--gas-transport-capacity-source",
                    "--gas-transport-capacity-metadata",
                    "--operational-business-context",
                    "--gas-transport-route-adapters",
                    "--gas-transport-route-source",
                    "--gas-transport-route-metadata",
                    "--delivery-workbench",
                    "--delivery-nomination-batch",
                    "--gas-transport-financial-commands",
                    "--gas-transport-financial-source",
                    "--gas-transport-financial-ticket",
                    "--gas-transport-financial-positions",
                    "--gas-transport-financial-adapters",
                    "--gas-transport-financial-labels",
                    "--gas-transport-financial-setup",
                    "--point-trader-mark-identity",
                    "--point-trader-mark-inputs",
                    "--point-trader-mark-commands",
                    "--point-trader-mark-receipts",
                    "--lifecycle-actions",
                    "--economic-risk-contract",
                    "--lifecycle-schedule-contract",
                    "--gas-billing-operating",
                    "--gas-billing-enrollment",
                    "--gas-owned-setup",
                    "--shared-native-markets",
                    "--derivative-methods",
                    "--gas-accepted-order",
                    "--lifecycle-residual-currencies",
                    "--gas-operator-contract",
                )
            ],
        )
        self.assertTrue(
            any(
                "--historical-risk-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(
            any(
                "--monte-carlo-risk-check" in c
                and "--with-exchange" in c
                and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("--reference-import-check" in c for c in commands))
        self.assertTrue(
            any(
                "--live-calculation-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(
            any(
                "build" in c and "src/OpenEtrm.Worker/OpenEtrm.Worker.csproj" in c
                for c in commands
            )
        )
        self.assertTrue(
            any(
                "tools/check_database_login_boundaries.py" in c and "--no-build" in c
                for c in commands
            )
        )
        self.assertTrue(
            any("tools/check_automation.py" in c and "--dotnet" in c for c in commands)
        )
        self.assertIn(
            [
                "node",
                "--test",
                "tests/browser/owned-browser.test.mjs",
                "tests/browser/recalculations.test.mjs",
                "tests/browser/gas-ticket.test.mjs",
                "tests/browser/booking-release.test.mjs",
            ],
            commands,
        )
        self.assertTrue(
            any("--draft-check" in c and "--browser-check" in c for c in commands)
        )
        self.assertTrue(any("--execution-check" in c for c in commands))
        self.assertTrue(any("--power-actual-check" in c for c in commands))
        self.assertTrue(any("--power-booked-roll-check" in c for c in commands))
        self.assertTrue(any("--power-context-check" in c for c in commands))
        self.assertTrue(
            any(
                "--interval-series-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(
            any(
                "--interval-curves-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("--ppa-check" in c for c in commands))
        self.assertTrue(any("--settlement-quarter-check" in c for c in commands))
        self.assertTrue(any("specs/settlement" in c for c in commands))
        self.assertTrue(any("--close-risk-check" in c for c in commands))
        self.assertTrue(any("--close-risk-lease-check" in c for c in commands))
        self.assertTrue(
            any(
                "--ppa-bookings-check" in c and "--browser-check" in c for c in commands
            )
        )
        self.assertTrue(
            any(
                "--contract-dates-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("--swap-risk-holdings-check" in c for c in commands))
        self.assertTrue(
            any(
                "--side-observation-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(
            any("--pilot-close-check" in c and "--browser-check" in c for c in commands)
        )
        self.assertTrue(
            any(
                "--custom-curves-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("--connected-portfolio-check" in c for c in commands))
        self.assertTrue(
            any(
                "--market-dates-check" in c and "--browser-check" in c for c in commands
            )
        )
        self.assertTrue(
            any(
                "--valuation-status-check" in c and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("--desk-fields-check" in c for c in commands))
        self.assertTrue(
            any(
                "--jobs-check" in c
                and "--historical-pool-check" in c
                and "--browser-check" in c
                for c in commands
            )
        )
        self.assertTrue(any("tools/check_reference_editing.py" in c for c in commands))
        self.assertTrue(any("tools/check_power_integrity.py" in c for c in commands))
        self.assertTrue(
            any("--reference-check" in c and "--browser-check" in c for c in commands)
        )
        for command in commands:
            if "--pg-bin" in command:
                self.assertEqual(
                    command[command.index("--pg-bin") + 1], "/stock postgres/bin"
                )
        self.assertTrue(any("--browser-check" in command for command in commands))
        # Party race/revocation checks allocate their own disposable session pool.
        self.assertTrue(
            any(
                "--party-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        # So does page-assistant administration: the standard run already spends the whole session pool.
        self.assertTrue(
            any(
                "--assistant-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--assistant-workspace-check" in command
                and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--unit-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--exchange-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--risk-jobs-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--factor-history-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(
            any(
                "--parametric-risk-check" in command and "--browser-check" in command
                for command in commands
            )
        )
        self.assertTrue(any("mixed-gas" in command for command in commands))
        self.assertTrue(any('--hosted-check' in command and '--browser-check' in command for command in commands))

    def test_failed_browser_checks_stop_later_work_and_preserve_failure(self):
        commands = []

        def run(command, **options):
            commands.append(command)
            if '--browser-check' in command:
                raise subprocess.CalledProcessError(17, command)

        with self.assertRaises(subprocess.CalledProcessError) as failure:
            run_checks(Path('/postgres/bin'), Path('/sdk/dotnet'), Path('/browser'), run=run)
        self.assertEqual(failure.exception.returncode, 17)
        self.assertFalse(any('mixed-gas' in command for command in commands))

    def test_disabling_assertions_is_rejected_before_checks_start(self):
        with patch.dict(os.environ, {'PYTHONOPTIMIZE': '1'}):
            with self.assertRaisesRegex(ValueError, 'assertions'):
                run_checks(Path('/postgres/bin'), Path('/sdk/dotnet'), Path('/browser'),
                           run=lambda *args, **kwargs: self.fail('Started an unchecked run'))

    def test_ci_groups_cover_the_full_gate_and_prepare_each_fresh_checkout(self):
        def commands(group):
            result = []
            run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group=group,
                       run=lambda command, **options: result.append(tuple(command)))
            return result

        complete = commands('all')
        groups = {name: commands(name) for name in GROUPS}
        partitions = {name: commands(name) for name in ALL_GROUPS}
        self.assertTrue(set(complete).issubset(set().union(*(set(value) for value in partitions.values()))))
        # Shared behavior commands run once across the entire matrix, while
        # every isolated integration job builds the API, worker and web assets.
        for command in complete:
            if 'restore' in command or 'build' in command or 'ci' in command:
                continue
            self.assertEqual(sum(value.count(command) for value in partitions.values()), 1, command)
        for name, selected in groups.items():
            with self.subTest(group=name):
                self.assertIn(('npm', 'run', 'build', '--prefix', 'web'), selected)
                for project in ('tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj',
                                'src/OpenEtrm.Worker/OpenEtrm.Worker.csproj'):
                    self.assertIn(('/dotnet', 'restore', project, '--locked-mode'), selected)
                    self.assertIn(('/dotnet', 'build', project, '--no-restore'), selected)
                self.assertIn(('/dotnet', 'restore', 'tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj', '--locked-mode'), selected)
                first_integration = next(i for i, c in enumerate(selected) if '--pg-bin' in c)
                self.assertTrue(all('restore' not in c and 'build' not in c for c in selected[first_integration:]))
                self.assertFalse(any('unittest' in c or 'test' in c or 'run' in c and '--project' in c for c in selected))
        margin={f'tools/check_futures_margin_{part}.py' for part in ('sources','adoption','projection_sources')}|{'tools/check_trading_business_date.py'}
        def shared(command):
            return 'tools/run_preview.py' not in command and not (margin|LIFECYCLE_NATIVE|GAS_AMENDMENTS|LIFECYCLE_PORTFOLIO|OPTION_VALUE_APPS|AGENT_SETTINGS_BROWSER|STORAGE_FACILITY|TRANSPORT_CAPACITY|TRANSPORT_ROUTE|OPERATING_FACILITIES|POINT_TRADER_MARKS).intersection(command)
        previews = {name: [c for c in value if 'tools/run_preview.py' in c]
                    for name, value in groups.items()}
        owned = {name: [c for c in value if not shared(c)] for name, value in groups.items()}
        every_owned = [c for value in owned.values() for c in value]
        self.assertEqual(len(every_owned), len(set(every_owned)), 'owned suites run in exactly one group')
        self.assertTrue(all(owned.values()), 'every CI job must run an owned qualification suite')

        def group_of(flag):
            return next(name for name, value in previews.items() if any(flag in c for c in value))

        # The longest workflows each take a job of their own so that the
        # slowest single check, not a queue of them, sets the wall-clock time.
        for name, flag in (('recovery', '--close-risk-lease-check'),
                           ('settlement', '--scheduled-swap-check'),
                           ('exchange', '--exchange-check')):
            self.assertEqual(len(previews[name]), 1, name)
            self.assertIn(flag, previews[name][0])
        self.assertEqual(len(previews['standard']), 3)
        self.assertEqual(group_of('--curve-marks-check'), 'standard')
        mark_check=next(command for command in previews['standard'] if '--curve-marks-check' in command)
        self.assertEqual(mark_check[-3:], ('--browser-check', '--browser', '/browser'))
        self.assertEqual(previews['standard'][0][-3:], ('--browser-check', '--browser', '/browser'))
        self.assertFalse(any(flag.endswith('-check') and flag not in ('--check', '--browser-check')
                             for flag in previews['standard'][0]))
        self.assertEqual(group_of('--exchange-check'), 'exchange')
        self.assertFalse(any('--exchange-check' in command for command in previews['workspace']))
        self.assertEqual(group_of('--close-risk-check'), 'ppa')
        self.assertEqual(group_of('--assistant-check'), 'assistant')
        self.assertEqual(group_of('--risk-jobs-check'), 'risk')
        self.assertEqual(group_of('--factor-history-check'), 'risk')
        self.assertEqual(group_of('--parametric-risk-check'), 'risk')
        self.assertEqual(group_of('--hosted-check'), 'workspace')
        for flag in ('--draft-check', '--factor-swap-check', '--index-fixing-check',
                     '--side-observation-check', '--demo-instruments-check', '--close-out-drafts-check', '--unified-trading-check'):
            self.assertEqual(group_of(flag), 'trading', flag)
        for flag in ('--swap-risk-holdings-check', '--pilot-close-check', '--connected-portfolio-check',
                     '--valuation-status-check', '--desk-fields-check', '--exchange-intake-check'):
            self.assertEqual(group_of(flag), 'portfolio', flag)

    def test_branch_pushes_rely_on_their_pull_request_run(self) -> None:
        workflow = (ROOT / ".github/workflows/ci.yml").read_text()
        triggers = workflow.split("\non:\n", 1)[1].split("\n\n", 1)[0]
        self.assertEqual(
            triggers,
            "  push:\n    branches: [master]\n  pull_request:\n  merge_group:\n  workflow_dispatch:",
        )

    def test_failed_or_interrupted_group_never_claims_completion(self):
        for group in GROUPS:
            for failure in (subprocess.CalledProcessError(17, ['required']), KeyboardInterrupt()):
                with self.subTest(group=group, failure=type(failure).__name__):
                    output = io.StringIO()
                    def run(command, **options):
                        if '--pg-bin' in command:
                            raise failure
                    with redirect_stdout(output), self.assertRaises(type(failure)):
                        run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group=group, run=run)
                    self.assertNotIn('verification suites passed', output.getvalue())
                    self.assertNotIn(f'verification group {group} passed', output.getvalue())

    def test_unknown_group_is_rejected_before_running_anything(self):
        with self.assertRaisesRegex(ValueError, 'group'):
            run_checks(Path('/pg'), Path('/dotnet'), Path('/browser'), group='typo',
                       run=lambda *args, **kwargs: self.fail('Started an incomplete gate'))

    def test_hosted_gate_requires_every_group_and_rejects_non_success(self):
        workflow = (ROOT / '.github/workflows/ci.yml').read_text()
        self.assertIn('    needs: impact\n', workflow)
        self.assertIn('        group: ${{ fromJSON(needs.impact.outputs.groups) }}\n', workflow)
        aggregate = workflow.split('  checks:\n', 1)[1].split('  publish:\n', 1)[0]
        self.assertIn('    needs: [impact, verification]\n', aggregate)
        self.assertIn('    if: always()\n', aggregate)
        self.assertIn('IMPACT_RESULT: ${{ needs.impact.result }}', aggregate)
        self.assertIn('VERIFICATION_RESULT: ${{ needs.verification.result }}', aggregate)
        self.assertIn('QUEUE_VERIFIED: ${{ needs.impact.outputs.queue_verified }}', aggregate)
        # The step's block script, run the way Actions runs it (bash -e).
        block = aggregate.split('        run: |\n', 1)[1]
        command = ''.join(line[10:] + '\n' for line in block.splitlines() if line.startswith('          '))
        for impact in ('success', 'failure', 'cancelled', 'skipped', ''):
            for verification in ('success', 'failure', 'cancelled', 'skipped', ''):
                for queued in ('true', 'false', ''):
                    result = subprocess.run(['bash', '-e', '-c', command], env={**os.environ,
                        'IMPACT_RESULT': impact, 'VERIFICATION_RESULT': verification, 'QUEUE_VERIFIED': queued})
                    # Only a merge-queue-verified master push may pass with the matrix skipped.
                    expected = impact == 'success' and verification == ('skipped' if queued == 'true' else 'success')
                    self.assertEqual(result.returncode == 0, expected, (impact, verification, queued))
        publish = workflow.split('  publish:\n', 1)[1]
        self.assertIn('    needs: [impact, checks]\n', publish)
        # Publication follows the selection's own admission: the complete gate, or
        # a documentation push whose runtime inputs an earlier complete gate verified.
        self.assertIn("needs.impact.outputs.publish == 'true'", publish)
        self.assertNotIn('needs.impact.outputs.full', publish)
        self.assertIn("github.event_name == 'push' && github.ref == 'refs/heads/master'", publish)

    def test_impact_selection_only_reads_and_gives_pull_requests_no_token(self) -> None:
        workflow = (ROOT / ".github/workflows/ci.yml").read_text()
        impact = workflow.split("  impact:\n", 1)[1].split("  verification:\n", 1)[0]
        self.assertIn(
            "    permissions:\n      contents: read\n      actions: read\n", impact
        )
        self.assertIn("      publish: ${{ steps.plan.outputs.publish }}\n", impact)
        # A master push and a queued merge look up the runs that verified them.
        # Pull request code must never receive the token before it is queued.
        self.assertIn(
            "          GH_TOKEN: ${{ (github.event_name == 'push'"
            " || github.event_name == 'merge_group') && github.token || '' }}\n",
            impact,
        )
        self.assertEqual(impact.count("github.token"), 1)
        self.assertNotIn("write", impact)

    def assert_managed_and_database_checks(
        self, flag: str, projects: tuple[str, ...], helper: str
    ) -> None:
        expected = [
            [
                "/sdk",
                "run",
                "--no-build",
                "--project",
                f"tests/OpenEtrm.{name}.Checks/OpenEtrm.{name}.Checks.csproj",
                "--",
                flag,
            ]
            for name in projects
        ]
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            self.assertEqual(
                [c for c in commands if flag in c],
                expected if group in ("all", "managed") else [],
                group,
            )
            self.assertEqual(
                [c for c in commands if helper in c],
                [[sys.executable, helper, "--pg-bin", "/pg"]]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_unit_reuse_managed_and_upgrade_checks_run_in_gate(self) -> None:
        self.assert_managed_and_database_checks(
            "--unit-reuse", ("MarketData",), "tools/check_unit_reuse_upgrade.py"
        )

    def concurrent(
        self,
        group: str,
        jobs: int,
        run: Callable[..., object],
    ) -> list[Path]:
        roots: list[Path] = []
        lock = threading.Lock()

        def record_checkout(destination: Path) -> None:
            with lock:
                roots.append(destination)

        run_checks(
            Path("/pg"),
            Path("/dotnet"),
            Path("/browser"),
            group=group,
            jobs=jobs,
            run=run,
            checkout=record_checkout,
        )
        return roots

    def test_concurrent_lanes_prepare_private_checkouts_and_run_each_check_once(
        self,
    ) -> None:
        def prepares(command: tuple[str, ...]) -> bool:
            return "restore" in command or "build" in command or "ci" in command

        for group in ("frontend", "managed", "database", *GROUPS):
            with self.subTest(group=group), redirect_stdout(io.StringIO()):
                serial: list[tuple[str, ...]] = []
                run_checks(
                    Path("/pg"),
                    Path("/dotnet"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: serial.append(tuple(command)),
                )
                preparation = [command for command in serial if prepares(command)]
                checks = [command for command in serial if not prepares(command)]
                ran: dict[Path, list[tuple[str, ...]]] = {}
                lock = threading.Lock()

                def run(command: list[str], *, cwd: Path, **options: object) -> None:
                    with lock:
                        ran.setdefault(cwd, []).append(tuple(command))

                roots = self.concurrent(group, 3, run)
                if len(checks) == 1:
                    # A single check gains nothing from a copy and runs in place.
                    self.assertEqual((roots, ran), ([], {ROOT: serial}))
                    continue
                self.assertEqual(len(set(roots)), min(3, len(checks)))
                self.assertNotIn(ROOT, roots)
                self.assertLessEqual(set(ran), set(roots))
                for commands in ran.values():
                    # Every lane prepares its own checkout before its first check
                    # and keeps the gate's order among the checks it takes.
                    self.assertEqual(commands[: len(preparation)], preparation)
                    taken = commands[len(preparation) :]
                    self.assertEqual(
                        taken, [command for command in checks if command in taken]
                    )
                    if any("--no-build" in command for command in taken):
                        self.assertTrue(
                            any("build" in command for command in preparation),
                            f"Lane in {group} ran --no-build without build preparation.",
                        )
                    if any(
                        part
                        in (
                            "tools/check_monte_carlo_numerics.py",
                            "tools/check_gas_swing_unit_numerics.py",
                        )
                        for command in taken
                        for part in command
                    ):
                        self.assertIn(
                            (
                                "/dotnet",
                                "build",
                                "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                                "--no-restore",
                            ),
                            preparation,
                        )
                self.assertEqual(
                    sorted(
                        command
                        for commands in ran.values()
                        for command in commands[len(preparation) :]
                    ),
                    sorted(checks),
                )

    def test_concurrent_failure_starts_no_further_check_and_never_claims_completion(
        self,
    ) -> None:
        for raised in (
            subprocess.CalledProcessError(17, ["required"]),
            KeyboardInterrupt(),
        ):
            with self.subTest(raised=type(raised).__name__):
                started: list[list[str]] = []
                lock = threading.Lock()

                def run(command: list[str], **options: object) -> None:
                    if "--pg-bin" in command:
                        with lock:
                            started.append(command)
                        raise raised

                output = io.StringIO()
                with (
                    redirect_stdout(output),
                    self.assertRaises(type(raised)) as failure,
                ):
                    self.concurrent("lifecycle", 2, run)
                if isinstance(raised, subprocess.CalledProcessError):
                    self.assertIsInstance(
                        failure.exception, subprocess.CalledProcessError
                    )
                    assert isinstance(failure.exception, subprocess.CalledProcessError)
                    self.assertEqual(failure.exception.returncode, 17)
                self.assertLessEqual(len(started), 2)
                self.assertIn("FAIL ", output.getvalue())
                self.assertNotIn(
                    "verification group lifecycle passed", output.getvalue()
                )

    def test_concurrent_interrupt_takes_precedence_over_command_failure(self) -> None:
        ready = threading.Barrier(2, timeout=5)
        lock = threading.Lock()
        first_seen = False

        def run(command: list[str], **options: object) -> None:
            nonlocal first_seen
            if "--pg-bin" not in command:
                return
            ready.wait()
            with lock:
                is_first = not first_seen
                first_seen = True
            if is_first:
                raise subprocess.CalledProcessError(17, command)
            raise KeyboardInterrupt("cancelled")

        output = io.StringIO()
        with (
            redirect_stdout(output),
            self.assertRaises(KeyboardInterrupt),
        ):
            self.concurrent("lifecycle", 2, run)
        self.assertNotIn("verification group lifecycle passed", output.getvalue())

    def test_concurrent_checkout_failure_stops_group_without_claiming_completion(
        self,
    ) -> None:
        started: list[list[str]] = []
        lock = threading.Lock()

        def failing_checkout(destination: Path) -> None:
            raise RuntimeError(f"checkout failed for {destination.name}")

        def run(command: list[str], **options: object) -> None:
            with lock:
                started.append(command)

        output = io.StringIO()
        with (
            redirect_stdout(output),
            self.assertRaisesRegex(RuntimeError, "checkout failed"),
        ):
            run_checks(
                Path("/pg"),
                Path("/dotnet"),
                Path("/browser"),
                group="lifecycle",
                jobs=2,
                run=run,
                checkout=failing_checkout,
            )
        self.assertEqual(started, [])
        self.assertIn("FAIL checkout", output.getvalue())
        self.assertNotIn("verification group lifecycle passed", output.getvalue())

    def test_concurrent_checks_print_their_output_whole(self) -> None:
        def run(
            command: list[str],
            *,
            stdout: io.BufferedIOBase,
            stderr: int,
            **options: object,
        ) -> None:
            self.assertEqual(stderr, subprocess.STDOUT)
            stdout.writelines(
                [
                    f"first line of {' '.join(command)}\n".encode(),
                    f"second line of {' '.join(command)}".encode(),
                ]
            )

        output = io.StringIO()
        with redirect_stdout(output):
            self.concurrent("physical", 3, run)
        lines = [
            line
            for line in output.getvalue().splitlines()
            if not line.startswith("START ")
        ]
        headings = [
            index for index, line in enumerate(lines) if line.startswith("CHECK ")
        ]
        self.assertEqual(len(lines), 3 * len(headings) + 1)
        for index in headings:
            first, second = lines[index + 1 : index + 3]
            self.assertTrue(first.startswith("first line of "), first)
            self.assertEqual(second, first.replace("first", "second", 1))
        self.assertEqual(lines[-1], "Synthetic verification group physical passed.")

    def test_concurrency_is_explicit_and_defaults_to_one_checkout(self) -> None:
        with self.assertRaisesRegex(ValueError, "jobs"):
            run_checks(
                Path("/pg"),
                Path("/dotnet"),
                Path("/browser"),
                jobs=0,
                run=lambda *args, **kwargs: self.fail("Started an unchecked run"),
            )
        for disallowed in ("all", "repository"):
            with (
                self.subTest(disallowed=disallowed),
                self.assertRaisesRegex(ValueError, disallowed),
            ):
                run_checks(
                    Path("/pg"),
                    Path("/dotnet"),
                    Path("/browser"),
                    group=disallowed,
                    jobs=2,
                    run=lambda *args, **kwargs: self.fail(
                        f"Started concurrent run for {disallowed}"
                    ),
                    checkout=lambda root: self.fail(
                        f"Started lane checkout for {disallowed}: {root}"
                    ),
                )
        with tempfile.TemporaryDirectory(prefix="openetrm-ci-tools-") as temporary:
            root = Path(temporary)
            dotnet, browser = root / "dotnet", root / "browser"
            dotnet.touch()
            browser.touch()
            for extra, expected in (([], 1), (["--jobs", "3"], 3)):
                with (
                    self.subTest(extra=extra),
                    patch.object(
                        sys,
                        "argv",
                        [
                            "check_all.py",
                            "--group",
                            "managed",
                            "--pg-bin",
                            str(root / "missing-pg"),
                            "--dotnet",
                            str(dotnet),
                            "--browser",
                            str(browser),
                            *extra,
                        ],
                    ),
                    patch.object(
                        check_all.subprocess,
                        "check_output",
                        return_value="v" + (ROOT / ".node-version").read_text().strip(),
                    ),
                    patch.object(check_all, "run_checks") as selected,
                ):
                    self.assertEqual(check_all.main(), 0)
                    self.assertEqual(selected.call_args.kwargs["jobs"], expected)
        workflow = (ROOT / ".github/workflows/ci.yml").read_text()
        # Groups without a database queue keep one checkout; the others run two lanes.
        self.assertIn(
            "LANES: ${{ (matrix.group == 'repository' || matrix.group == 'frontend' || matrix.group == 'managed')"
            " && '1' || '2' }}\n",
            workflow,
        )
        self.assertIn(
            'tools/check_all.py --group "${{ matrix.group }}" --jobs "$LANES" \\\n',
            workflow,
        )

    def test_lane_checkout_copies_source_without_build_outputs_or_history(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory(prefix="openetrm-ci-tools-") as temporary:
            source, destination = Path(temporary) / "source", Path(temporary) / "lane"
            (source / "tools").mkdir(parents=True)
            (source / "web/dist").mkdir(parents=True)
            (source / ".gitignore").write_text("**/dist/\n")
            (source / "tools/tracked.py").write_text("tracked")
            (source / "tools/removed.py").write_text("removed")
            (source / "web/dist/bundle.js").write_text("built")
            git = [
                "git",
                "-c",
                "user.name=Synthetic",
                "-c",
                "user.email=synthetic@example.invalid",
            ]
            for command in (
                ["init", "-q"],
                ["add", "."],
                ["commit", "-q", "-m", "Synthetic source"],
            ):
                subprocess.run([*git, *command], cwd=source, check=True)
            (source / "tools/tracked.py").write_text("edited")
            (source / "tools/removed.py").unlink()
            (source / "tools/new.py").write_text("new")
            with patch.dict(
                os.environ,
                {"GIT_DIR": str(ROOT / ".git"), "GIT_WORK_TREE": str(ROOT)},
            ):
                check_all.copy_checkout(destination, source=source)
            copied = sorted(
                path.relative_to(destination).as_posix()
                for path in destination.rglob("*")
                if path.is_file()
            )
            self.assertEqual(copied, [".gitignore", "tools/new.py", "tools/tracked.py"])
            self.assertEqual((destination / "tools/tracked.py").read_text(), "edited")

    def test_physical_option_admission_probe_verifies_original_grant_and_waits_past_deadline(
        self,
    ) -> None:
        import physical_option_admission_fixture

        with tempfile.TemporaryDirectory(prefix="openetrm-admission-") as temporary:
            root = Path(temporary)
            packet = root / "packet.json"
            packet.write_text(
                '{"contextId":"ctx","at":"2026-12-07T00:00:00Z","tradeId":"t1","bindingId":"b1"}'
            )
            packet.with_suffix(".economic-worker.json").write_text(
                '{"engineVersion":"v1"}'
            )
            queries: list[str] = []
            remaining_values = iter(["12.0", "4.0"])
            original_until = "2026-12-07T00:01:00+00:00"
            minimum = (
                " IF source_until IS NULL OR history_until IS NULL OR NOT isfinite(source_until) OR NOT isfinite(history_until)\n"
                "  OR clock_timestamp()>=least(source_until,history_until)\n"
                " THEN RAISE EXCEPTION 'lifecycle_denied' USING ERRCODE='42501';END IF;"
            )
            probe_calls = 0

            def fake_query(sql: str) -> str:
                nonlocal probe_calls
                queries.append(sql)
                if "has_function_privilege" in sql or "principal_has_permission" in sql:
                    return "t"
                if (
                    "pg_get_functiondef" in sql
                    and "require_admitted_business_source" in sql
                ):
                    return "CREATE FUNCTION x() RETURNS void LANGUAGE plpgsql AS $$ BEGIN END $$;"
                if "pg_get_functiondef" in sql:
                    return f"CREATE FUNCTION y() RETURNS void LANGUAGE plpgsql AS $$ BEGIN {minimum} END $$;"
                if "CREATE TEMP SEQUENCE synthetic_source_calls" in sql:
                    probe_calls += 1
                    if probe_calls == 1:
                        raise RuntimeError("synthetic_read_was_accepted")
                    return ""
                if sql.startswith("SELECT extract(epoch FROM"):
                    return next(remaining_values)
                return ""

            with (
                redirect_stdout(io.StringIO()),
                patch.object(physical_option_admission_fixture.time, "sleep") as sleep,
            ):
                physical_option_admission_fixture.check(
                    fake_query,
                    {"catalogId": "cat"},
                    "worker_login",
                    packet,
                    {"tradeId": "f1", "optionInstrumentId": "o1"},
                    original_until,
                )
            sleep.assert_called_once_with(7.0)
            deadline_probe = next(
                sql for sql in queries if "capture_physical_valuation_read()" in sql
            )
            self.assertIn(
                f"IF (captured->>'authorityUntil')::timestamptz IS DISTINCT FROM '{original_until}'::timestamptz"
                " THEN RAISE EXCEPTION 'synthetic_original_grant_missed';END IF;",
                deadline_probe,
            )
            self.assertIn(
                f"PERFORM pg_sleep(greatest(extract(epoch FROM '{original_until}'::timestamptz-clock_timestamp()),0)+1);",
                deadline_probe,
            )

    def test_risk_definition_dynamics_upgrade_runs_in_database_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            upgrade = [
                command
                for command in commands
                if "tools/check_risk_definition_dynamics_upgrade.py" in command
            ]
            self.assertEqual(
                upgrade,
                [
                    [
                        sys.executable,
                        "tools/check_risk_definition_dynamics_upgrade.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_vol_surface_close_sweep_checks_run_in_gate(self) -> None:
        self.assert_managed_and_database_checks(
            "--vol-surface-close-sweeps",
            ("Api",),
            "tools/check_vol_surface_close_sweeps.py",
        )

    def test_vol_surface_sticky_moneyness_checks_run_in_gate(self) -> None:
        self.assert_managed_and_database_checks(
            "--vol-surface-sticky-moneyness",
            ("MarketData", "Api"),
            "tools/check_vol_surface_sticky_moneyness.py",
        )

    def test_vol_surface_model_slice_vegas_checks_run_in_gate(self) -> None:
        self.assert_managed_and_database_checks(
            "--vol-surface-model-slice-vegas",
            ("MarketData", "Api"),
            "tools/check_vol_surface_model_slice_vegas.py",
        )

    def test_curve_vol_term_structures_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command
                for command in commands
                if "--curve-vol-term-structures" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--curve-vol-term-structures",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--curve-vol-term-structures",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_curve_vol_term_structures.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_curve_vol_term_structures.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_vol_surface_svi_arbitrage_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command
                for command in commands
                if "--vol-surface-svi-arbitrage" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--vol-surface-svi-arbitrage",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--vol-surface-svi-arbitrage",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_vol_surface_svi_arbitrage.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_vol_surface_svi_arbitrage.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_vol_surface_otc_coordinates_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command
                for command in commands
                if "--vol-surface-otc-coordinates" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--vol-surface-otc-coordinates",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--vol-surface-otc-coordinates",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_vol_surface_otc_coordinates.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_vol_surface_otc_coordinates.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_client_separation_check_runs_in_database_group(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            expected = [
                sys.executable,
                "tools/check_client_separation.py",
                "--pg-bin",
                "/pg",
            ]
            self.assertEqual(
                commands.count(expected), int(group in ("all", "database")), group
            )

    def test_workspace_saves_check_runs_in_database_group(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            expected = [
                sys.executable,
                "tools/check_workspace_saves.py",
                "--pg-bin",
                "/pg",
            ]
            self.assertEqual(
                commands.count(expected), int(group in ("all", "database")), group
            )

    def test_iso_virtual_evidence_reads_check_runs_in_database_group(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [
                command
                for command in commands
                if "tools/check_iso_virtual_evidence_reads.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_iso_virtual_evidence_reads.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_vol_surface_revised_inputs_check_runs_in_database_group(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [
                command
                for command in commands
                if "tools/check_vol_surface_inputs_revised.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_vol_surface_inputs_revised.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_gas_storage_extrinsic_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command for command in commands if "--gas-storage-extrinsic" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--gas-storage-extrinsic",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--gas-storage-extrinsic",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_gas_storage_extrinsic.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_gas_storage_extrinsic.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            http = [
                command
                for command in commands
                if "--gas-storage-extrinsic-check" in command
            ]
            self.assertEqual(
                http,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--gas-storage-extrinsic-check",
                    ]
                ]
                if group in ("all", "gas")
                else [],
                group,
            )

    def test_thermal_toll_extrinsic_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command for command in commands if "--thermal-toll-extrinsic" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--thermal-toll-extrinsic",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--thermal-toll-extrinsic",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_thermal_toll_extrinsic.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_thermal_toll_extrinsic.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            http = [
                command
                for command in commands
                if "--thermal-toll-extrinsic-check" in command
            ]
            self.assertEqual(
                http,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--thermal-toll-extrinsic-check",
                    ]
                ]
                if group in ("all", "physical")
                else [],
                group,
            )

    def test_battery_extrinsic_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command for command in commands if "--battery-extrinsic" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--battery-extrinsic",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--battery-extrinsic",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_battery_extrinsic.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_battery_extrinsic.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )
            http = [
                command
                for command in commands
                if "--battery-extrinsic-check" in command
            ]
            self.assertEqual(
                http,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--battery-extrinsic-check",
                    ]
                ]
                if group in ("all", "physical")
                else [],
                group,
            )

    def test_single_pass_permission_dispatch_check_runs_in_gate(self):
        for group in ('all', *ALL_GROUPS):
            commands = []
            run_checks(Path('/pg'), Path('/sdk'), Path('/browser'), group=group,
                       run=lambda command, **options: commands.append(command))
            native = [command for command in commands if 'tools/check_permission_dispatch.py' in command]
            self.assertEqual(native, [[sys.executable, 'tools/check_permission_dispatch.py', '--pg-bin', '/pg']]
                if group in ('all', 'database') else [], group)

    def test_official_trade_ledger_check_runs_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [c for c in commands if "tools/check_trade_ledger.py" in c]
            expected = [
                [sys.executable, "tools/check_trade_ledger.py", "--pg-bin", "/pg"]
            ]
            self.assertEqual(
                native, expected if group in ("all", "database") else [], group
            )

    def test_observation_window_reads_check_runs_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [
                command
                for command in commands
                if "tools/check_observation_window_reads.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_observation_window_reads.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_close_visibility_scale_check_runs_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [
                command
                for command in commands
                if "tools/check_close_visibility_scale.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_close_visibility_scale.py",
                        "--pg-bin",
                        "/pg",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_bounded_trading_visibility_and_lifecycle_auth_check_runs_in_gate(
        self,
    ) -> None:
        for group in ("all", *ALL_GROUPS):
            commands = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            native = [
                command
                for command in commands
                if "tools/check_trading_visibility_and_lifecycle_auth.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_trading_visibility_and_lifecycle_auth.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_programmatic_api_v1_check_runs_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [
                command for command in commands if "--programmatic-api" in command
            ]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--programmatic-api",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_programmatic_api.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_programmatic_api.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_curve_grid_slabs_p48b_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            codec = [command for command in commands if "--p48b-slab-codec" in command]
            self.assertEqual(
                codec,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--p48b-slab-codec",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            store = [command for command in commands if "--p48b-slab-store" in command]
            self.assertEqual(
                store,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--p48b-slab-store",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_curve_grid_slabs.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_curve_grid_slabs.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_p48ab_binary64_and_slabs_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [command for command in commands if "--p48ab-api" in command]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--p48ab-api",
                    ]
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            native = [
                command
                for command in commands
                if "tools/check_binary64_receipts_and_slabs.py" in command
            ]
            self.assertEqual(
                native,
                [
                    [
                        sys.executable,
                        "tools/check_binary64_receipts_and_slabs.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                    ]
                ]
                if group in ("all", "database")
                else [],
                group,
            )

    def test_iso_topology_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [command for command in commands if "--iso-topology" in command]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--iso-topology",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--iso-topology",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            upgrade = [
                command
                for command in commands
                if "tools/check_iso_topology.py" in command
            ]
            self.assertEqual(
                upgrade,
                [[sys.executable, "tools/check_iso_topology.py", "--pg-bin", "/pg"]]
                if group in ("all", "database")
                else [],
                group,
            )
            preview = [
                command for command in commands if "--iso-topology-check" in command
            ]
            self.assertEqual(
                preview,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--iso-topology-check",
                    ]
                ]
                if group in ("all", "ppa")
                else [],
                group,
            )

    def test_iso_ftr_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [command for command in commands if "--iso-ftr" in command]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--iso-ftr",
                    ],
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                        "--",
                        "--iso-ftr",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            upgrade = [
                command for command in commands if "tools/check_iso_ftr.py" in command
            ]
            self.assertEqual(
                upgrade,
                [[sys.executable, "tools/check_iso_ftr.py", "--pg-bin", "/pg"]]
                if group in ("all", "database")
                else [],
                group,
            )
            preview = [command for command in commands if "--iso-ftr-check" in command]
            self.assertEqual(
                preview,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--iso-ftr-check",
                        "--browser-check",
                        "--browser",
                        "/browser",
                    ]
                ]
                if group in ("all", "ppa")
                else [],
                group,
            )

    def test_iso_ftr_slice3_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [command for command in commands if "--iso-ftr-slice3" in command]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--iso-ftr-slice3",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            upgrade = [
                command
                for command in commands
                if "tools/check_iso_ftr_slice3.py" in command
            ]
            self.assertEqual(
                upgrade,
                [[sys.executable, "tools/check_iso_ftr_slice3.py", "--pg-bin", "/pg"]]
                if group in ("all", "database")
                else [],
                group,
            )
            preview = [
                command for command in commands if "--iso-ftr-slice3-check" in command
            ]
            self.assertEqual(
                preview,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--iso-ftr-slice3-check",
                        "--browser-check",
                        "--browser",
                        "/browser",
                    ]
                ]
                if group in ("all", "ppa")
                else [],
                group,
            )

    def test_iso_virtuals_checks_run_in_gate(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            run_checks(
                Path("/pg"),
                Path("/sdk"),
                Path("/browser"),
                group=group,
                run=lambda command, **options: commands.append(command),
            )
            managed = [command for command in commands if "--iso-virtuals" in command]
            self.assertEqual(
                managed,
                [
                    [
                        "/sdk",
                        "run",
                        "--no-build",
                        "--project",
                        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
                        "--",
                        "--iso-virtuals",
                    ],
                ]
                if group in ("all", "managed")
                else [],
                group,
            )
            upgrade = [
                command
                for command in commands
                if "tools/check_iso_virtuals.py" in command
            ]
            self.assertEqual(
                upgrade,
                [[sys.executable, "tools/check_iso_virtuals.py", "--pg-bin", "/pg"]]
                if group in ("all", "database")
                else [],
                group,
            )
            preview = [
                command for command in commands if "--iso-virtuals-check" in command
            ]
            self.assertEqual(
                preview,
                [
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/pg",
                        "--dotnet",
                        "/sdk",
                        "--no-build",
                        "--check",
                        "--iso-virtuals-check",
                        "--browser-check",
                        "--browser",
                        "/browser",
                    ]
                ]
                if group in ("all", "ppa")
                else [],
                group,
            )

    def test_option_volatility_dynamics_previews_run_once_in_risk(self) -> None:
        for group in ("all", *ALL_GROUPS):
            commands: list[list[str]] = []
            with redirect_stdout(io.StringIO()):
                run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **options: commands.append(command),
                )
            for flag in ("--vol-surface-valuation-check", "--vol-dynamics-http-check"):
                with self.subTest(group=group, flag=flag):
                    self.assertEqual(
                        [command[-1] for command in commands if flag in command],
                        [flag] if group in ("all", "risk") else [],
                    )

    def test_volatility_dynamics_preview_runs_alone_on_the_standard_fixture(
        self,
    ) -> None:
        for extra, message in (
            (
                ["--gas-exercise-check"],
                "runs alone; run --gas-exercise-check separately",
            ),
            (
                ["--vol-surface-valuation-check"],
                "runs alone; run --vol-surface-valuation-check separately",
            ),
            (
                ["--physical-gas-check"],
                "runs alone; run --physical-gas-check separately",
            ),
            (["--example", "mixed-gas"], "requires the standard fixture"),
        ):
            with self.subTest(extra=extra):
                result = subprocess.run(
                    [
                        sys.executable,
                        "tools/run_preview.py",
                        "--pg-bin",
                        "/unused-pg",
                        "--dotnet",
                        "/unused-dotnet",
                        "--check",
                        "--vol-dynamics-http-check",
                        *extra,
                    ],
                    cwd=ROOT,
                    capture_output=True,
                    text=True,
                    check=False,
                )
                self.assertEqual(result.returncode, 2, result.stderr)
                self.assertIn(f"--vol-dynamics-http-check {message}", result.stderr)


if __name__ == "__main__":
    unittest.main()
