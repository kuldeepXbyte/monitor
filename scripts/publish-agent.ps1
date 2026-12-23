<#
.SYNOPSIS
  Builds the dSecure host agent as ready-to-run downloads, so customers never need the source code or the .NET SDK.

.DESCRIPTION
  Writes to dist/agent (git-ignored):
    dsecure-agent-linux-x64.tar.gz   self-contained Linux build
    dsecure-agent-win-x64.zip        self-contained Windows build
    kubernetes.yaml                   cluster collector manifest (image replaced when -Image is given)
    SHA256SUMS                        checksums of the files above
  docker-compose.yml mounts this folder into the web container, which serves it at https://<your-host>/downloads/ ;
  the Infrastructure -> Add a server installers download exactly the .tar.gz and .zip names.

.EXAMPLE
  ./scripts/publish-agent.ps1 -Version 1.0.0 -Image registry.example.com/dsecure-agent:1.0.0
#>
param(
  [string]$Version = '1.0.0',
  [string]$Image = '',
  [string]$Out = 'dist/agent'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root
$out = Join-Path $root $Out
$work = Join-Path ([IO.Path]::GetTempPath()) ("dsecure-agent-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $out, $work | Out-Null

try {
  foreach ($rid in 'linux-x64', 'win-x64') {
    $dir = Join-Path $work $rid
    dotnet publish Agent/dSecure.Agent -c Release -r $rid --self-contained -p:Version=$Version -p:DebugType=none -o $dir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid" }
  }

  $tar = Join-Path $out 'dsecure-agent-linux-x64.tar.gz'
  $zip = Join-Path $out 'dsecure-agent-win-x64.zip'
  Remove-Item $tar, $zip -ErrorAction SilentlyContinue
  tar -czf $tar -C (Join-Path $work 'linux-x64') .
  if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
  Compress-Archive -Path (Join-Path $work 'win-x64/*') -DestinationPath $zip

  $manifest = Get-Content -Raw Agent/deploy/kubernetes.yaml
  if ($Image) { $manifest = $manifest.Replace('your-registry/dsecure-agent:1.0.0', $Image) }
  Set-Content -Path (Join-Path $out 'kubernetes.yaml') -Value $manifest -Encoding utf8

  $sums = Get-ChildItem $out -File | Where-Object Name -ne 'SHA256SUMS' |
    ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
  Set-Content -Path (Join-Path $out 'SHA256SUMS') -Value $sums -Encoding ascii
  Write-Host "Agent $Version written to $out"
}
finally {
  Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
