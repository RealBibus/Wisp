param([string[]]$Files)
function ReadVint([byte[]]$b, [long]$pos, [ref]$len) {
    $first = $b[$pos]
    if ($first -eq 0) { $len.Value = 0; return $null }
    $n = 1
    $mask = 0x80
    while ($n -le 8 -and ($first -band $mask) -eq 0) { $n++; $mask = $mask -shr 1 }
    if ($n -gt 8) { $len.Value = 0; return $null }
    $val = [uint64]($first -band ($mask - 1))
    for ($i = 1; $i -lt $n; $i++) { $val = ($val -shl 8) -bor $b[$pos + $i] }
    $len.Value = $n
    return $val
}
function ParseChildren([byte[]]$b, [long]$start, [long]$end, [int]$depth) {
    $pos = $start
    $out = @()
    while ($pos -lt $end -and $depth -lt 6) {
        $idLen = 0
        $id = ReadVint $b $pos ([ref]$idLen)
        if ($idLen -eq 0 -or $null -eq $id) { break }
        $pos += $idLen
        $szLen = 0
        $size = ReadVint $b $pos ([ref]$szLen)
        if ($szLen -eq 0) { break }
        $pos += $szLen
        if ($size -gt ($end - $pos) -or $size -gt 100MB) { $size = $end - $pos }
        $out += [pscustomobject]@{ Id = $id; Pos = $pos; Size = $size }
        $pos += $size
    }
    return $out
}
foreach ($f in $Files) {
    $b = [System.IO.File]::ReadAllBytes($f)
    $total = $b.Length
    $top = ParseChildren $b 0 ([Math]::Min($total, 4096)) 0
    # find Segment
    foreach ($seg in ($top | Where-Object Id -eq 0x18538067)) {
        $segEnd = if ($seg.Size -gt 0) { $seg.Pos + $seg.Size } else { $total }
        $children = ParseChildren $b $seg.Pos $segEnd 1
        foreach ($tr in ($children | Where-Object Id -eq 0x1654AE6B)) {
            $entries = ParseChildren $b $tr.Pos ($tr.Pos + $tr.Size) 2
            foreach ($e in ($entries | Where-Object Id -eq 0xAE)) {
                $sub = ParseChildren $b $e.Pos ($e.Pos + $e.Size) 3
                $vid = $sub | Where-Object Id -eq 0xE0
                if ($vid) {
                    $v2 = ParseChildren $b $vid.Pos ($vid.Pos + $vid.Size) 4
                    $w = ($v2 | Where-Object Id -eq 0xB0)
                    $h = ($v2 | Where-Object Id -eq 0xBA)
                    $codec = ($sub | Where-Object Id -eq 0x86)
                    $cw = ''
                    if ($codec) { $cw = [System.Text.Encoding]::ASCII.GetString($b, $codec.Pos + 1, [Math]::Min([int]$codec.Size - 1, 8)) }
                    $wv = if ($w) { ReadVint $b $w.Pos ([ref]([ref].NewType())) } else { '?' }
                    # read width/height raw (1-2 byte ints)
                    $wRaw = if ($w) { $b[$w.Pos] } else { 0 }
                    if ($w -and $w.Size -gt 1) { $wRaw = ($wRaw -shl 8) -bor $b[$w.Pos + 1] }
                    $hRaw = if ($h) { $b[$h.Pos] } else { 0 }
                    if ($h -and $h.Size -gt 1) { $hRaw = ($hRaw -shl 8) -bor $b[$h.Pos + 1] }
                    Write-Output ("{0}: {1}x{2} codec={3}" -f (Split-Path $f -Leaf), $wRaw, $hRaw, $cw)
                }
            }
        }
    }
}
