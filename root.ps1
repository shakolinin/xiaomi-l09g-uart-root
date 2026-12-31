<#
  l09g-uart-root  --  automated UART root for the Xiaomi Mi Smart Speaker (model L09G, board AS09A)

  WHAT IT DOES
    Opens the USB-TTL serial adapter, interrupts the U-Boot autoboot countdown,
    and boots the stock kernel with `rdinit=/sbin/busybox -- sh` so the FIRST
    process (PID 1 / init) is a shell. Because init always runs as uid 0, you
    land in a root shell over the serial console -- no password, no exploit.
    Then it hands you an interactive serial terminal.

  REQUIREMENTS
    - Windows 10/11, Windows PowerShell 5.1 or PowerShell 7+
    - A 3.3V USB-TTL adapter (CH340 / CP2102 / FT232 ...), wired to the board
      (see README.md -> "Пайка и подключение")
    - You OWN the device. This is a device-owner / right-to-repair tool.

  USAGE
    powershell -ExecutionPolicy Bypass -File .\root.ps1              # auto-detect port
    powershell -ExecutionPolicy Bypass -File .\root.ps1 -Port COM10  # explicit port
    powershell -ExecutionPolicy Bypass -File .\root.ps1 -Monitor     # just open a serial terminal

  Press Ctrl+]  to leave the interactive terminal.

  No warranty. You can always recover with a factory reset / firmware reflash;
  nothing here overwrites the stock system partition.
#>
[CmdletBinding()]
param(
    [string]$Port,
    [int]$Baud = 115200,
    [switch]$Monitor,
    # U-Boot command that boots the stock kernel on this board. AS09A uses
    # "run storeboot". Generic U-Boot usually uses "boot" or "bootcmd".
    [string]$BootCmd = 'run storeboot',
    [int]$CatchTimeoutSec = 120
)

$ErrorActionPreference = 'Stop'

function Write-Step($msg)  { Write-Host "[*] $msg" -ForegroundColor Cyan }
function Write-Ok($msg)    { Write-Host "[+] $msg" -ForegroundColor Green }
function Write-Warn2($msg) { Write-Host "[!] $msg" -ForegroundColor Yellow }
function Write-Err2($msg)  { Write-Host "[x] $msg" -ForegroundColor Red }

function Find-SerialPort {
    # Prefer a known USB-TTL bridge; fall back to any COM device.
    $pat = 'CH340|CH341|USB-SERIAL|USB Serial|CP210|CP2102|FT232|FTDI|Prolific|Silicon Labs'
    $cand = @()
    try {
        $cand = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '\((COM\d+)\)' }
    } catch { }
    $bridge = $cand | Where-Object { $_.Name -match $pat }
    $pick = if ($bridge) { $bridge } else { $cand }
    foreach ($d in $pick) {
        if ($d.Name -match '\((COM\d+)\)') { return $Matches[1] }
    }
    return $null
}

function Open-Serial($name, $baud) {
    $sp = New-Object System.IO.Ports.SerialPort $name, $baud, ([System.IO.Ports.Parity]::None), 8, ([System.IO.Ports.StopBits]::One)
    $sp.ReadTimeout  = 200
    $sp.WriteTimeout = 1000
    $sp.NewLine = "`n"
    $sp.Open()
    Start-Sleep -Milliseconds 150
    $sp.DiscardInBuffer()
    $sp.DiscardOutBuffer()
    return $sp
}

function Catch-Uboot($sp, $timeoutSec) {
    Write-Step "Waiting for U-Boot. POWER-CYCLE the speaker now (unplug, wait 2s, replug)."
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    $tail = ''
    while ((Get-Date) -lt $deadline) {
        # Hammer a key to stop the autoboot countdown.
        try { $sp.Write("`r`n") } catch { }
        Start-Sleep -Milliseconds 20
        if ($sp.BytesToRead -gt 0) {
            $chunk = $sp.ReadExisting()
            [Console]::Write($chunk)
            $tail = ($tail + $chunk)
            if ($tail.Length -gt 3000) { $tail = $tail.Substring($tail.Length - 1500) }
            # U-Boot shell prompt: a short line ending in '#'
            $lines = $tail -split "`n"
            $last  = ($lines[-1]).TrimEnd()
            if ($last -match '#\s*$' -and $last.Length -lt 48) {
                return $true
            }
        }
    }
    return $false
}

function Confirm-Prompt($sp) {
    # Send a blank line; a U-Boot prompt echoes back ending with '#'
    $sp.DiscardInBuffer()
    $sp.Write("`r`n")
    Start-Sleep -Milliseconds 400
    $resp = ''
    if ($sp.BytesToRead -gt 0) { $resp = $sp.ReadExisting() }
    return ($resp -match '#\s*$')
}

function Inject-Root($sp, $bootCmd) {
    Write-Step "At U-Boot prompt. Injecting rdinit root boot..."
    # Append rdinit=sh to the existing bootargs, then boot the stock kernel.
    $sp.Write("setenv bootargs `${bootargs} rdinit=/sbin/busybox -- sh -s`r`n")
    Start-Sleep -Milliseconds 300
    $sp.Write("$bootCmd`r`n")
    Start-Sleep -Milliseconds 300
    Write-Ok "Boot command sent. The kernel will now drop into a root shell on this console."
    Write-Warn2 "When you see a '#' prompt and `id` shows uid=0, you are root."
}

function Start-Console($sp) {
    Write-Host ""
    Write-Host "============ interactive serial console (Ctrl+] to quit) ============" -ForegroundColor Magenta
    Write-Host ""
    try {
        while ($true) {
            if ($sp.BytesToRead -gt 0) {
                [Console]::Write($sp.ReadExisting())
            }
            while ([Console]::KeyAvailable) {
                $k = [Console]::ReadKey($true)
                # Ctrl+]  (OEM6) quits
                if (($k.Modifiers -band [ConsoleModifiers]::Control) -and $k.Key -eq [ConsoleKey]::Oem6) {
                    Write-Host "`n[console closed]" -ForegroundColor Magenta
                    return
                }
                if ($k.Key -eq [ConsoleKey]::Enter) { $sp.Write("`r") }
                elseif ($k.Key -eq [ConsoleKey]::Backspace) { $sp.Write([char]127) }
                elseif ($k.Key -eq [ConsoleKey]::Tab) { $sp.Write("`t") }
                elseif ($k.KeyChar) { $sp.Write([string]$k.KeyChar) }
            }
            Start-Sleep -Milliseconds 12
        }
    } catch {
        Write-Err2 $_.Exception.Message
    }
}

# ---------------- main ----------------
Write-Host "l09g-uart-root  --  Xiaomi L09G / AS09A UART root helper" -ForegroundColor White
Write-Host "---------------------------------------------------------" -ForegroundColor DarkGray

if (-not $Port) {
    $Port = Find-SerialPort
    if ($Port) { Write-Ok "Auto-detected serial port: $Port" }
    else {
        Write-Err2 "No serial port found. Plug in the USB-TTL adapter, or pass -Port COMx."
        exit 1
    }
}

$sp = $null
try {
    $sp = Open-Serial $Port $Baud
    Write-Ok "Opened $Port @ $Baud 8N1"

    if ($Monitor) {
        Start-Console $sp
        return
    }

    if (Catch-Uboot $sp $CatchTimeoutSec) {
        Write-Ok "U-Boot prompt detected."
    } else {
        Write-Warn2 "Did not auto-detect the prompt in time."
        Write-Warn2 "If you can see a '#' prompt above, it still worked -- continuing."
        if (-not (Confirm-Prompt $sp)) {
            Write-Err2 "No U-Boot prompt. Power-cycle and try again (the catch window is short)."
            Write-Warn2 "Tip: start this script FIRST, then power the speaker on."
            return
        }
    }

    Inject-Root $sp $BootCmd
    Start-Console $sp
}
finally {
    if ($sp -and $sp.IsOpen) { $sp.Close() }
    Write-Host "Serial port closed." -ForegroundColor DarkGray
}
