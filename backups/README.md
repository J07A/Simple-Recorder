# Reassembling the macOS source archives

Each `.zip.partNN` sequence is one original ZIP file. Join parts in ascending filename order.

## macOS or Linux

From this directory:

```sh
cat Grabadora-Sencilla-v0.7-AppleSilicon-Fuentes.zip.part* > Grabadora-Sencilla-v0.7-AppleSilicon-Fuentes.zip
cat Grabadora-Sencilla-v1.0-AppleSilicon-Fuentes.zip.part* > Grabadora-Sencilla-v1.0-AppleSilicon-Fuentes.zip
```

## Windows PowerShell

From this directory:

```powershell
$groups = @(
  @{ Pattern = 'Grabadora-Sencilla-v0.7-AppleSilicon-Fuentes.zip.part*'; Output = 'Grabadora-Sencilla-v0.7-AppleSilicon-Fuentes.zip' },
  @{ Pattern = 'Grabadora-Sencilla-v1.0-AppleSilicon-Fuentes.zip.part*'; Output = 'Grabadora-Sencilla-v1.0-AppleSilicon-Fuentes.zip' }
)
foreach ($group in $groups) {
  $stream = [System.IO.File]::Create($group.Output)
  try {
    Get-ChildItem $group.Pattern | Sort-Object Name | ForEach-Object {
      $bytes = [System.IO.File]::ReadAllBytes($_.FullName)
      $stream.Write($bytes, 0, $bytes.Length)
    }
  } finally {
    $stream.Dispose()
  }
}
```

The v0.7 archive is the latest available edition before video support. The v1.0 archive contains the newest macOS source.
