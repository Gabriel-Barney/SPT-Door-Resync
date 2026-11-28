param([Parameter(Mandatory)][string] $SptRoot)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $SptRoot 'EscapeFromTarkov_Data/Managed'
$references = @('mscorlib','System','System.Core','netstandard','Assembly-CSharp','Comfort','Comfort.Unity','UnityEngine','UnityEngine.CoreModule') |
    ForEach-Object { Join-Path $managed "$_.dll" }
$references += Join-Path $SptRoot 'BepInEx/core/BepInEx.dll'
$references += Join-Path $SptRoot 'BepInEx/plugins/Fika/Fika.Core.dll'
$sdk = (dotnet --list-sdks | Select-Object -Last 1)
if ($sdk -notmatch '^([^ ]+) \[(.+)\]') { throw 'Install a .NET SDK to compile the plugin.' }
$compiler = Join-Path $Matches[2] "$($Matches[1])/Roslyn/bincore/csc.dll"
$stage = Join-Path $PSScriptRoot 'build'
$plugins = Join-Path $stage 'BepInEx/plugins/DoorResync'
[void](New-Item -ItemType Directory -Force $plugins)
$dll = Join-Path $plugins 'DoorResync.dll'
$argsForCompiler = $references | ForEach-Object { "/reference:$_" }
& dotnet $compiler /nologo /target:library /nostdlib /optimize+ /deterministic "/out:$dll" @argsForCompiler (Join-Path $PSScriptRoot 'DoorResync.cs')
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Compress-Archive -Path (Join-Path $stage 'BepInEx') -DestinationPath (Join-Path $PSScriptRoot 'DoorResync-0.4.2.zip') -Force
