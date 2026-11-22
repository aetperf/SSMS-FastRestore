# SSMS FastRestore

An extension for SQL Server Management Studio 22 (then 21) that restores **single tables** from SQL Server full and
differential backups, without restoring the database: right-click a table or a database in Object Explorer, pick a
day, and the table comes back as `<table>_restore_<yyyyMMdd>`.

The backups are read by **FastTransfer** (`backup_mssql` source, ArpeMSBackup ADBC driver). FastTransfer and the
ADBC drivers are **commercial components, licensed separately and not included**. The extension itself is open
source under the Apache-2.0 licence. Get a FastTransfer trial: https://arpe.io/get-trial?product=FastTransfer

Status: **prototype J0** (Object Explorer integration). See the [specification](docs/SPECIFICATION.md) (in French).

## Build (local, unsigned)

Requirements: Visual Studio 2022/2026 or the VS Build Tools (MSBuild) and the .NET 10 SDK. SSMS is **not** needed
to build: the extension reaches the SSMS members it uses by reflection (`src/FastRestore.Core/SsmsContract.cs`).
With SSMS 22 installed, the **contract tests** check those members against it (or against the `Common7\IDE`
directory given in `FASTRESTORE_SSMS_IDE`); without SSMS they are skipped. Run them after each SSMS update.

```powershell
.\scripts\build.ps1                 # builds, runs the unit tests, writes artifacts\FastRestore.Vsix.vsix
.\scripts\install-local.ps1         # installs into SSMS 22 (close SSMS first)
.\scripts\install-local.ps1 -Uninstall
```

`.\scripts\ui-smoke.ps1` opens both wizards outside SSMS with a simulated backend, walks every step and saves light and
dark screenshots in `artifacts\ui-smoke` (needs a desktop session; run it after any UI change).

Then in SSMS: right-click a table in Object Explorer → **FastRestore** → **Restore table from backup...**, or a
database → **Restore tables from backup...** (the tables of the backup, several restored at once). The
**Output** window has a **FastRestore** pane with the extension's log; FastTransfer logs go to
`%LOCALAPPDATA%\FastRestore\logs`.

## Configuration

**Tools › Options › FastRestore › General**:

| Option | Default |
|---|---|
| FastTransfer.exe | `%FASTTRANSFER_HOME%\FastTransfer.exe`, then `C:\Program Files\FastTransfer\FastTransfer.exe` |
| Licence file | `FastTransfer.lic` next to FastTransfer.exe (it must hold the ARPE ADBC DRIVER block) |
| ArpeMSBackup driver (catalog) | the driver bundled with FastTransfer; set `arpemsbackup_adbc_driver.dll` 0.4.0+ to list the tables of a backup while FastTransfer bundles an older one |
| Allow an unsigned FastTransfer | off; turn it on only for a development build of FastTransfer |
| Expected publisher | empty; when set, the signer of FastTransfer.exe must contain it |

Version 1 restores tables (one from a table node, several from a database node, dropped ones included), with Windows
authentication, from full and differential disk backups recorded in the local server's msdb.
