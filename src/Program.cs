// l09g-uart-root  --  automated UART root for the Xiaomi Mi Smart Speaker
//                    (model L09G, board AS09A)
//
// Standalone Windows console app. Compiles with the C# compiler that ships
// with .NET Framework (csc.exe, present on every Windows 10/11), so the
// resulting .exe needs NO installation on the target PC.
//
// What it does: opens the USB-TTL serial adapter, interrupts the U-Boot
// autoboot countdown, and boots the stock kernel with
// `rdinit=/sbin/busybox -- sh` so the first process (PID 1 / init) is a shell.
// init always runs as uid 0, so you get a root shell over the serial console.
//
// Build:   csc /optimize+ /out:l09g-uart-root.exe /r:System.Management.dll src\Program.cs
// Usage:   l09g-uart-root.exe                 (auto-detect port)
//          l09g-uart-root.exe --port COM10
//          l09g-uart-root.exe --monitor       (just a serial terminal)
//          Ctrl+]  leaves the interactive terminal.

using System;
using System.IO.Ports;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace L09gUartRoot
{
    internal static class Program
    {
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

            if (string.IsNullOrEmpty(port))
            {
                port = FindSerialPort();
                if (port != null) Ok("Auto-detected serial port: " + port);
                else
                {
                    Err("No serial port found. Plug in the USB-TTL adapter, or pass --port COMx.");
                    Pause();
                    return 1;
                }
            }

            SerialPort sp = null;
            try
            {
                sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One);
                sp.ReadTimeout = 200;
                sp.WriteTimeout = 1000;
                sp.Encoding = Encoding.GetEncoding("ISO-8859-1"); // pass bytes through unchanged
                sp.Open();
                Thread.Sleep(150);
                sp.DiscardInBuffer();
                sp.DiscardOutBuffer();
                Ok(string.Format("Opened {0} @ {1} 8N1", port, baud));

                if (monitor)
                {
                    InteractiveConsole(sp);
                    return 0;
                }

                if (CatchUboot(sp, timeoutSec))
                {
                    Ok("U-Boot prompt detected.");
                }
                else
                {
                    Warn("Did not auto-detect the prompt in time.");
                    Warn("If you can see a '#' prompt above, it still worked -- continuing.");
                    if (!ConfirmPrompt(sp))
                    {
                        Err("No U-Boot prompt. Power-cycle and try again (the catch window is short).");
                        Warn("Tip: start this program FIRST, then power the speaker on.");
                        Pause();
                        return 2;
                    }
                }

                InjectRoot(sp, bootCmd);
                InteractiveConsole(sp);
                return 0;
            }
            catch (Exception ex)
            {
                Err(ex.Message);
                Pause();
                return 3;
            }
            finally
            {
                if (sp != null && sp.IsOpen) sp.Close();
                Console.WriteLine("Serial port closed.");
            }
        }

        // Prefer a known USB-TTL bridge; fall back to any COM device.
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
                        if (Regex.IsMatch(name, pat, RegexOptions.IgnoreCase))
                            return com; // best match
                    }
                }
            }
            catch { /* WMI may be unavailable; fall back below */ }

            if (firstAny != null) return firstAny;

            string[] ports = SerialPort.GetPortNames();
            return ports.Length > 0 ? ports[0] : null;
        }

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
                    if (last.Length < 48 && Regex.IsMatch(last, @"#\s*$"))
                        return true;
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
            // Append rdinit=sh to the existing bootargs, then boot the stock kernel.
            sp.Write("setenv bootargs ${bootargs} rdinit=/sbin/busybox -- sh -s\r\n");
            Thread.Sleep(300);
            sp.Write(bootCmd + "\r\n");
            Thread.Sleep(300);
            Ok("Boot command sent. The kernel will now drop into a root shell on this console.");
            Warn("When you see a '#' prompt and `id` shows uid=0, you are root.");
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
                    if (sp.BytesToRead > 0)
                        Console.Write(sp.ReadExisting());

                    while (Console.KeyAvailable)
                    {
                        ConsoleKeyInfo k = Console.ReadKey(true);
                        // Ctrl+]  (Oem6) quits
                        if ((k.Modifiers & ConsoleModifiers.Control) != 0 && k.Key == ConsoleKey.Oem6)
                        {
                            WriteColor("\n[console closed]", ConsoleColor.Magenta);
                            return;
                        }
                        if (k.Key == ConsoleKey.Enter)          sp.Write("\r");
                        else if (k.Key == ConsoleKey.Backspace) sp.Write("\x7f");
                        else if (k.Key == ConsoleKey.Tab)       sp.Write("\t");
                        else if (k.KeyChar != '\0')             sp.Write(k.KeyChar.ToString());
                    }
                    Thread.Sleep(12);
                }
                catch (Exception ex)
                {
                    Err(ex.Message);
                    return;
                }
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine(
@"l09g-uart-root -- automated UART root for Xiaomi L09G / AS09A

  l09g-uart-root.exe                 auto-detect the serial port and root
  l09g-uart-root.exe --port COM10    use an explicit port
  l09g-uart-root.exe --monitor       just open a serial terminal
  l09g-uart-root.exe --baud 115200   serial speed (default 115200)
  l09g-uart-root.exe --bootcmd ""boot""  U-Boot boot command (default: run storeboot)
  l09g-uart-root.exe --timeout 120   seconds to wait for U-Boot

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
