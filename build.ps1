param([switch]$Check)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'Install the Windows .NET Framework 4.8 runtime before building.'
}
$output = Join-Path $PSScriptRoot 'build'
$demo = Join-Path $output 'demo'
New-Item -ItemType Directory -Force -Path $output, $demo | Out-Null
$exe = Join-Path $output 'stock-ticker.exe'
$sources = @('TopStockTicker.cs', 'TickerAutoPerformance.cs', 'TickerTrades.cs', 'DemoQuotes.cs') |
    ForEach-Object { Join-Path $PSScriptRoot "src\$_" }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$exe" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll @sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }

$template = Join-Path $PSScriptRoot 'examples\live\ticker-config.json'
$localConfig = Join-Path $output 'ticker-config.json'
if (!(Test-Path -LiteralPath $localConfig)) { Copy-Item -LiteralPath $template -Destination $localConfig }
foreach ($name in @('ticker-config.json', 'ticker-auto-basis.json', 'ticker-performance.json', 'ticker-trades.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "examples\demo\$name") -Destination (Join-Path $demo $name)
}
if ($Check) {
    $report = Join-Path $output 'check-result.txt'
    Push-Location $output
    try {
        $process = Start-Process -FilePath $exe -ArgumentList @('--check', 'check-result.txt') -WindowStyle Hidden -Wait -PassThru
        Get-Content -LiteralPath $report -Encoding UTF8
        if ($process.ExitCode -ne 0) { throw "Offline verification failed ($($process.ExitCode))." }
    } finally {
        Pop-Location
    }
}
