#requires -Version 7
# End-to-end check of both CLI modes. All images, accounts and profiles are synthetic.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$tool = Join-Path $PSScriptRoot 'inspect-claim-frames.cs'
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $temp ('claim-test-' + [guid]::NewGuid().ToString('N'))
$profiles = Join-Path $root 'custom/claim-profiles'
$manifest = Join-Path $root 'private.local.json'
$account = [guid]::NewGuid().ToString('N')
$target = 'desktop:MainDesktop'

function Save-TestFrame($name, $bits, $marker) {
    $image = [Drawing.Bitmap]::new(48, 12)
    try {
        for ($i = 0; $i -lt 4; $i++) {
            for ($y = 0; $y -lt 8; $y++) {
                for ($x = 0; $x -lt 8; $x++) {
                    $white = ($x -lt 4) -eq ($bits[$i] -eq '1')
                    $image.SetPixel(10 * $i + $x, $y, ($white ? [Drawing.Color]::White : [Drawing.Color]::Black))
                }
            }
        }
        $image.SetPixel(47, 11, [Drawing.Color]::FromArgb($marker, 0, 0))
        $image.Save((Join-Path $root $name), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $image.Dispose() }
}

function New-TestFrame($name, $bits, $mode) {
    $frame = @{File=$name; Expect=@{PanelMatched=$bits[0] -eq '1'; IdentityMatched=$bits[1] -eq '1'
                           ClaimedMatched=$bits[2] -eq '1'; PendingMatched=$bits[3] -eq '1'}}
    if ($mode) { $frame.Input = $mode }
    $frame
}

# The expected files are generated independently of the production encoder.
function Save-ClientSample($name, $bits, $marker, $dpi, $height = 2160, $width = 3840, $reportHeight = 0) {
    $frame = [Drawing.Bitmap]::new($width, $height, [Drawing.Imaging.PixelFormat]::Format32bppRgb)
    try {
        $graphics = [Drawing.Graphics]::FromImage($frame)
        try {
            $graphics.Clear([Drawing.Color]::Black)
            $graphics.ScaleTransform($width / 1280, $width / 1280)
            foreach ($i in 0..3) {
                $left = 40 + $i * 112 + ($bits[$i] -eq '1' ? 0 : 32)
                $graphics.FillRectangle([Drawing.Brushes]::White, $left, 40, 32, 64)
            }
            $graphics.FillRectangle([Drawing.Brushes]::OrangeRed, 1024, 430, $marker * 17, 41)
        } finally { $graphics.Dispose() }
        $frame.SetResolution($dpi, $dpi)
        $frame.Save((Join-Path $root "$name.png"), [Drawing.Imaging.ImageFormat]::Png)
        if ($reportHeight) {
            $screen = [Drawing.Bitmap]::new($frame, [Drawing.Size]::new(1280, $reportHeight))
            $options = [Drawing.Imaging.EncoderParameters]::new(1)
            try {
                $options.Param[0] = [Drawing.Imaging.EncoderParameter]::new([Drawing.Imaging.Encoder]::Quality, 72L)
                $codec = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() |
                    Where-Object FormatID -eq ([Drawing.Imaging.ImageFormat]::Jpeg.Guid)
                $screen.Save((Join-Path $root "$name.jpg"), $codec, $options)
            } finally { $screen.Dispose(); $options.Dispose() }
        }
    } finally { $frame.Dispose() }
}

function Invoke-FrameTest($code, $inputs) {
    $lines = @(dotnet run --file $tool -- @inputs 2>&1)
    if ($LASTEXITCODE -ne $code -or ($lines -join '') -match "$account|private|\.png|\.jpg|claim-test-|ABCDEF0123456789|[a-f0-9]{64}") {
        throw 'Unexpected exit code or private input in output'
    }
    if ($code -ne 2) { $lines | ForEach-Object { $_ | ConvertFrom-Json } }
}

try {
    [void][IO.Directory]::CreateDirectory($profiles)
    Save-TestFrame 'custom/claim-profiles/ref.png' '1110' 1
    Save-TestFrame 'custom/claim-profiles/before.png' '1101' 1
    Save-TestFrame 'after.png' '1110' 2
    Save-TestFrame 'before.png' '1101' 3
    Save-TestFrame 'other.png' '1010' 4
    Save-TestFrame 'weekly.png' '0110' 5
    Copy-Item -LiteralPath (Join-Path $profiles 'ref.png') -Destination (Join-Path $root 'renamed.png')
    $regions = 0,10,20,30 | ForEach-Object { @{File='ref.png'; X=$_; Y=0; Width=8; Height=8} }
    $regions[3].File = 'before.png'
    foreach ($id in 'private-a','private-b') {
        $binding = @{TargetKey=$target; Enabled=$true; AccountKey=$account; Identity=@($regions[1])}
        @{ScriptId=$id; DailyTasks=@('daily'); Bindings=@($binding); Panel=@($regions[0]); Claimed=@($regions[2]); Pending=@($regions[3])} |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $profiles "$id.json")
    }

    $a = @{Root='.'; ScriptId='private-a'; TargetKey=$target; AccountKey=$account
           Frames=@((New-TestFrame 'before.png' '1101'), (New-TestFrame 'after.png' '1110'))}
    $b = @{Root='.'; ScriptId='private-b'; TargetKey=$target; AccountKey=$account
           Frames=@((New-TestFrame 'weekly.png' '0000'), (New-TestFrame 'other.png' '1010'))}
    $inspect = @('--manifest', $manifest)
    ConvertTo-Json -InputObject @($a,$b) -Depth 8 | Set-Content -LiteralPath $manifest
    $ok = Invoke-FrameTest 0 $inspect
    if ($ok.Groups -ne 2 -or $ok.Frames -ne 4 -or $ok.FailedGroups) { throw 'Wrong summary' }

    $wrong = $a.Clone()
    $wrong.AccountKey = [guid]::NewGuid().ToString('N')
    $bad = $a.Clone()
    $bad.Frames = @(
        New-TestFrame 'after.png' '1101'
        New-TestFrame 'renamed.png' '1110'
        New-TestFrame 'missing.png' '0000'
        New-TestFrame 'custom/../after.png' '1110'
        @{File='weekly.png'; Expect=@{PanelMatched=$false}}
        New-TestFrame 'before.png' '1101'
    )
    $missing = $a.Clone()
    $missing.Root = 'missing'
    $native = $a.Clone()
    $native.ScriptId = 'm7a'
    $native.AccountKey = $native.NativeKey = 'ABCDEF0123456789'
    $extraKey = $a.Clone()
    $extraKey.NativeKey = 'current'
    ConvertTo-Json -InputObject @($wrong,$bad,$missing,$native,$extraKey,$b) -Depth 8 | Set-Content -LiteralPath $manifest
    $rows = @(Invoke-FrameTest 1 $inspect)
    $last = $rows[-1]
    if ($rows[0].Group -ne 1 -or $rows[0].Error -ne 'group-or-binding' -or
        ($rows[1..5].Index -join ',') -ne '1,2,3,4,5' -or $rows[1].Error -ne 'mismatch' -or
        $rows[2].Error -ne 'reference-frame' -or $rows[6].Group -ne 3 -or
        $rows[7].Group -ne 4 -or $rows[7].Error -ne 'group-or-binding' -or
        $rows[8].Group -ne 5 -or $last.FailedGroups -ne 5 -or
        $last.FailedFrames -ne 5 -or $last.Frames -ne 8) { throw 'Unexpected failure handling or skipped later group' }
    '[]' | Set-Content -LiteralPath $manifest
    Invoke-FrameTest 2 $inspect

    Save-ClientSample 'ref-large' '1110' 1 96 -reportHeight 720
    Save-ClientSample 'before-large' '1101' 2 96 -reportHeight 720
    Save-ClientSample 'post' '1110' 3 96 -reportHeight 720
    Save-ClientSample 'post-dpi' '1110' 3 300
    Save-ClientSample 'pre' '1101' 4 144
    Save-ClientSample 'other-large' '1010' 5 96
    Save-ClientSample 'not-daily' '0110' 6 96
    Save-ClientSample 'wrong-aspect' '0110' 7 96 2163
    Save-ClientSample 'ref-wide' '1110' 1 96 1440 3440 535
    Save-ClientSample 'before-wide' '1101' 2 96 1440 3440 535
    Save-ClientSample 'wide' '1110' 3 144 1440 3440
    foreach ($name in 'ref-large.jpg','before-large.jpg','ref-wide.jpg','before-wide.jpg') {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $profiles
    }
    Copy-Item -LiteralPath (Join-Path $root 'post.jpg') -Destination (Join-Path $root 'fake.png')
    foreach ($size in 'large','wide') {
        $areas = 40,152,264,376 | ForEach-Object { @{File="ref-$size.jpg"; X=$_; Y=40; Width=64; Height=64} }
        $areas[3].File = "before-$size.jpg"
        $binding = @{TargetKey=$target; Enabled=$true; AccountKey=$account; Identity=@($areas[1])}
        @{ScriptId="private-$size"; Bindings=@($binding); Panel=@($areas[0]); Claimed=@($areas[2]); Pending=@($areas[3])} |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $profiles "private-$size.json")
    }
    $cases = $a.Clone()
    $cases.ScriptId = 'private-large'
    $cases.Frames = @(
        New-TestFrame 'post.png' '1110' 'client-png'
        New-TestFrame 'post-dpi.png' '1110' 'client-png'
        New-TestFrame 'post.jpg' '1110'
        New-TestFrame 'pre.png' '1101' 'client-png'
        New-TestFrame 'other-large.png' '1010' 'client-png'
        New-TestFrame 'not-daily.png' '0000' 'client-png'
    )
    $tiny = $a.Clone()
    $tiny.Frames = @(New-TestFrame 'after.png' '1110' 'client-png')
    $wide = $a.Clone()
    $wide.ScriptId = 'private-wide'
    $wide.Frames = @(New-TestFrame 'wide.png' '1110' 'client-png')
    ConvertTo-Json -InputObject @($cases,$tiny,$wide) -Depth 8 | Set-Content -LiteralPath $manifest
    $ok = Invoke-FrameTest 0 $inspect
    if ($ok.Groups -ne 3 -or $ok.Frames -ne 8 -or $ok.FailedFrames) { throw 'Client conversion mismatch' }

    $invalid = $cases.Clone()
    $invalid.Frames = @(
        New-TestFrame 'post.png' '0000'
        New-TestFrame 'after.png' '0000' 'client-png'
        New-TestFrame 'wrong-aspect.png' '0000' 'client-png'
        New-TestFrame 'post.jpg' '1110' 'client-png'
        New-TestFrame 'fake.png' '1110' 'client-png'
        New-TestFrame 'post.png' '1110' 'unknown'
        New-TestFrame 'ref-large.png' '1110' 'client-png'
    )
    $calibration = $cases.Clone()
    $calibration.CalibrationSourceSha256 = @(
        (Get-FileHash -LiteralPath (Join-Path $root 'pre.png')).Hash
        (Get-FileHash -LiteralPath (Join-Path $root 'post.jpg')).Hash.ToLowerInvariant()
    )
    $calibration.Frames = @(
        New-TestFrame 'pre.png' '1101' 'client-png'
        New-TestFrame 'post-dpi.png' '1110' 'client-png'
    )
    $badHash = $cases.Clone()
    $badHash.CalibrationSourceSha256 = @('incomplete')
    ConvertTo-Json -InputObject @($invalid,$calibration,$badHash,$cases) -Depth 8 | Set-Content -LiteralPath $manifest
    $rows = @(Invoke-FrameTest 1 $inspect)
    $expected = @('size-mismatch') * 3 + @('invalid-input') * 3 + @('reference-frame') * 3 + @('group-or-binding')
    if (($rows[0..9].Error -join ',') -ne ($expected -join ',') -or $rows[-1].FailedGroups -ne 3 -or
        $rows[-1].FailedFrames -ne 9 -or $rows[-1].Frames -ne 15) { throw 'Bad input passed as a valid observation' }

    $single = Invoke-FrameTest 0 @($root,'private-a',$target,'-',(Join-Path $root 'after.png'))
    if ($single.Mode -ne 'simulation' -or !$single.Observation.ClaimedMatched -or
        (Test-Path -LiteralPath (Join-Path $root 'state.json')) -or
        (Test-Path -LiteralPath (Join-Path $root 'logs'))) { throw 'Legacy output or read-only check failed' }
    # An empty history, cached claim flags and retained counts cannot prove completion.
    $now = [DateTimeOffset]::Now
    $hour = ($now.Hour + 12) % 24
    $date = $now.AddHours(-$hour).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
    $receipts = @('--receipts', $root, $date, 'private-a,private-b')
    Invoke-FrameTest 2 $receipts
    if (Test-Path (Join-Path $root 'logs')) { throw 'Read created a report folder' }
    $script = @{RunTask='daily'; DesktopTargetEnabled=$true; PreferredSessionMode='MainDesktop'}
    $scope = @{ScriptId='private-a'; TaskName='daily'; TargetKey=$target; AccountKey=$account; GameDay=$date; ResetHour=$hour}
    $attempt = @{AttemptId=[guid]::NewGuid(); Scope=$scope}
    $state = Join-Path $root 'state.json'
    $history = Join-Path $root 'logs/reports/history.json'
    [void][IO.Directory]::CreateDirectory((Split-Path $history))
    @{AddedProjectIds=@('private-a','private-b'); Scripts=@{'private-a'=$script; 'private-b'=$script}
        DailyResetHour=$hour; ClearedAttempts=@($attempt,$attempt)} | ConvertTo-Json -Depth 6 | Set-Content $state
    $cached = @{ScriptId='private-b'; Completed=$true; ScreenshotMatched=$true}
    $lost = @{ScriptId='private-b'; StartedAt=$now; ClaimReason='dispatch-unverified'}
    ConvertTo-Json -InputObject @(@{Items=@($cached)}) -Depth 6 | Set-Content $history
    $before = (Get-FileHash $state,$history).Hash -join ','
    $rows = @(Invoke-FrameTest 1 $receipts)
    if ($rows.Count -ne 2 -or $rows[0].Mode -ne 'receipts' -or $rows[0].Index -ne 1 -or
        $rows[0].RunCount -ne 1 -or $rows[0].Result -ne 'count-only' -or
        $rows[1].RunCount -ne 0 -or $rows[1].Result -ne 'unknown' -or $rows[1].Unfinished) { throw 'Unexpected receipt result' }
    Invoke-FrameTest 2 @('--receipts', $root, $date, 'private-a,PRIVATE-A')
    Invoke-FrameTest 2 @('--receipts', $root, $date, '--unknown')
    Invoke-FrameTest 2 ($receipts + '--run-queue')
    if ($before -ne ((Get-FileHash $state,$history).Hash -join ',')) { throw 'Audit changed its inputs' }
    ConvertTo-Json -InputObject @(@{Items=@($cached,$lost)}) -Depth 6 | Set-Content $history
    $rows = @(Invoke-FrameTest 1 $receipts)
    if ($rows[0].Unfinished -or !$rows[1].Unfinished -or $rows[1].Result -ne 'unfinished') { throw 'Lost unresolved request' }
    'PASS: binding, client PNG, DPI, size, report JPEG, calibration reuse, invalid input, continuation, legacy CLI, receipts'
} finally {
    $resolved = [IO.DirectoryInfo]::new($root)
    if ($resolved.Exists -and $resolved.Parent.FullName -eq [IO.DirectoryInfo]::new($temp).FullName.TrimEnd('\') -and
        $resolved.Name -match '^claim-test-[a-f0-9]{32}$') { Remove-Item -LiteralPath $resolved.FullName -Recurse -Force }
}
