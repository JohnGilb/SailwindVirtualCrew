param(
    [string]$TargetPath,
    [string]$ProjectDir
)

$ErrorActionPreference = "Stop"
$ProjectDir = $ProjectDir.TrimEnd('\', '/')

$zipPath = "$ProjectDir\bin\Release\SailwindVirtualCrew.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

# Problem reports are Black Box's (https://github.com/JohnGilb/SailwindBlackBox), which comes in this zip: always this release
# of it, never a build of our own. To take a newer one, change the version and the hash (the SHA256 of its BlackBox.zip).
$blackBoxVersion = "0.1.0"
$blackBoxHash = "E492305A12DCD60CE46775168F3C3980FFD6E1785C0A46505667F3542A0F0C1F"
$blackBoxZip = Join-Path $ProjectDir "obj\BlackBox\BlackBox-$blackBoxVersion.zip"
if (-not (Test-Path $blackBoxZip)) {
    New-Item -ItemType Directory -Path (Split-Path $blackBoxZip) -Force | Out-Null
    $url = "https://github.com/JohnGilb/SailwindBlackBox/releases/download/$blackBoxVersion/BlackBox.zip"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = "SilentlyContinue"
        Invoke-WebRequest $url -OutFile "$blackBoxZip.part" -UseBasicParsing
        Move-Item "$blackBoxZip.part" $blackBoxZip
    }
    catch {
        # Not an error: the build itself is fine, and this runs after every one.
        Write-Host "CreateZip.ps1 : warning : No release zip made, as Black Box $blackBoxVersion could not be downloaded from ${url}: $($_.Exception.Message)"
        exit 0
    }
}
$hash = (Get-FileHash $blackBoxZip -Algorithm SHA256).Hash
if ($hash -ne $blackBoxHash) { throw "$blackBoxZip is not the Black Box $blackBoxVersion this script names: its SHA256 is $hash. Delete it to download it again." }

$staging = Join-Path $env:TEMP "SailwindVirtualCrewZipStaging"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path "$staging\SailwindVirtualCrew\Sounds" | Out-Null
# In our own folder, so that unpacking never replaces a newer one the player has: BepInEx loads the newest it finds.
New-Item -ItemType Directory -Path "$staging\SailwindVirtualCrew\BlackBox" | Out-Null
Expand-Archive $blackBoxZip "$staging\BlackBoxRelease"
Copy-Item "$staging\BlackBoxRelease\BlackBox\BlackBox.dll", "$staging\BlackBoxRelease\BlackBox\LICENSE.txt" "$staging\SailwindVirtualCrew\BlackBox\"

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

Compress-Archive -Path "$staging\SailwindVirtualCrew" -DestinationPath $zipPath
Remove-Item $staging -Recurse -Force

Write-Host "Created release zip: $zipPath (with Black Box $blackBoxVersion)"
