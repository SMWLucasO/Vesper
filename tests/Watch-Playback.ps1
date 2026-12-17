# Read the opt-in player trace without polling or controlling the receiver.
# For a progressive resume use the bookmark as OffsetSeconds. Direct play already
# reports a position relative to the beginning of the file.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [ValidateRange(0, 31536000)][int]$OffsetSeconds = 0,
    [switch]$Follow,
    [switch]$StopOnStall
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
$stream = [System.IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite')
$reader = [System.IO.StreamReader]::new($stream)
try {
    $header = $reader.ReadLine()
    if (!$header -or !$header.StartsWith('elapsed_s,state,tv_s,queued_bytes,')) { throw 'Expected an Vesper playback trace.' }
    $columns = $header.Split(',')
    $last = $null
    $lastSample = $null
    $startOfHold = $null
    $reports = $missing = $repeat = $stalls = $resets = 0
    $previousReportAt = $firstProgressAt = $lastProgressAt = $null
    $longestGap = $longestHold = 0.0
    $rates = [System.Collections.Generic.HashSet[int]]::new()
    $qosResults = [System.Collections.Generic.HashSet[int]]::new()
    $stalled = $false
    $nextReport = 0
    $lastRow = 0
    $partial = ''
    do {
        $more = $partial + $reader.ReadToEnd()
        $lines = $more.Split([char]10)
        $partial = $lines[-1]
        for ($index = 0; $index -lt $lines.Length - 1; $index++) {
            $row = $lines[$index].TrimEnd() | ConvertFrom-Csv -Header $columns
            if (!$row) { continue }
            $elapsed = [double]$row.elapsed_s
            $lastRow = $elapsed
            if ($row.state -eq 'StreamStart') {
                $OffsetSeconds = [int][double]$row.tv_s
                $startOfHold = $last = $lastSample = $previousReportAt = $null
                $stalled = $false
                continue
            }
            if ($row.state -eq 'Transfer') {
                # TCP statistics disappear after the TV closes a completed GET.
                # Retain the last sampled values, including zero on successful QoS.
                if ($row.tcp_sent_bytes -ne '' -or $row.get_id -ne $lastSample.get_id) {
                    $lastSample = $row
                }
                if (![string]::IsNullOrWhiteSpace($row.video_kbps)) { [void]$rates.Add([int]$row.video_kbps) }
                if (![string]::IsNullOrWhiteSpace($row.video_qos_result)) { [void]$qosResults.Add([int]$row.video_qos_result) }
                continue
            }
            if ($row.state -eq 'NoReport') { $missing++; continue }
            if ($row.state -ne 'Playing' -or [string]::IsNullOrWhiteSpace($row.tv_s)) {
                $startOfHold = $previousReportAt = $null
                $stalled = $false
                continue
            }
            $clock = [double]$row.tv_s
            if ($clock -le 0 -and $null -eq $last) { continue }
            if ($null -eq $firstProgressAt) { $firstProgressAt = $elapsed }
            if ($null -ne $previousReportAt) {
                $longestGap = [math]::Max($longestGap, $elapsed - $previousReportAt)
            }
            $previousReportAt = $lastProgressAt = $elapsed
            $reports++
            if ($null -eq $startOfHold -or $clock -ne $last) {
                if ($null -ne $last -and $clock -lt $last) {
                    $resets++
                    Write-Output "TV clock moved back from $last to $clock at $elapsed s."
                }
                if ($stalled) { Write-Output "Clock moving again at $elapsed s." }
                $last = $clock
                $startOfHold = $elapsed
                $stalled = $false
                $repeat = 0
            } elseif (++$repeat -ge 2 -and !$stalled -and $elapsed - $startOfHold -ge 5) {
                $stalled = $true
                $stalls++
                Write-Output "Repeated TV clock at $([timespan]::FromSeconds($clock + $OffsetSeconds)), trace time $elapsed s."
            }
            $longestHold = [math]::Max($longestHold, $elapsed - $startOfHold)
        }
        if ($Follow -and $lastRow -ge $nextReport) {
            $nextReport = $lastRow + 60
            Write-Output "Trace $lastRow s, TV $last s after start, $stalls stalls, $missing missing reports."
        }
        if (!$Follow -or ($StopOnStall -and $stalled)) { break }
        $file.Refresh()
        if (([DateTime]::UtcNow - $file.LastWriteTimeUtc).TotalSeconds -gt 20) { break }
        Start-Sleep -Seconds 3
    } while ($true)

    [pscustomobject]@{
        ElapsedSeconds = $lastRow
        LastPlayingPosition = if ($null -ne $last) { [TimeSpan]::FromSeconds($last + $OffsetSeconds) }
        PlayingReports = $reports
        MissedReports = $missing
        FirstPlayingReportSeconds = $firstProgressAt
        LastPlayingReportSeconds = $lastProgressAt
        LongestReportGapSeconds = [math]::Round($longestGap, 3)
        LongestRepeatedClockSeconds = [math]::Round($longestHold, 3)
        ClockStalls = $stalls
        BackwardsClockChanges = $resets
        LatestGet = $lastSample.get_id
        TcpBytesOut = $lastSample.tcp_sent_bytes
        Retransmitted = $lastSample.retransmit_bytes
        ReceiverLimitedMs = $lastSample.receiver_ms
        CongestionLimitedMs = $lastSample.congestion_ms
        SenderLimitedMs = $lastSample.sender_ms
        VideoQosResults = ($qosResults | Sort-Object) -join ', '
        VideoTargetsKbps = ($rates | Sort-Object) -join ', '
    }
} finally {
    $reader.Dispose()
    $stream.Dispose()
}
