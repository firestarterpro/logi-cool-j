# Synthetic read-only routine used by the example profile. It only prints text.
param([string]$Project, [string]$Detail = 'short')
Write-Output "Project: $Project ($Detail)"
Write-Output 'Status: ok (synthetic)'
