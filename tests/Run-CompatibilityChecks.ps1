param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$StableReferences,
    [Parameter(Mandatory)][string]$BetaReferences,
    [Parameter(Mandatory)][string]$Checks
)

$ErrorActionPreference = 'Stop'
$Candidate = (Resolve-Path -LiteralPath $Candidate).Path
$Checks = (Resolve-Path -LiteralPath $Checks).Path
$BetaReferences = (Resolve-Path -LiteralPath $BetaReferences).Path
$StableReferences = (Resolve-Path -LiteralPath $StableReferences).Path

function Test-HostContracts([string]$ReferenceDirectory, [string]$Expected) {
    & dotnet $Checks $Candidate $ReferenceDirectory $BetaReferences $Expected
    if ($LASTEXITCODE -ne 0) { throw "Host check failed for $ReferenceDirectory, expected $Expected" }
}

Test-HostContracts $StableReferences '3'
Test-HostContracts $BetaReferences '5'
foreach ($case in @(
    @{Mutation='identity'; Symbol='unused'; Expected='5'},
    @{Mutation='mode'; Symbol='unused'; Expected='0'},
    @{Mutation='dispatch'; Symbol='unused'; Expected='0'},
    @{Mutation='missing'; Symbol='OnStandardPressed'; Expected='0'},
    @{Mutation='missing'; Symbol='CreateRunHistoryEntry'; Expected='0'},
    @{Mutation='missing'; Symbol='OnEnded'; Expected='5:0'}
)) {
    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('msg-contract-' + [guid]::NewGuid().ToString('N'))
    & dotnet $Checks --fixture $BetaReferences $fixture $case.Mutation $case.Symbol
    if ($LASTEXITCODE -ne 0) { throw "Fixture creation failed for $($case.Mutation)" }
    try { Test-HostContracts $fixture $case.Expected }
    finally {
        Remove-Item -LiteralPath (Join-Path $fixture 'sts2.dll')
        [IO.Directory]::Delete($fixture, $false)
    }
}
