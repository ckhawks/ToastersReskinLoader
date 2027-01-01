# Builds trlui.bundle (the Reskin Manager's stylesheet, fonts and icons). Needs the Unity version the game uses.
$unity = "C:\Program Files\Unity\Hub\Editor\6000.6.12f1\Editor\Unity.exe"
$log = Join-Path $PSScriptRoot "Logs\bundle.log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
$process = Start-Process $unity -ArgumentList "-batchmode", "-quit", "-nographics", "-projectPath", "`"$PSScriptRoot`"", "-executeMethod", "UIBundleBuilder.Build", "-logFile", "`"$log`"" -PassThru -Wait
Copy-Item (Join-Path $PSScriptRoot "Bundles\trlui") (Join-Path $PSScriptRoot "trlui.bundle") -Force
Select-String -Path $log -Pattern "error|Exception|\.uss" | Select-Object -ExpandProperty Line -Unique | Where-Object { $_ -notmatch "Licensing|curl|Importing" } | Select-Object -First 30
"exit $($process.ExitCode)"
