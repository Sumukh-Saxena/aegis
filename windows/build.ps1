param([switch]$Test)
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src'
$tests = Join-Path $PSScriptRoot 'tests'
$output = Join-Path $PSScriptRoot 'bin'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$speech = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF\System.Speech.dll'

if (!(Test-Path $compiler)) {
    throw 'The .NET Framework compiler is not installed.'
}
if (!(Test-Path $speech)) {
    throw 'The Windows System.Speech assembly is not installed.'
}

New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'Aegis.exe'

# Platform-independent core (no WinForms / speech dependencies). Shared with the test runner.
$coreNames = @(
    'Models.cs', 'TimeUtil.cs', 'LegacyModels.cs', 'LocalStore.cs', 'Sync.cs', 'Engine.cs', 'Behavior.cs',
    'Recurrence.cs', 'Adaptive.cs', 'Simulation.cs', 'Secretary.cs',
    'Briefing.cs', 'CommandModels.cs', 'DateParser.cs', 'Commands.cs', 'CommandsExecute.cs', 'CommandsApply.cs',
    'Council.cs', 'Conversation.cs', 'Transcription.cs', 'DialogueTools.cs', 'AiAssistance.cs', 'Llm.cs', 'Import.cs', 'Activity.cs',
    'Providers.cs', 'Coach.cs'
)
$coreFiles = $coreNames | ForEach-Object { Join-Path $source $_ }

if ($Test) {
    $exe = Join-Path $output 'Aegis.Tests.exe'
    $files = @($coreFiles) + @((Join-Path $tests 'CoreTests.cs'), (Join-Path $tests 'EngineSyncTests.cs'), (Join-Path $tests 'UpgradeTests.cs'))
    & $compiler /nologo /target:exe "/out:$exe" /reference:System.dll /reference:System.Core.dll /reference:System.Xml.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll $files
    if ($LASTEXITCODE -ne 0) {
        throw "Windows core tests failed to compile with exit code $LASTEXITCODE."
    }
    & $exe
    if ($LASTEXITCODE -ne 0) {
        throw "Windows core tests failed with exit code $LASTEXITCODE."
    }
    exit 0
}

$files = @($coreFiles) + @(Get-ChildItem $source -Filter '*.cs' | Where-Object { $coreNames -notcontains $_.Name } | ForEach-Object { $_.FullName })
& $compiler /nologo /target:winexe "/out:$exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xml.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll "/reference:$speech" $files
if ($LASTEXITCODE -ne 0) {
    throw "Windows build failed with exit code $LASTEXITCODE."
}
Write-Output "Built $exe"
