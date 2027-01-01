#requires -Version 7.0
[CmdletBinding()]
param([string]$Root=(Join-Path $PSScriptRoot '..\out\dev'),
      [string[]]$Scopes=@('Permissions','ChatGPT','Shell','Pi','Claude','Dsh','Cua','Orca','Strata','Comfy','Omp'),
      [switch]$RequestAdmin)
$ErrorActionPreference='Stop'
$bin=(Resolve-Path -LiteralPath $Root).Path
$app=Join-Path $bin 'AgentAccessHub.exe'
$worker=Join-Path $bin 'app\tools\Review\HubReview.exe'
if (!(Test-Path -LiteralPath $worker -PathType Leaf)) {throw 'Missing worker'}
# The invalid-scope checks must never reach ShellExecute.
foreach($invalid in 'Agy','Invalid'){
    & $app --recheck $invalid | Out-Null
    if ($LASTEXITCODE -ne 64) {throw "Unexpected scope accepted: $invalid"}
}
& $worker | Out-Null
if ($LASTEXITCODE -ne 64) {throw 'Unbound worker accepted'}
$mode=if($RequestAdmin){'--recheck'}else{'--access'}
foreach($scope in $Scopes){
    $report=(& $app $mode $scope | Out-String) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $report.error -or $report.module -cne $scope -or $report.schema -ne 1) {
        throw "Review failed for $scope. $($report.error)"
    }
    if($report.observerBefore -isnot [bool] -or $report.observerBefore -ne $report.observerAfter){throw 'Unexpected host token'}
    if(!$RequestAdmin -and $null -ne $report.review){throw 'Unexpected review'}
    $samples=@($report.baseline)
    if($RequestAdmin){$samples+=$report.review}
    foreach($sample in $samples){
        $wantAdmin=($sample -eq $report.review) -or $report.observerBefore
        if($scope -eq 'ChatGPT'){
            if($sample.Elevated -ne $wantAdmin -or !$sample.Title -or $sample.ObserverLimited -isnot [bool]){throw 'Invalid ChatGPT response'}
        }else{
            if($sample.Scope -cne $scope -or $sample.Schema -ne 1 -or $sample.ObserverElevated -ne $wantAdmin){throw "Invalid response for $scope"}
            if($sample.ObserverLimited -ne @($sample.Processes | Where-Object ObserverLimited).Count){throw 'Incorrect visibility total'}
            $sum=0
            foreach($row in $sample.Processes){
                if($row.TokenState -notin 'standard','elevated','unknown' -or !$row.BornUtc){throw 'Unclassified row'}
                if(($row.RuleState -eq 'denied') -ne ($row.Denied -gt 0)){throw 'Incorrect DACL verdict'}
                if($row.PSObject.Properties['CommandLine'] -or $row.PSObject.Properties['EntryPoint']){throw 'Unexpected arguments'}
                $sum+=$row.Denied
            }
            if($sum -ne $sample.Denied){throw 'Incorrect denial total'}
        }
    }
    Write-Host "PASS $scope   panel $($report.observerBefore) -> $($report.observerAfter)   review requested $RequestAdmin"
}
