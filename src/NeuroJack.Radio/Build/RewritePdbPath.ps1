param(
  [Parameter(Mandatory = $true)][string]$Dll,
  [string]$Name = "NeuroJack Radio.pdb"
)

$bytes = [IO.File]::ReadAllBytes($Dll)
$replacement = [Text.Encoding]::ASCII.GetBytes($Name)
$hits = @()

for ($i = 0; $i -le $bytes.Length - 28; $i++) {
  if ($bytes[$i] -ne 0x52 -or $bytes[$i + 1] -ne 0x53 -or $bytes[$i + 2] -ne 0x44 -or $bytes[$i + 3] -ne 0x53) {
    continue
  }
  $pathAt = $i + 24
  $end = $pathAt
  while ($end -lt $bytes.Length -and $bytes[$end] -ne 0) { $end++ }
  $recorded = [Text.Encoding]::ASCII.GetString($bytes, $pathAt, $end - $pathAt)
  if ($recorded.EndsWith(".pdb")) {
    $hits += [pscustomobject]@{ At = $pathAt; End = $end; Path = $recorded }
  }
}

if ($hits.Count -ne 1) {
  throw "Expected one PDB path in $Dll and found $($hits.Count)."
}

$hit = $hits[0]
if ($hit.Path -eq $Name) {
  exit 0
}
if ($replacement.Length -gt ($hit.End - $hit.At)) {
  throw "PDB name is longer than the path recorded in $Dll."
}

for ($j = 0; $j -lt ($hit.End - $hit.At); $j++) {
  $bytes[$hit.At + $j] = 0
}
[Array]::Copy($replacement, 0, $bytes, $hit.At, $replacement.Length)
[IO.File]::WriteAllBytes($Dll, $bytes)
