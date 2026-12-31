// l09g-uart-root  --  automated UART root + installer for the Xiaomi Mi Smart
//                    Speaker (model L09G, board AS09A)
//
// Standalone Windows console app. Compiles with the C# compiler that ships
// with .NET Framework (csc.exe, present on every Windows 10/11), so the
// resulting .exe needs NO installation on the target PC.
//
// MODES
//   (default)   catch U-Boot, boot with rdinit=sh -> interactive ROOT shell
//   --monitor   just open a serial terminal
//   --install --pubkey <file>
//               after rooting, install PERSISTENT key-only SSH (:2222) + an
//               OTA block onto /data, so root survives reboots. The dropbear
//               binary is bundled inside this .exe; you provide your own SSH
//               public key. Nothing in the stock system partition is changed.
//
// Build:
//   csc /optimize+ /out:l09g-uart-root.exe /r:System.Management.dll ^
//       /resource:installer\dropbearmulti,dropbearmulti ^
//       /resource:autostart.sh,autostart.sh src\Program.cs
//
// Ctrl+]  leaves the interactive terminal.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace L09gUartRoot
{
    internal static class Program
    {
        // sha256 of the bundled dropbear (static aarch64, Dropbear, from the
        // SpeakerLab AS09A toolkit). Verified on-device after transfer.
        private const string DropbearSha256 =
            "15579bf4482e90642a8ec42885c95f718fc1b67657760014f1bd72b101d1d133";

        private static void Info(string m) { WriteColor("[*] " + m, ConsoleColor.Cyan); }
        private static void Ok(string m)   { WriteColor("[+] " + m, ConsoleColor.Green); }
        private static void Warn(string m) { WriteColor("[!] " + m, ConsoleColor.Yellow); }
        private static void Err(string m)  { WriteColor("[x] " + m, ConsoleColor.Red); }

        private static void WriteColor(string m, ConsoleColor c)
        {
            ConsoleColor old = Console.ForegroundColor;
            Console.ForegroundColor = c;
            Console.WriteLine(m);
            Console.ForegroundColor = old;
        }

        private static int Main(string[] args)
        {
            string port = null;
            int baud = 115200;
            bool monitor = false;
            bool install = false;
            string pubkeyPath = null;
            string bootCmd = "run storeboot";
            int timeoutSec = 120;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                switch (a)
                {
                    case "--port": case "-p":    port = args[++i]; break;
                    case "--baud": case "-b":    baud = int.Parse(args[++i]); break;
                    case "--monitor": case "-m": monitor = true; break;
                    case "--install": case "-i": install = true; break;
                    case "--pubkey": case "-k":  pubkeyPath = args[++i]; break;
                    case "--bootcmd":            bootCmd = args[++i]; break;
                    case "--timeout": case "-t": timeoutSec = int.Parse(args[++i]); break;
                    case "--help": case "-h": case "/?":
                        PrintHelp(); return 0;
                    default:
                        Warn("Unknown argument: " + args[i]); break;
                }
            }

            Console.WriteLine("l09g-uart-root  --  Xiaomi L09G / AS09A UART root helper");
            Console.WriteLine("---------------------------------------------------------");

            string pubkey = null;
            if (install)
            {
                if (string.IsNullOrEmpty(pubkeyPath))
                {
                    Err("--install requires --pubkey <path-to-your-id_ed25519.pub>");
                    Pause(); return 1;
                }
                try { pubkey = ReadPublicKey(pubkeyPath); }
                catch (Exception ex) { Err("pubkey: " + ex.Message); Pause(); return 1; }
                Ok("Public key loaded (" + pubkey.Split('\n').Length + " key line(s)).");
            }

            if (string.IsNullOrEmpty(port))
            {
                port = FindSerialPort();
                if (port != null) Ok("Auto-detected serial port: " + port);
                else { Err("No serial port found. Plug in the USB-TTL adapter, or pass --port COMx."); Pause(); return 1; }
            }

            SerialPort sp = null;
            try
            {
                sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One);
                sp.ReadTimeout = 200;
                sp.WriteTimeout = 2000;
                sp.Encoding = Encoding.GetEncoding("ISO-8859-1");
                sp.Open();
                Thread.Sleep(150);
                sp.DiscardInBuffer(); sp.DiscardOutBuffer();
                Ok(string.Format("Opened {0} @ {1} 8N1", port, baud));

                if (monitor) { InteractiveConsole(sp); return 0; }

                if (!CatchUboot(sp, timeoutSec))
                {
                    Warn("Did not auto-detect the prompt in time.");
                    if (!ConfirmPrompt(sp))
                    {
                        Err("No U-Boot prompt. Power-cycle and try again (start this FIRST, then power on).");
                        Pause(); return 2;
                    }
                }
                Ok("U-Boot prompt detected.");
                InjectRoot(sp, bootCmd);

                if (!install)
                {
                    InteractiveConsole(sp);
                    return 0;
                }

                // ---- installer ----
                int rc = RunInstaller(sp, pubkey);
                if (rc == 0)
                {
                    Ok("INSTALL COMPLETE. Power-cycle the speaker; on the next normal boot it will");
                    Ok("start key-only SSH on port 2222 and apply the OTA block.");
                }
                else Err("Install failed (rc=" + rc + "). Nothing in the stock firmware was changed; power-cycle to boot normally.");
                Pause();
                return rc;
            }
            catch (Exception ex) { Err(ex.Message); Pause(); return 3; }
            finally
            {
                if (sp != null && sp.IsOpen) sp.Close();
                Console.WriteLine("Serial port closed.");
            }
        }

        // ---------------- installer ----------------
        private static int RunInstaller(SerialPort sp, string pubkey)
        {
            byte[] dropbear  = GetResource("dropbearmulti");
            byte[] autostart = GetResource("autostart.sh");
            if (dropbear == null)  { Err("bundled dropbear resource missing (bad build)"); return 10; }
            if (autostart == null) { Err("bundled autostart.sh resource missing (bad build)"); return 10; }

            Info("Waiting for the root shell to come up (kernel boot)...");
            if (!WaitForShell(sp, 90))
            {
                Err("Root shell did not respond. Power-cycle and retry.");
                return 11;
            }
            Ok("Root shell is up.");

            // Quiet the tty echo and set up a usable environment.
            SendLine(sp, "/sbin/busybox stty -echo 2>/dev/null");
            SendLine(sp, "B=/sbin/busybox");
            SendLine(sp, "$B mount -t proc proc /proc 2>/dev/null; $B mount -t sysfs sysfs /sys 2>/dev/null; $B mount -t devtmpfs devtmpfs /dev 2>/dev/null; $B mdev -s 2>/dev/null");
            if (!Mark(sp, "STEP_ENV", 15000)) { Err("env setup timed out"); return 12; }
            Ok("Mounted /proc /sys /dev.");

            // Find the 'data' mtd, attach UBI and mount it. Runtime /data == <mnt>/.data
            SendLine(sp, "MT=$($B grep '\"data\"' /proc/mtd | $B sed 's/mtd\\([0-9]*\\).*/\\1/')");
            SendLine(sp, "$B echo \"datamtd=[$MT]\"");
            SendLine(sp, "$B mkdir -p /mnt/cache 2>/dev/null");
            SendLine(sp, "$B ubiattach /dev/ubi_ctrl -m $MT -d $MT 2>/dev/null; $B mount -t ubifs /dev/ubi${MT}_0 /mnt/cache 2>/dev/null && $B echo MOUNTED || $B echo MOUNTFAIL");
            string env = ReadUntilAny(sp, new[] { "MOUNTED", "MOUNTFAIL" }, 20000);
            if (env.Contains("MOUNTFAIL") || !env.Contains("MOUNTED"))
            {
                Err("Could not mount the data (UBI) partition. See output above.");
                return 13;
            }
            Ok("Data partition mounted.");

            SendLine(sp, "D=/mnt/cache/.data");
            SendLine(sp, "$B mkdir -p $D/uartroot/bin $D/uartroot/hostkeys $D/ssh 2>/dev/null");
            SendLine(sp, "$B rm -f $D/uartroot/bin/dropbearmulti 2>/dev/null");

            // authorized_keys (small) + autostart.sh via base64
            Info("Writing authorized_keys and autostart.sh...");
            WriteFileB64(sp, "$D/ssh/authorized_keys", Encoding.ASCII.GetBytes(pubkey.TrimEnd() + "\n"));
            WriteFileB64(sp, "$D/autostart.sh", autostart);
            SendLine(sp, "$B chmod 755 $D/autostart.sh 2>/dev/null; $B chmod 600 $D/ssh/authorized_keys 2>/dev/null");
            if (!Mark(sp, "STEP_SMALL", 15000)) { Err("writing small files timed out"); return 14; }
            Ok("authorized_keys + autostart.sh written.");

            // dropbear binary (big) -> chunked base64 with on-device verify
            Info("Transferring dropbear (" + dropbear.Length + " bytes) over UART, this takes ~30s...");
            string F = "$D/uartroot/bin/dropbearmulti";
            if (!TransferBig(sp, F, dropbear, DropbearSha256))
            {
                Err("dropbear transfer failed sha256 verification after retries.");
                return 15;
            }
            SendLine(sp, "$B chmod 755 " + F + "; $B ln -sf dropbearmulti $D/uartroot/bin/dropbear; $B ln -sf dropbearmulti $D/uartroot/bin/dropbearkey");
            if (!Mark(sp, "STEP_DB", 15000)) { Err("finalizing dropbear timed out"); return 16; }
            Ok("dropbear installed and verified.");

            // flush + unmount
            SendLine(sp, "$B sync; $B umount /mnt/cache 2>/dev/null; $B ubidetach /dev/ubi_ctrl -m $MT 2>/dev/null");
            Mark(sp, "STEP_FIN", 20000);
            Ok("Synced and unmounted /data.");
            return 0;
        }

        // Write a file on the device from bytes, via one-or-more base64 chunks.
        private static void WriteFileB64(SerialPort sp, string devPath, byte[] data)
        {
            string b64 = Convert.ToBase64String(data);
            bool first = true;
            foreach (string chunk in Chunks(b64, 512))
            {
                string op = first ? ">" : ">>";
                SendLine(sp, "$B printf %s '" + chunk + "'|$B base64 -d" + op + devPath);
                first = false;
                DrainDiscard(sp, 6);
            }
        }

        // Transfer a large blob with paced ACKs, then verify sha256 on device. Retries.
        private static bool TransferBig(SerialPort sp, string devPath, byte[] data, string wantSha)
        {
            string b64 = Convert.ToBase64String(data);
            List<string> chunks = Chunks(b64, 512);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                SendLine(sp, "$B rm -f " + devPath + " 2>/dev/null");
                DrainDiscard(sp, 50);
                int n = 0;
                foreach (string c in chunks)
                {
                    string op = (n == 0) ? ">" : ">>";
                    SendLine(sp, "$B printf %s '" + c + "'|$B base64 -d" + op + devPath);
                    n++;
                    DrainDiscard(sp, 4);
                    if ((n % 32) == 0)
                    {
                        SendLine(sp, "$B echo A" + n);
                        if (!WaitFor(sp, "A" + n, 6000, false))
                        {
                            // resync: drain and continue; if it keeps failing the sha check will catch it
                            DrainDiscard(sp, 50);
                        }
                        if ((n % 512) == 0) Console.Write(".");
                    }
                }
                Console.WriteLine();
                // verify
                SendLine(sp, "$B sha256sum " + devPath);
                string resp = ReadFor(sp, 15000);
                Match m = Regex.Match(resp, "([0-9a-f]{64})");
                if (m.Success && string.Equals(m.Groups[1].Value, wantSha, StringComparison.OrdinalIgnoreCase))
                    return true;
                Warn("sha256 mismatch (attempt " + attempt + "); retrying transfer...");
            }
            return false;
        }

        private static List<string> Chunks(string s, int size)
        {
            var list = new List<string>();
            for (int i = 0; i < s.Length; i += size)
                list.Add(s.Substring(i, Math.Min(size, s.Length - i)));
            return list;
        }

        // Send a marker and wait for it (confirms the device processed prior lines).
        private static bool Mark(SerialPort sp, string tag, int timeoutMs)
        {
            SendLine(sp, "$B echo " + tag);
            return WaitFor(sp, tag, timeoutMs, false);
        }

        private static bool WaitForShell(SerialPort sp, int timeoutSec)
        {
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSec);
            int tick = 0;
            while (DateTime.Now < deadline)
            {
                SendLine(sp, "echo RDY_$$X");
                if (WaitFor(sp, "RDY_", 1500, false)) return true;
                if ((tick++ % 5) == 0) Console.Write(".");
            }
            Console.WriteLine();
            return false;
        }

        // ---------------- serial primitives ----------------
        private static void SendLine(SerialPort sp, string s) { sp.Write(s + "\n"); }

        private static void DrainDiscard(SerialPort sp, int ms)
        {
            Thread.Sleep(ms);
            try { if (sp.BytesToRead > 0) sp.ReadExisting(); } catch { }
        }

        private static bool WaitFor(SerialPort sp, string marker, int timeoutMs, bool echo)
        {
            var sb = new StringBuilder();
            DateTime deadline = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < deadline)
            {
                if (sp.BytesToRead > 0)
                {
                    string c = sp.ReadExisting();
                    if (echo) Console.Write(c);
                    sb.Append(c);
                    if (sb.Length > 8192) sb.Remove(0, sb.Length - 4096);
                    if (sb.ToString().Contains(marker)) return true;
                }
                else Thread.Sleep(4);
            }
            return false;
        }

        private static string ReadFor(SerialPort sp, int timeoutMs)
        {
            var sb = new StringBuilder();
            DateTime deadline = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < deadline)
            {
                if (sp.BytesToRead > 0) sb.Append(sp.ReadExisting());
                else Thread.Sleep(4);
            }
            return sb.ToString();
        }

        private static string ReadUntilAny(SerialPort sp, string[] markers, int timeoutMs)
        {
            var sb = new StringBuilder();
            DateTime deadline = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < deadline)
            {
                if (sp.BytesToRead > 0)
                {
                    sb.Append(sp.ReadExisting());
                    string s = sb.ToString();
                    foreach (string mk in markers) if (s.Contains(mk)) return s;
                }
                else Thread.Sleep(4);
            }
            return sb.ToString();
        }

        // ---------------- root / catch (shared) ----------------
        private static bool CatchUboot(SerialPort sp, int timeoutSec)
        {
            Info("Waiting for U-Boot. POWER-CYCLE the speaker now (unplug, wait 2s, replug).");
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSec);
            string tail = "";
            while (DateTime.Now < deadline)
            {
                try { sp.Write("\r\n"); } catch { }
                Thread.Sleep(20);
                if (sp.BytesToRead > 0)
                {
                    string chunk = sp.ReadExisting();
                    Console.Write(chunk);
                    tail += chunk;
                    if (tail.Length > 3000) tail = tail.Substring(tail.Length - 1500);
                    string[] lines = tail.Split('\n');
                    string last = lines[lines.Length - 1].TrimEnd();
                    if (last.Length < 48 && Regex.IsMatch(last, @"#\s*$")) return true;
                }
            }
            return false;
        }

        private static bool ConfirmPrompt(SerialPort sp)
        {
            try { sp.DiscardInBuffer(); } catch { }
            sp.Write("\r\n");
            Thread.Sleep(400);
            string resp = sp.BytesToRead > 0 ? sp.ReadExisting() : "";
            return Regex.IsMatch(resp, @"#\s*$");
        }

        private static void InjectRoot(SerialPort sp, string bootCmd)
        {
            Info("At U-Boot prompt. Injecting rdinit root boot...");
            sp.Write("setenv bootargs ${bootargs} rdinit=/sbin/busybox -- sh -s\r\n");
            Thread.Sleep(300);
            sp.Write(bootCmd + "\r\n");
            Thread.Sleep(300);
            Ok("Boot command sent; kernel is booting into a root shell.");
        }

        private static void InteractiveConsole(SerialPort sp)
        {
            Console.WriteLine();
            WriteColor("============ interactive serial console (Ctrl+] to quit) ============", ConsoleColor.Magenta);
            Console.WriteLine();
            while (true)
            {
                try
                {
                    if (sp.BytesToRead > 0) Console.Write(sp.ReadExisting());
                    while (Console.KeyAvailable)
                    {
                        ConsoleKeyInfo k = Console.ReadKey(true);
                        if ((k.Modifiers & ConsoleModifiers.Control) != 0 && k.Key == ConsoleKey.Oem6)
                        { WriteColor("\n[console closed]", ConsoleColor.Magenta); return; }
                        if (k.Key == ConsoleKey.Enter)          sp.Write("\r");
                        else if (k.Key == ConsoleKey.Backspace) sp.Write("\x7f");
                        else if (k.Key == ConsoleKey.Tab)       sp.Write("\t");
                        else if (k.KeyChar != '\0')             sp.Write(k.KeyChar.ToString());
                    }
                    Thread.Sleep(12);
                }
                catch (Exception ex) { Err(ex.Message); return; }
            }
        }

        // ---------------- helpers ----------------
        private static string FindSerialPort()
        {
            const string pat = "CH340|CH341|USB-SERIAL|USB Serial|CP210|CP2102|FT232|FTDI|Prolific|Silicon Labs";
            string firstAny = null;
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        string name = Convert.ToString(mo["Name"]);
                        if (string.IsNullOrEmpty(name)) continue;
                        Match m = Regex.Match(name, @"\((COM\d+)\)");
                        if (!m.Success) continue;
                        string com = m.Groups[1].Value;
                        if (firstAny == null) firstAny = com;
                        if (Regex.IsMatch(name, pat, RegexOptions.IgnoreCase)) return com;
                    }
                }
            }
            catch { }
            if (firstAny != null) return firstAny;
            string[] ports = SerialPort.GetPortNames();
            return ports.Length > 0 ? ports[0] : null;
        }

        private static string ReadPublicKey(string path)
        {
            string[] lines = File.ReadAllLines(path);
            var keys = new List<string>();
            foreach (string ln in lines)
            {
                string t = ln.Trim();
                if (t.StartsWith("ssh-") || t.StartsWith("ecdsa-") || t.StartsWith("sk-"))
                    keys.Add(t);
            }
            if (keys.Count == 0) throw new Exception("no valid SSH public key line found in " + path);
            return string.Join("\n", keys.ToArray());
        }

        private static byte[] GetResource(string name)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string rn in asm.GetManifestResourceNames())
            {
                if (rn == name || rn.EndsWith("." + name) || rn.EndsWith(name))
                {
                    using (Stream s = asm.GetManifestResourceStream(rn))
                    using (var ms = new MemoryStream())
                    { s.CopyTo(ms); return ms.ToArray(); }
                }
            }
            return null;
        }

        private static void PrintHelp()
        {
            Console.WriteLine(
@"l09g-uart-root -- automated UART root + installer for Xiaomi L09G / AS09A

  l09g-uart-root.exe                       root: drop into a root shell over UART
  l09g-uart-root.exe --port COM10          use an explicit serial port
  l09g-uart-root.exe --monitor             just open a serial terminal
  l09g-uart-root.exe --install --pubkey my_key.pub
                                           root, then INSTALL persistent key-only
                                           SSH (:2222) + an OTA block onto /data
  options: --baud 115200  --bootcmd ""run storeboot""  --timeout 120

  Ctrl+]  leaves the interactive terminal.");
        }

        private static void Pause()
        {
            Console.WriteLine();
            Console.Write("Press any key to close...");
            try { Console.ReadKey(true); } catch { }
            Console.WriteLine();
        }
    }
}
