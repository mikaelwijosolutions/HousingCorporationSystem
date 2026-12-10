# Exports the Access tables to CSV on Windows, using the Access Database Engine (ACE) OLE DB driver.
# Usage: .\Export-Access.ps1 -Database C:\path\Fjdb2001b.accdb -OutFolder C:\path\csv
param([Parameter(Mandatory)][string]$Database, [Parameter(Mandatory)][string]$OutFolder)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutFolder | Out-Null
$conn = New-Object System.Data.OleDb.OleDbConnection("Provider=Microsoft.ACE.OLEDB.12.0;Data Source=$Database")
$conn.Open()
foreach ($t in 'Medlem','FD_medlem','Ägare','Andel','Veckolista','Vecka','Paras','Övriga') {
    $cmd = $conn.CreateCommand(); $cmd.CommandText = "SELECT * FROM [$t]"
    $table = New-Object System.Data.DataTable
    (New-Object System.Data.OleDb.OleDbDataAdapter($cmd)).Fill($table) | Out-Null
    $rows = foreach ($r in $table.Rows) {
        $o = [ordered]@{}
        foreach ($c in $table.Columns) {
            $v = $r[$c]
            if ($v -is [datetime]) { $v = $v.ToString('yyyy-MM-dd HH:mm:ss') }
            elseif ($v -is [bool]) { $v = [int]$v }
            elseif ($v -is [double] -or $v -is [decimal]) { $v = $v.ToString([cultureinfo]::InvariantCulture) }
            $o[$c.ColumnName] = $v
        }
        [pscustomobject]$o
    }
    $rows | Export-Csv -Path (Join-Path $OutFolder "$t.csv") -NoTypeInformation -Encoding utf8
    Write-Host "$t: $($table.Rows.Count) rows"
}
$conn.Close()
