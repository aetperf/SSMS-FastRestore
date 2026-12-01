# SSMS FastRestore

**Website: https://aetperf.github.io/SSMS-FastRestore/**

An extension for SQL Server Management Studio that restores **tables** from SQL Server full and differential backups,
without restoring the database. Right-click a database or a table in Object Explorer, pick a backup, and the tables
come back next to the live ones, as new tables (`Orders_restore_20261116`): to compare, or to copy rows back.

The backups are read by **FastTransfer** (`backup_mssql` source, ArpeMSBackup ADBC driver) and loaded by the ArpeMSSQL
ADBC driver, with no SQL Server instance in between to restore into. FastTransfer and the ADBC drivers are
**commercial components, licensed separately and not included**. The extension itself is open source under the
Apache-2.0 license. Get a FastTransfer trial: https://arpe.io/get-trial?product=FastTransfer

Status: in development; preview releases first. See the [specification](docs/SPECIFICATION.md) (in French).

## Install

From the [releases](../../releases) (assemblies, engine and install script signed by Architecture & Performance; the
notes of each release say whether its `.vsix` package is signed too):

- **SSMS 22 / 21**: close SSMS, then open `FastRestore-<version>.vsix` (or run the `VSIXInstaller.exe` of SSMS, in
  `Common7\IDE`, with the file).
- **SSMS 20**: close SSMS 20, unzip `FastRestore-ssms20-<version>.zip` and run `.\install-ssms20.ps1` in it
  (administrator rights, asked through UAC); `-Uninstall` removes it.

Then set FastTransfer.exe and its license in **Tools › Options › FastRestore** (see [Configuration](#configuration)).
`SHA256SUMS` holds the SHA-256 of the files of each release.

## Two ways to restore

| | From a **database** | From a **table** |
|---|---|---|
| Object Explorer | right-click the database → **FastRestore Tables from Backups...** | right-click the table → **FastRestore Table from Backups...** |
| Tables | any of the tables **in the backup**, several at once, **dropped ones included** | that table |
| For | tables dropped by mistake, a set of tables, a whole schema | rows deleted or updated by mistake in one table |

The FastRestore entry is the first one of the context menu: of a table, of a database, and of the **Databases** folder
for backup files ([below](#restore-tables-from-backup-files)).

<p>
  <img src="docs/images/menu-table.png" alt="The context menu of a table, FastRestore Table from Backups... first" width="32%">
  <img src="docs/images/menu-database.png" alt="The context menu of a database, FastRestore Tables from Backups... first" width="32%">
  <img src="docs/images/menu-databases-folder.png" alt="The context menu of the Databases folder, FastRestore Tables from BackupSet... first" width="32%">
</p>

Both start with the same step: a calendar of the backups recorded in `msdb`. A day with a restore point that can be
read is marked in green (■ a full backup, ● a differential with its full). On the right, every backup of the day:
the grey ones cannot be read, with the reason (file overwritten by a later backup, missing, on tape or URL...).
The most recent restorable point is selected.

![Choosing the restore point](docs/images/table-1-point.png)

Under the calendar, a **time line** of the day shows its backups from 0 h to 24 h; a click picks the nearest one.
Tick **Apply log backups** to see the log backups of the database too (▲, one tick per `.trn` on the time line) and
to choose the end of one: the table is then read from the full or differential backup before it and the log backups
that follow, applied in order. A log backup is grey when the chain to it is broken (a log backup missing or
overwritten in between), or when its file also holds a later log backup (log backups appended to one file: the last
one of the file can be chosen). This needs **FastTransfer 1.1.5 or later** (ArpeMSBackup driver 0.8.1, which replays
the log on the pages it reads); with an older one the box is greyed. It is off by default: without it, nothing
changes. The driver refuses by name what it cannot read as of the end of a log backup, a table changed by a
transaction still open there for instance: choose a later log backup, or a full or differential one. A point inside
a log backup (a time of your choice) is not offered.

In the video, most of `dbo.orders` was deleted by mistake just after the log backup of 22:01: that log backup is
chosen, and the table comes back as it was then. Back in SSMS: the restored table in the refreshed list, its first
rows, then both tables counted: 2,157 orders left in `dbo.orders`, 251,050 in the restored one.

![Restoring a table as of the end of a log backup](docs/images/logs-restore.gif)

![The log backups of the day, Apply log backups ticked](docs/images/logs-1-point.png)

### Restore several tables, or dropped tables

In a minute: `nation`, `region` and `part` of `tpch_100`, from its last differential backup, into the schema
`restore`, `part` as a clustered columnstore. From the context menu of the database in Object Explorer; then, back
in SSMS, the restored tables appear in the list, a count of the 20,000,000 rows of `part`, and the Disk Usage by Top
Tables report.

![Restoring three tables from a database](docs/images/database-restore.gif)

**1. Pick the tables.** The grid lists the tables **found in the backup**, with their rows and sizes as recorded in
it. A table dropped since the backup is listed like the others, and its structure comes from the backup. A table
that cannot be restored (for example a `json` column) is marked with the reason. Below, the columns of the selected
table. **Restore to Database...** turns blue as soon as a table is picked.

![The tables of the backup](docs/images/database-1-tables.png)

The ☰ button of the backup card unfolds the files read, the full (here in 6 files) then the differential, each with
its size, and the database files the backup holds.

![The backup files](docs/images/database-0-files.png)

**2. Choose where they go.** By default the tables go into the same database and the same schema, with the suffix
`_restore_{yyyyMMdd}` (the tokens are replaced by the date of the backup). Everything can be changed, for all the
tables at once in the blue zone or table by table in the grid:

- instance and database (another instance is reached with Windows authentication), schema; the suffix may be empty in
  another database or another schema, never onto the source table itself;
- filegroup, compression (None, ROW, PAGE, or a clustered **Columnstore** index created before the load);
- batch size (rows per bulk insert sub-batch), and how many tables are restored in parallel.

The status column tells whether each name is free. **Only a table restored earlier by FastRestore can be overwritten**
(Overwrite): before the restore, a window lists the tables that will be dropped and recreated, with a red button to
go on. FastRestore never drops a table it did not create.

![Naming and storage of the restored tables](docs/images/database-2-targets.png)

**3. Restore.** One progress bar per table and an overall one; **Log** opens the FastTransfer log of a table (opened
by itself when a table fails); **Cancel all** stops the tables still running. **Back** returns to the names, to
restore some tables again.

![The tables restored](docs/images/database-3-done.png)

### Restore tables from backup files

A backup of another server, copied here, or one that msdb does not record: right-click **Databases** →
**FastRestore Tables from BackupSet...**, then **Add...** the files, as in SSMS's *Select backup devices*: the full
backup (every stripe) and its differential if any. **Read the files** lists the backup sets in them (the first read
indexes them); when they hold several databases, choose one. Then the same steps: its restore points, its tables,
where to restore them.

In a minute: the 7 files of `tpch_100` (its full in 6 stripes and a differential), its last differential, and
`nation`, `region` and `customer` into the schema `restore`.

![Restoring tables from backup files](docs/images/backupset-restore.gif)

The restore points are those of the files, in the same calendar as for a database. On the backup card, the size of the
full and of the differential is that of their files, and whether they are compressed is read in the files themselves.

![The restore points of the files](docs/images/backupset-2-point.png)

The files are picked in the Windows file dialog, or on the disks of the SQL Server, as SSMS's *Locate Backup File*
does (option **Backup file browser**). Either way FastTransfer reads them from this machine: their paths must be
valid here. This needs the ArpeMSBackup driver 0.7.0 or later, bundled with FastTransfer.

### Restore one table

In half a minute, from a right-click on the table in Object Explorer: `dbo.supplier` of `tpch_100`, from its last
differential backup, into the schema `restore`.

![Restoring one table](docs/images/table-restore.gif)

**1. Pick the restore point** (the calendar above).

**2. Choose the restored table.** The same choices as above, for this table: instance, database, schema, suffix,
filegroup, compression, batch size. A table restored earlier by FastRestore can be overwritten, after a confirmation.

![The restored table](docs/images/table-2-target.png)

**3. Check the summary.** The columns of the table in the backup, the `CREATE TABLE` (DDL tab) and the FastTransfer
command (secrets masked). **Copy as script** copies them, to run them yourself.

![Summary before the restore](docs/images/table-3-summary.png)

**4. Restore.** The log follows the transfer, **Cancel the restore** stops it, **Open the FastTransfer log** opens the
whole log.

![The table restored](docs/images/table-4-done.png)

### What is restored

- A **new table**, never the live one: `<schema>.<table><suffix>`, in the database you chose. It carries the
  extended property `FastRestore.Source` (the backup it comes from), which is what allows it to be overwritten later.
- The **columns of the backup**, with their types and nullability; the computed columns that are not persisted, with
  their definition read from the backup (so also for a dropped table).
- The **rows** of the backup, as of the end of the full or differential backup chosen. By default log backups are not applied,
  even when the files hold some: with FastTransfer 1.1.4 or later, FastRestore tells the backup driver so
  (`adbc.arpemsbackup.restore_log=false`), and log backups among the files you pick are left out. With **Apply log
  backups** (FastTransfer 1.1.5 or later) and the end of a log backup chosen, the driver applies them
  (`restore_log=true`), and FastRestore checks that the log was applied up to that log backup, no further.
- **Not** restored: the indexes other than the columnstore you may choose, constraints (keys, foreign keys, checks,
  defaults), triggers and permissions.

## Requirements

- **SSMS 22 or 21** (64-bit), or **SSMS 20** (32-bit, its own build: see below).
- **FastTransfer 1.1.0** or later, signed by Architecture & Performance, with a license that holds the ARPE ADBC
  driver block. It must bundle **ArpeMSBackup 0.4.0** or later (to list the tables of a backup) and **ArpeMSSQL 0.8.3**
  or later (to load a column that holds only NULLs). A release is a single `FastTransfer.exe` with the drivers inside:
  FastRestore takes the backup driver out of it, into `%LOCALAPPDATA%\FastRestore\drivers`. The first restore after
  installing FastTransfer is slower: FastTransfer unpacks itself into `%TEMP%\.net` the first time it runs.
- Full and differential backups **on disk**, recorded in the `msdb` of the server of the Object Explorer node. SSMS
  runs on the SQL Server machine: FastTransfer reads the backup files from there, at the paths recorded in `msdb`
  (UNC paths work from anywhere).
- Windows authentication to the target instance.

## Configuration

**Tools › Options › FastRestore** (in SSMS 22, right in its options; in SSMS 20, the **General** page):

| Option | Default |
|---|---|
| FastTransfer.exe | `%FASTTRANSFER_HOME%\FastTransfer.exe` (`FASTTRANSFER_HOME` is the folder), then `C:\Program Files\FastTransfer\FastTransfer.exe` |
| License file | `FastTransfer.lic` next to FastTransfer.exe |
| Allow an unsigned FastTransfer | off; turn it on only for a development build of FastTransfer |
| Indexing of compressed backups | **FastIndex**: the first read of a compressed full backup decompresses only the page headers that name each extent (about 12 times less processor, which leaves it to the SQL Server of the machine); **FullRead**: every page header is read, every block decompressed whole |
| Backup file browser | **Windows explorer**: the Windows file dialog, on this machine; **SQL Server disks**: the drives and folders of the SQL Server, read through its connection (sys.dm_os_enumerate_filesystem, else xp_dirtree) |

The indexing option needs the ArpeMSBackup driver 0.6.0 or later, bundled with FastTransfer; FastRestore gives it to its engine and to
FastTransfer (`ARPEMSBACKUP_INDEX_READ=full` for FullRead), so both use the same index of the backup. An older driver reads every page
header whatever the option.

FastTransfer.exe must be signed by **Architecture & Performance** (the organization of the certificate, exactly): a
FastTransfer signed by anyone else is refused, even with unsigned builds allowed.

Without a usable FastTransfer or license, the wizards open on a single screen that says what is missing, with a link
to a trial license. The **Output** window has a **FastRestore** pane with the extension's log; the FastTransfer logs
go to `%LOCALAPPDATA%\FastRestore\logs`.

## Build and install (local, unsigned)

Requirements: Visual Studio 2022/2026 or the VS Build Tools (MSBuild) and the .NET 10 SDK. SSMS is **not** needed
to build: the extension reaches the SSMS members it uses by reflection (`src/FastRestore.Core/SsmsContract.cs`).
With SSMS installed, the **contract tests** check those members against it (or against the `Common7\IDE` directory
given in `FASTRESTORE_SSMS_IDE`); without SSMS they are skipped. Run them after each SSMS update.

```powershell
.\scripts\build.ps1                 # builds both generations, runs the unit tests
.\scripts\install-local.ps1         # SSMS 22: installs artifacts\FastRestore.Vsix.vsix (close SSMS first)
.\scripts\install-ssms20.ps1        # SSMS 20: copies artifacts\ssms20\FastRestore into its Extensions folder
                                    #          (administrator rights, asked through UAC; close SSMS 20 first)
```

`-Uninstall` removes the extension with either install script.

Tests outside SSMS, both need a desktop session:

- `.\scripts\ui-smoke.ps1` opens both wizards with a simulated backend, walks every step and saves screenshots in
  `artifacts\ui-smoke`: light and dark (SSMS 22 build), blue (SSMS 20 build). Run it after any UI change.
- `.\scripts\ui-live.ps1 -FastTransfer <FastTransfer.exe> -License <FastTransfer.lic>` restores real AdventureWorks
  tables on a test instance through the extension's backend.
- `.\scripts\ui-demo.ps1 -FastTransfer <FastTransfer.exe> -License <FastTransfer.lic>` records the three videos and
  the screenshots of this page on `tpch_100` (with SSMS 22 open on the instance, real mouse input for about three
  minutes: do not touch the mouse).

## Releases

`.github/workflows/release.yml` builds, signs our assemblies, engine and install script (SSL.com eSigner, the
certificate of Architecture & Performance) and publishes a GitHub release for each tag:

- `vX.Y.Z-rcN`: a preview release, from a commit of `main`;
- `vX.Y.Z`: a release, from a commit of the `release` branch only (`main` is merged into it by pull request).

## Contributing

Issues and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md) (build, tests, CI in your fork, a longer
FastTransfer trial for development) and the [Code of Conduct](CODE_OF_CONDUCT.md), which welcomes AI-assisted
contributions that are tested and understood by their author. Security issues: [SECURITY.md](SECURITY.md).

## License

Apache-2.0. FastTransfer and the ARPE ADBC drivers are commercial products of [arpe.io](https://arpe.io).
