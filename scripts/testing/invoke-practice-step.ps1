function Invoke-PracticeStep(
    [string]$Evidence,
    [ValidatePattern('^[a-zA-Z0-9][\w.-]*$')][string]$Step,
    [string]$Program,
    [string[]]$Arguments = @()
) {
    $ErrorActionPreference = 'Stop'
    # Capture the command's own exit code before reporting the step failure.
    $PSNativeCommandUseErrorActionPreference = $false
    $entry = [ordered]@{
        invocationId = $Step
        name = $Step
        executable = $Program
        arguments = $Arguments
        workingDirectory = (Get-Location).Path
        outputDirectory = '.'
        logRef = "$Step.log"
        commandRef = "$Step.json"
        startedAt = Get-Date -Format o
    }
    $log = Join-Path $Evidence $entry.logRef
    & $Program @Arguments *> $log
    $entry.exitCode = $LASTEXITCODE
    $entry.endedAt = Get-Date -Format o
    $entry.sha256 = (Get-FileHash -LiteralPath $log -Algorithm SHA256).Hash.ToLowerInvariant()
    $entry | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Evidence $entry.commandRef) -Encoding utf8
    if ($entry.exitCode) {
        Get-Content -LiteralPath $log -Tail 30
        throw "$Step failed ($($entry.exitCode))"
    }
    Write-Host "$Step passed, $log"
}
