# Isolated two-policy baseline

Local SQL Server Express only. The source is `AmsPoloxi`; the only seed target is `AmsPoloxi_Golden`. This database is a development fixture, not an anonymized production backup. It contains selected organizational reference data and stable IDs. Restrict access accordingly.

From the repository root in PowerShell:

1. `./sql/golden/New-GoldenDatabase.ps1` creates a **new** schema-only target, refusing an existing database. Requires the Visual Studio DacFx installation specified in the script and `sqlcmd`.
2. `./sql/golden/Seed-Golden.ps1` runs the configuration import, fixture inserts, repository accounting SQL twice per event, trial balance capture and verification under rollback.
3. `./sql/golden/Seed-Golden.ps1 -Commit` repeats these checks and commits only on success. Neither command replaces populated data.
4. `sqlcmd -S 'localhost\SQLEXPRESS' -E -C -b -d AmsPoloxi_Golden -i sql/golden/Verify.sql` checks the committed baseline. Use `Inventory.sql` the same way for per-table counts. These checks describe the initial baseline, not later financial activity.

The two simulated placements use active carrier IDs, not verified carrier-product appointments. They use the eligible configured 100% producer rule, not an invented split. Source permissions and roles are retained for offline inspection; fixture users are disabled. No carrier communications, real signatures, payment evidence, bank transfers, or payouts are generated. The agency invoice is intentionally outstanding.

Do not connect normal application hosts or workers. Migration history is intentionally empty; normal startup migrations could introduce demo data. The scripts do not run the API or verify interactive workflows. Use a separately reviewed migration and identity plan before connecting any host. Keep this baseline intact; do not use the cleanup scripts against it.
