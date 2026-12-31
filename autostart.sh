#!/system.ro/bin/sh
# ---------------------------------------------------------------------------
# l09g-uart-root : optional persistent, KEY-ONLY SSH hook
#
# The stock GVA/Cast firmware runs /data/autostart.sh on every boot, so this
# file is how you make root access survive a reboot. It starts a dropbear SSH
# server on port 2222, authenticated by PUBLIC KEY ONLY (no password login,
# no telnet, no open backdoor).
#
# YOU MUST PROVIDE, on the device, before this runs:
#   /data/uartroot/bin/dropbear          -> a static aarch64 dropbear binary
#                                           (symlink dropbear/dropbearkey ->
#                                            dropbearmulti, or a real binary)
#   /data/ssh/authorized_keys            -> YOUR OWN SSH public key(s)
#
# This file ships WITHOUT any keys and WITHOUT any binary on purpose:
# bring your own. See README.md -> "Постоянный SSH / Persistent SSH".
# ---------------------------------------------------------------------------
exec >>/data/autostart.log 2>&1
echo "=== autostart $(/sbin/busybox date) ==="
sleep 20

D=/data/uartroot
BB=/sbin/busybox

# ---------------------------------------------------------------------------
# Optional OTA block. Set BLOCK_OTA=0 to skip it.
# Stops the firmware from auto-updating itself (an OTA would wipe root).
# Reversible, and it does NOT touch cast_receiver, so casting keeps working.
#   - update_engine (Cast/Omaha updater) fetches from tools.google.com, so we
#     pin that host to 127.0.0.1 in /etc/hosts. localhost is kept; google.com
#     as a whole is NOT blocked (that would break Cast / the assistant).
#   - ota_service (Xiaomi's /bin/mi_ota_service) -> stop + kill.
#   - drop any firmware image already staged for install.
# ---------------------------------------------------------------------------
BLOCK_OTA=1
if [ "$BLOCK_OTA" = "1" ]; then
    stop ota_service 2>/dev/null
    $BB killall -9 mi_ota_service 2>/dev/null
    # Deterministic rewrite: the stock /etc/hosts has no trailing newline, so a
    # naive '>>' append would glue the new entry onto the localhost line.
    $BB printf '%s\n' '127.0.0.1 localhost' '127.0.0.1 tools.google.com' > /etc/hosts
    stop update_engine 2>/dev/null
    $BB rm -f /data/chrome/cache/ota.zip 2>/dev/null
    echo "OTA block applied"
fi

# The ramfs root is writable but sparse: no /etc/passwd, /etc/group or
# /etc/shells. dropbear refuses login for a user it cannot resolve, so we
# create the minimal account database first. (This is why key-only SSH failed
# until these files existed.)
$BB chmod 755 / 2>/dev/null
$BB mkdir -p /root/.ssh "$D/hostkeys" /run /etc 2>/dev/null
$BB test -f /etc/passwd || $BB printf '' > /etc/passwd
$BB grep -q '^root:' /etc/passwd 2>/dev/null || $BB printf 'root:x:0:0:root:/root:/bin/sh\n' >> /etc/passwd
$BB grep -q '^root:' /etc/group  2>/dev/null || $BB printf 'root:x:0:\n' >> /etc/group
$BB grep -q '^/bin/sh$' /etc/shells 2>/dev/null || $BB printf '%s\n' /bin/sh /bin/ash >> /etc/shells

# Install the authorized key(s) you placed in /data/ssh/authorized_keys.
$BB cp /data/ssh/authorized_keys /root/.ssh/authorized_keys 2>/dev/null
$BB chmod 700 /root /root/.ssh "$D/hostkeys" 2>/dev/null
$BB chmod 600 /root/.ssh/authorized_keys 2>/dev/null
$BB chown -R 0:0 /root 2>/dev/null
$BB mkdir -p /dev/pts 2>/dev/null
$BB mount -t devpts devpts /dev/pts 2>/dev/null

# Need a dropbear binary; otherwise just stop here.
if ! $BB test -x "$D/bin/dropbear"; then
    echo "no dropbear binary at $D/bin/dropbear -- SSH not started"
    echo "=== done ==="
    exit 0
fi

# Generate a host key on first run.
if ! $BB test -s "$D/hostkeys/ed25519"; then
    "$D/bin/dropbearkey" -t ed25519 -f "$D/hostkeys/ed25519" >>/data/autostart.log 2>&1
    echo "hostkey generated rc=$?"
fi

# Key-only SSH: -s disables password auth, -D reads authorized_keys from dir.
"$D/bin/dropbear" -F -E -s -D /root/.ssh -r "$D/hostkeys/ed25519" -p 2222 -P /run/uartroot-ssh.pid 2>>/data/dropbear.log &
echo "dropbear started pid=$!"
echo "=== done ==="
