# Runs a native command, shows its output, and on failure adds the last lines as an
# error annotation on the check run (readable from the PR / commit without opening logs).
function Invoke-Step {
    param([Parameter(Mandatory)][string]$Title, [Parameter(Mandatory)][scriptblock]$Command)
    $out = & $Command 2>&1 | ForEach-Object { "$_" }
    $global:LastStepOutput = $out
    $out | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        $tail = ($out | Where-Object { $_ -match '\S' } | Select-Object -Last 30) -join "`n"
        $tail = $tail.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A')
        Write-Host "::error title=$Title failed (exit $LASTEXITCODE)::$tail"
        exit 1
    }
}
