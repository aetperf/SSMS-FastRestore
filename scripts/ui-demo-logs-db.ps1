<#
.SYNOPSIS
  Builds the database of the "Apply log backups" video (ui-demo.ps1 -Only logs). Only on a test instance.

.DESCRIPTION
  Creates the database sales (dbo.customers, dbo.orders with 250,000 rows, the schema restore) in the FULL recovery
  model, takes a full backup, then a log backup every -IntervalSeconds with 150 new orders in each. After log backup
  -MistakeAfter, every order before today is deleted, as a DELETE with the wrong WHERE would: the next log backup
  holds it. The video restores dbo.orders as of the last log backup before that.
  The log backups are real ones, taken as time passes: the script runs for Logs x IntervalSeconds (36 minutes by
  default), and the time line of the video shows them that far apart. Do not let it run over midnight (the video
  shows one day).
  Backups: <Folder>\FULL\<database>_FULL_<date>_<time>.bak and <Folder>\LOG\<database>_LOG_<date>_<time>.trn; the
  SQL Server service account must be able to write there, and this machine to read them.

.EXAMPLE
  .\scripts\ui-demo-logs-db.ps1
  .\scripts\ui-demo-logs-db.ps1 -Force -Logs 20 -MistakeAfter 14 -IntervalSeconds 900
#>
param(
    [string] $Server = 'localhost\SS2025',
    # The video (DemoLogs.cs) reads the database sales; another name is for trying the script.
    [string] $Database = 'sales',
    [string] $Folder = "C:\MSBAKTEST\$Database",
    [int] $Logs = 12,
    [int] $MistakeAfter = 7,
    [int] $IntervalSeconds = 180,
    # Drops the database when the instance already has one of that name.
    [switch] $Force
)
$ErrorActionPreference = 'Stop'
if ($Database -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { throw 'Database: letters, digits and _ only.' }
if ($MistakeAfter -lt 1 -or $MistakeAfter -ge $Logs) { throw 'MistakeAfter must be between 1 and Logs - 1.' }

function Invoke-Sql([string] $Query, [string] $In = 'master') {
    $output = sqlcmd -S $Server -E -b -h -1 -W -d $In -Q $Query
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed ($Query): $output" }
    $output
}

$exists = (Invoke-Sql "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name = '$Database';" | Select-Object -First 1).Trim()
if ($exists -ne '0') {
    if (-not $Force) { throw "The instance $Server already has a database ${Database}: -Force drops it and builds it again." }
    Invoke-Sql "ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Database];" | Out-Null
}

New-Item -ItemType Directory -Force (Join-Path $Folder 'FULL'), (Join-Path $Folder 'LOG') | Out-Null
Invoke-Sql "CREATE DATABASE [$Database]; ALTER DATABASE [$Database] SET RECOVERY FULL;" | Out-Null
Invoke-Sql @"
SET NOCOUNT ON;
CREATE TABLE dbo.customers (customer_id int NOT NULL PRIMARY KEY, name varchar(40) NOT NULL, country char(2) NOT NULL);
CREATE TABLE dbo.orders (order_id int IDENTITY(1,1) NOT NULL PRIMARY KEY, customer_id int NOT NULL, order_date date NOT NULL,
    status varchar(10) NOT NULL, amount decimal(10,2) NOT NULL, comment varchar(60) NULL);
WITH n AS (SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT dbo.customers SELECT i, CONCAT('Customer ', RIGHT(CONCAT('0000', i), 5)), CHOOSE(i % 6 + 1, 'FR', 'DE', 'ES', 'IT', 'BE', 'NL') FROM n;
WITH n AS (SELECT TOP (250000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c)
INSERT dbo.orders (customer_id, order_date, status, amount, comment)
SELECT i % 2000 + 1, DATEADD(day, -(i % 700) - 1, CAST(GETDATE() AS date)), CHOOSE(i % 4 + 1, 'shipped', 'shipped', 'invoiced', 'open'), CAST(10 + (i * 37 % 99000) / 100.0 AS decimal(10,2)),
       CASE WHEN i % 5 = 0 THEN CONCAT('order of customer ', i % 2000 + 1) END
FROM n;
EXEC('CREATE SCHEMA [restore]');
"@ $Database | Out-Null

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
Invoke-Sql "BACKUP DATABASE [$Database] TO DISK = '$Folder\FULL\${Database}_FULL_$stamp.bak' WITH INIT, COMPRESSION, CHECKSUM;" | Out-Null
Write-Host "$(Get-Date -Format 'HH:mm:ss') full backup; $Logs log backups to come, one every $IntervalSeconds s"

for ($i = 1; $i -le $Logs; $i++) {
    Start-Sleep -Seconds $IntervalSeconds
    Invoke-Sql "SET NOCOUNT ON; INSERT dbo.orders (customer_id, order_date, status, amount) SELECT TOP (150) ABS(CHECKSUM(NEWID())) % 2000 + 1, CAST(GETDATE() AS date), 'open', CAST(10 + ABS(CHECKSUM(NEWID())) % 90000 / 100.0 AS decimal(10,2)) FROM sys.all_objects;" $Database | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    Invoke-Sql "BACKUP LOG [$Database] TO DISK = '$Folder\LOG\${Database}_LOG_$stamp.trn' WITH INIT, COMPRESSION, CHECKSUM;" | Out-Null
    Write-Host "$(Get-Date -Format 'HH:mm:ss') log backup $i of $Logs"
    if ($i -eq $MistakeAfter) {
        # The mistake: every order before today, where one day was meant.
        Invoke-Sql "SET NOCOUNT ON; DELETE FROM dbo.orders WHERE order_date < CAST(GETDATE() AS date);" $Database | Out-Null
        Write-Host "$(Get-Date -Format 'HH:mm:ss') the mistake: the orders before today are deleted"
    }
}

$left = (Invoke-Sql "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.orders;" $Database | Select-Object -First 1).Trim()
Write-Host "dbo.orders: $left rows left. Record the video: .\scripts\ui-demo.ps1 ... -Only logs"
