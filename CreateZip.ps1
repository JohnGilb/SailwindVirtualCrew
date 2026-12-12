param(
    [string]$TargetPath,
    [string]$ProjectDir
)

$ProjectDir = $ProjectDir.TrimEnd('\', '/')

$staging = Join-Path $env:TEMP "SailwindVirtualCrewZipStaging"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path "$staging\SailwindVirtualCrew\Sounds" | Out-Null

Copy-Item $TargetPath "$staging\SailwindVirtualCrew\"
Copy-Item (Join-Path (Split-Path $TargetPath) "SailwindVirtualCrew.Core.dll") "$staging\SailwindVirtualCrew\"
Copy-Item "$ProjectDir\LICENSE" "$staging\SailwindVirtualCrew\LICENSE.txt"
Copy-Item "$ProjectDir\THIRD_PARTY_NOTICES.txt" "$staging\SailwindVirtualCrew\THIRD_PARTY_NOTICES.txt"
Copy-Item "$ProjectDir\audio\shipbell.wav" "$staging\SailwindVirtualCrew\Sounds\shipbell.wav"
Copy-Item "$ProjectDir\audio\shipbell_license.txt" "$staging\SailwindVirtualCrew\Sounds\shipbell_license.txt"
Copy-Item "$ProjectDir\audio\fourbells.wav" "$staging\SailwindVirtualCrew\Sounds\fourbells.wav"
Copy-Item "$ProjectDir\audio\fourbells_license.txt" "$staging\SailwindVirtualCrew\Sounds\fourbells_license.txt"
# Crew voices (CC BY 4.0, credit in LICENSE.txt) and the crew's lines files.
Copy-Item "$ProjectDir\audio\Animalese" "$staging\SailwindVirtualCrew\Sounds\Animalese" -Recurse
Copy-Item "$ProjectDir\Lines" "$staging\SailwindVirtualCrew\Lines" -Recurse

$zipPath = "$ProjectDir\bin\Release\SailwindVirtualCrew.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Compress-Archive -Path "$staging\SailwindVirtualCrew" -DestinationPath $zipPath
Remove-Item $staging -Recurse -Force

Write-Host "Created release zip: $zipPath"
