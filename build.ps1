param([switch]$Stage,[switch]$Store)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$base = @('/nologo','/codepage:65001','/optimize+','/platform:x64','/r:Accessibility.dll','/r:System.Management.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll')
$sources = @('Lang.cs','Spanish.cs','WorkspaceView.cs','ProcessRows.cs','CellTrends.cs','AlertRules.cs','NotificationPage.cs','ProcessMenu.cs','TaskActions.cs','TaskCenter.cs','IoView.cs','TaskItem.cs','Sampler.cs','FastCounters.cs','Sampling.cs','Archive.cs','Telemetry.cs','Events.cs','Dashboard.cs','Timeline.cs','Incidents.cs','ActivityReview.cs','Diagnosis.cs','Balance.cs','WorkerPreference.cs','BalanceTrial.cs','HandleReview.cs','SmartRestart.cs','CriticalAlerts.cs','FamilyAlerts.cs','RazerWrist.cs','ProcessControl.cs','ForceStop.cs','Freeze.cs','ReportWindow.cs','Center.cs','SystemView.cs','NetworkMeasure.cs','CoreMap.cs','CoreActivity.cs','GpuReader.cs','ChipLayout.cs','Temperature.cs','Views.cs','WindowMemory.cs','Warnings.cs')
& $csc @base /target:exe /out:Checks.exe @sources Checks.cs ArchiveChecks.cs
if ($LASTEXITCODE) { throw 'Checks compilation failed' }
& .\Checks.exe
if ($LASTEXITCODE) { throw 'Tests failed' }
New-Item -ItemType Directory -Force -Path release | Out-Null
& $csc /nologo /optimize+ /r:System.Drawing.dll /out:release\Brand.exe tools\Brand.cs
if ($LASTEXITCODE) { throw 'Icon generator compilation failed' }
& .\release\Brand.exe release\assets
if ($LASTEXITCODE) { throw 'Icon generation failed' }
$base += '/win32icon:release\assets\CpuWatch.ico'
$exe = if($Stage){'CpuWatch.next.exe'}else{'CpuWatch.exe'}
if($Store){
    $base += '/define:STORE'
    $dir=Join-Path 'release' ('store-'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path "$dir\Assets" | Out-Null
    Copy-Item -LiteralPath store\AppxManifest.xml -Destination $dir
    Copy-Item -LiteralPath release\assets\Tile.png,release\assets\Icon.png,release\assets\StoreLogo.png -Destination "$dir\Assets"
    $exe="$dir\CpuWatch.exe"
}
& $csc @base /target:winexe "/out:$exe" @sources Program.cs
if ($LASTEXITCODE) { throw 'CpuWatch compilation failed' }
if($Store){
    $sdk=Get-ChildItem -Path (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\10.*\x64\makeappx.exe') | Sort-Object FullName -Descending | Select-Object -First 1
    if(!$sdk){throw 'Windows 10/11 SDK required'}
    & $sdk.FullName pack /d $dir /p release\CPU-Watch-2.4.8-x64.msix /o
    if ($LASTEXITCODE) { throw 'MSIX creation failed' }
}
