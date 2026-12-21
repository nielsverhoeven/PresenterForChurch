# SPDX-License-Identifier: GPL-3.0-only
<#
.SYNOPSIS
  Apply the repository settings and rulesets of Presenter for Church (settings as code).

.DESCRIPTION
  Needs the GitHub CLI (gh), signed in as a repository admin: gh auth login.
  Safe to run more than once: rulesets are created or updated by name.

  -WithRequiredChecks also applies .github/rulesets/main-required-checks.json. Only use it once the
  workflows that report "ci-gate" and "pr-title" are on main, otherwise no pull request can merge.

.EXAMPLE
  pwsh tools/repo/apply-settings.ps1
  pwsh tools/repo/apply-settings.ps1 -WithRequiredChecks
#>
param(
  [string]$Repo = "nielsverhoeven/PresenterForChurch",
  [switch]$WithRequiredChecks
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Invoke-Gh([string[]]$GhArgs, [string]$Body) {
  if ($Body) {
    $tmp = New-TemporaryFile
    [IO.File]::WriteAllText($tmp.FullName, $Body)   # UTF-8 without BOM, also in Windows PowerShell 5.1
    $out = gh api @GhArgs --input $tmp
    Remove-Item $tmp
  } else {
    $out = gh api @GhArgs
  }
  if ($LASTEXITCODE -ne 0) { throw "gh api $($GhArgs -join ' ') failed" }
  return $out
}

Write-Host "Merge settings: squash only, PR title as commit title, delete merged branches, auto-merge"
Invoke-Gh @("-X", "PATCH", "repos/$Repo") (@{
  allow_squash_merge          = $true
  allow_merge_commit          = $false
  allow_rebase_merge          = $false
  allow_auto_merge            = $true
  allow_update_branch         = $true
  delete_branch_on_merge      = $true
  squash_merge_commit_title   = "PR_TITLE"
  squash_merge_commit_message = "PR_BODY"
} | ConvertTo-Json) | Out-Null

Write-Host "Security: secret scanning, push protection, Dependabot alerts and security updates"
Invoke-Gh @("-X", "PATCH", "repos/$Repo") (@{
  security_and_analysis = @{
    secret_scanning                 = @{ status = "enabled" }
    secret_scanning_push_protection = @{ status = "enabled" }
    dependabot_security_updates     = @{ status = "enabled" }
  }
} | ConvertTo-Json -Depth 5) | Out-Null
Invoke-Gh @("-X", "PUT", "repos/$Repo/vulnerability-alerts") | Out-Null
Invoke-Gh @("-X", "PUT", "repos/$Repo/automated-security-fixes") | Out-Null
Invoke-Gh @("-X", "PUT", "repos/$Repo/private-vulnerability-reporting") | Out-Null

Write-Host "Actions: read-only GITHUB_TOKEN by default, workflows cannot approve pull requests"
Invoke-Gh @("-X", "PUT", "repos/$Repo/actions/permissions/workflow") (@{
  default_workflow_permissions     = "read"
  can_approve_pull_request_reviews = $false
} | ConvertTo-Json) | Out-Null

$files = @("main-protection.json", "release-tags.json")
if ($WithRequiredChecks) { $files += "main-required-checks.json" }
$existing = Invoke-Gh @("repos/$Repo/rulesets?per_page=100") | ConvertFrom-Json
foreach ($f in $files) {
  $body = Get-Content -Raw (Join-Path $root ".github/rulesets/$f")
  $name = ($body | ConvertFrom-Json).name
  $match = $existing | Where-Object { $_.name -eq $name } | Select-Object -First 1
  if ($match) {
    Write-Host "Ruleset '$name': update"
    Invoke-Gh @("-X", "PUT", "repos/$Repo/rulesets/$($match.id)") $body | Out-Null
  } else {
    Write-Host "Ruleset '$name': create"
    Invoke-Gh @("-X", "POST", "repos/$Repo/rulesets") $body | Out-Null
  }
}
Write-Host "Done."
