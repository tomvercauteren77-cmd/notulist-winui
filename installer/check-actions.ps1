<#
  Laatste stap van een vrijgave: wacht tot alle GitHub Actions van de repository klaar zijn en controleert dat ze
  geslaagd zijn. Een vrijgave is pas af als dit script "ALLE ACTIONS GESLAAGD" meldt (exitcode 0).

  Gecontroleerd:
  - er loopt of wacht geen enkele run meer in de repository;
  - elke run op de vrijgegeven commit (standaard: de commit van de tag -Tag, anders HEAD) is geslaagd;
  - de laatste run van elke workflow op de hoofdtak is geslaagd.

  Gebruik:  installer\check-actions.ps1 -Tag v2.14.1
            installer\check-actions.ps1 -Sha <commit> -TimeoutMinutes 45
  Vereist: gh (aangemeld).
#>
param(
    [string]$Repo = 'tomvercauteren77-cmd/notulist-winui',
    [string]$Tag,
    [string]$Sha,
    [int]$TimeoutMinutes = 30
)
$ErrorActionPreference = 'Stop'

function Get-GhJson([string[]]$GhArgs) {
    $out = & gh @GhArgs
    if ($LASTEXITCODE -ne 0) { throw "gh $($GhArgs -join ' ') mislukte (exitcode $LASTEXITCODE)" }
    if (-not $out) { return @() }
    # PowerShell 5.1 geeft een JSON-lijst als één object door: de elementen apart doorgeven
    (($out -join "`n") | ConvertFrom-Json) | ForEach-Object { $_ }
}

if (-not $Sha) {
    if ($Tag) {
        $ref = Get-GhJson @('api', "repos/$Repo/commits/$Tag", '--jq', '{sha: .sha}')
        $Sha = $ref.sha
    } else {
        $Sha = (git rev-parse HEAD).Trim()
    }
}
$branch = (Get-GhJson @('api', "repos/$Repo", '--jq', '{b: .default_branch}')).b
Write-Host "Actions controleren voor $Repo, commit $($Sha.Substring(0,7)), tak $branch"

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$fields = 'databaseId,headSha,status,conclusion,workflowName,displayTitle,url,headBranch,createdAt'
$appearBy = (Get-Date).AddMinutes(3)   # runs verschijnen soms pas even na de push
while ($true) {
    $runs = @(Get-GhJson @('run', 'list', '--repo', $Repo, '-L', '50', '--json', $fields))
    $busy = @($runs | Where-Object { $_.status -ne 'completed' })
    $mine = @($runs | Where-Object { $_.headSha -eq $Sha })
    if ($busy.Count -eq 0 -and ($mine.Count -gt 0 -or (Get-Date) -gt $appearBy)) { break }
    if ((Get-Date) -gt $deadline) {
        Write-Host "NIET KLAAR na $TimeoutMinutes minuten; nog bezig:" -ForegroundColor Red
        $busy | ForEach-Object { Write-Host "  $($_.workflowName) $($_.headSha.Substring(0,7)) $($_.status)  $($_.url)" }
        exit 2
    }
    $what = if ($busy.Count) { "$($busy.Count) run(s) bezig" } else { 'wacht op de run van deze commit' }
    Write-Host "  ... $what"
    Start-Sleep -Seconds 20
}

$problems = @()
if ($mine.Count -eq 0) { $problems += "geen enkele run voor commit $($Sha.Substring(0,7))" }
foreach ($r in $mine) {
    if ($r.conclusion -ne 'success') { $problems += "$($r.workflowName) op de vrijgegeven commit: $($r.conclusion)  $($r.url)" }
}
$latest = $runs | Where-Object { $_.headBranch -eq $branch } | Sort-Object createdAt -Descending | Group-Object workflowName |
    ForEach-Object { $_.Group[0] }
foreach ($r in $latest) {
    if ($r.conclusion -ne 'success') { $problems += "laatste run van $($r.workflowName) op ${branch}: $($r.conclusion)  $($r.url)" }
}

if ($problems.Count) {
    Write-Host 'ACTIONS NIET GESLAAGD - vrijgave is niet af:' -ForegroundColor Red
    $problems | Select-Object -Unique | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "ALLE ACTIONS GESLAAGD ($($mine.Count) run(s) op $($Sha.Substring(0,7)); laatste run per workflow op $branch geslaagd)" -ForegroundColor Green
exit 0
