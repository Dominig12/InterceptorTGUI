param([string]$Path = "$PSScriptRoot/../fixtures/gps.ndjson", [string]$Url = "http://127.0.0.1:5000", [string]$Key = $env:Interceptor__IngestKey)
$ErrorActionPreference = 'Stop'
if (-not $Key) { throw 'Set Interceptor__IngestKey' }
if (-not ([Uri]$Url).IsLoopback) { throw 'Local service required' }
Get-Content $Path | Where-Object { $_.Trim() } | ForEach-Object {
  Invoke-RestMethod -Uri "$Url/api/v1/ingest" -Method Post -Headers @{ Authorization = "Bearer $Key" } -ContentType 'application/json' -Body $_
}

