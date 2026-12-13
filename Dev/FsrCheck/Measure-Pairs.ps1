# Read-only analysis of the 20-second PresentMon captures collected after
# starting a 15-second trial with /sodium combo. Does not change game state.
param([Parameter(Mandatory)][string[]]$Path)
$ErrorActionPreference='Stop'
foreach($file in $Path){
    $rows=Import-Csv -LiteralPath $file
    if([double]$rows[-1].TimeInSeconds -lt 19.75){throw "采样时间不足 $file"}
    foreach($phase in @(@('FG',3,14),@('Native',16,19.8))){
        $name,$start,$end=$phase
        $part=@($rows | Where-Object {[double]$_.TimeInSeconds -ge $start -and [double]$_.TimeInSeconds -lt $end})
        $shown=@($part | Where-Object Dropped -eq 0)
        $intervals=@($shown | ForEach-Object {[double]$_.msBetweenDisplayChange} | Sort-Object)
        if($shown.Count -lt 2){throw "没有足够的显示帧 $file"}
        [pscustomobject]@{
            Sample=[IO.Path]::GetFileName($file)
            Mode=$name
            Shown=$shown.Count
            Dropped=$part.Count-$shown.Count
            DisplayFPS=[Math]::Round($shown.Count/($end-$start),2)
            P10ms=$intervals[[int][Math]::Floor($shown.Count*0.1)]
            P90ms=$intervals[[int][Math]::Floor($shown.Count*0.9)]
            P99ms=$intervals[[int][Math]::Floor($shown.Count*0.99)]
            Independent=@($shown|Where-Object PresentMode -eq 'Hardware: Independent Flip').Count
            Chains=@($part.SwapChainAddress | Sort-Object -Unique).Count
        }
    }
}
