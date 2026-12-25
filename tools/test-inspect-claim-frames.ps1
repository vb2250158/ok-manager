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

function New-TestFrame($name, $bits) {
    @{File=$name; Expect=@{PanelMatched=$bits[0] -eq '1'; IdentityMatched=$bits[1] -eq '1'
                           ClaimedMatched=$bits[2] -eq '1'; PendingMatched=$bits[3] -eq '1'}}
}

function Invoke-FrameTest($code, $inputs) {
    $lines = @(dotnet run --file $tool -- @inputs 2>&1)
    if ($LASTEXITCODE -ne $code -or ($lines -join '') -match "$account|private|\.png|claim-test-|ABCDEF0123456789") {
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
        @{ScriptId=$id; Bindings=@($binding); Panel=@($regions[0]); Claimed=@($regions[2]); Pending=@($regions[3])} |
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

    $single = Invoke-FrameTest 0 @($root,'private-a',$target,'-',(Join-Path $root 'after.png'))
    if ($single.Mode -ne 'simulation' -or !$single.Observation.ClaimedMatched -or
        (Test-Path -LiteralPath (Join-Path $root 'state.json')) -or
        (Test-Path -LiteralPath (Join-Path $root 'logs'))) { throw 'Legacy output or read-only check failed' }
    'PASS: independent samples, binding, calibration reuse, missing frames, strict expectations, continuation, legacy CLI'
} finally {
    $resolved = [IO.DirectoryInfo]::new($root)
    if ($resolved.Exists -and $resolved.Parent.FullName -eq [IO.DirectoryInfo]::new($temp).FullName.TrimEnd('\') -and
        $resolved.Name -match '^claim-test-[a-f0-9]{32}$') { Remove-Item -LiteralPath $resolved.FullName -Recurse -Force }
}
