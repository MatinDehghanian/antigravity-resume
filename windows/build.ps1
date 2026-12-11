param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'AntigravityResume.exe'),
    [switch]$Test
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework 4.x C# compiler is required.'
}
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)

Push-Location -LiteralPath $PSScriptRoot
try {
    $buildArguments = @(
        '/nologo', '/target:winexe', '/platform:x64', '/langversion:5', '/warnaserror+', '/optimize+',
        '/utf8output', '/codepage:65001', "/out:$target", '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
        "/r:$wpf\UIAutomationClient.dll", "/r:$wpf\UIAutomationTypes.dll", "/r:$wpf\WindowsBase.dll",
        '/r:System.Web.Extensions.dll',
        'Program.cs', 'Monitor.cs', 'AntigravityDesktop.cs', 'AntigravityQuota.cs', 'QuestionPolicy.cs', 'RemoteBridge.cs'
    )
    & $compiler @buildArguments
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }

    if ($Test) {
        $testDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('AntigravityResume-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $testDirectory | Out-Null
        foreach ($suite in @(
            @{ Test = 'TestAntigravityQuota.cs'; Source = 'AntigravityQuota.cs' },
            @{ Test = 'TestQuestionPolicy.cs'; Source = 'QuestionPolicy.cs' }
        )) {
            $executable = Join-Path $testDirectory ([System.IO.Path]::GetFileNameWithoutExtension($suite.Test) + '.exe')
            & $compiler /nologo /langversion:5 /warnaserror+ /utf8output /codepage:65001 "/out:$executable" $suite.Test $suite.Source
            if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $($suite.Test)." }
            & $executable
            if ($LASTEXITCODE -ne 0) { throw "Tests failed for $($suite.Test)." }
            Remove-Item -LiteralPath $executable
        }
        Remove-Item -LiteralPath $testDirectory
    }
} finally {
    Pop-Location
}
