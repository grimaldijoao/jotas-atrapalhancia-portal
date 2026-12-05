using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using BizHawk.Client.Common;
using BizHawk.Client.EmuHawk;
using BizHawk.Emulation.Common;
using AtrapalhanciasBase.Tools;

namespace Portal.Dkc3
{
    [ExternalTool("Portal DKC3 launch", Description = "Load and test a local Atrapalhancia without Twitch.")]
    public sealed class Dkc3LaunchTool : ToolFormBase, IExternalToolForm
    {
        private const string CleanRom = "D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9";
        [RequiredService] private IEmulator Emulator { get; set; }
        [RequiredService] private IMemoryDomains Domains { get; set; }
        [RequiredApi] private IEmulationApi Emulation { get; set; }
        [RequiredApi] private IEmuClientApi Client { get; set; }
        [RequiredApi] private IJoypadApi Joypad { get; set; }
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoSize = false };
        private bool initialized, terminal, enter, toggle, fromReset, overworldPositioned, lakePositioned;
        private int expected = -1, counter, stable, last;
        private MethodInfo uninstall;
        private MemoryDomain ram;
        private string resultFile, capture;
        protected override string WindowTitleStatic => "Portal DKC3 launch";

        public Dkc3LaunchTool()
        {
            Width = 365;
            Height = 90;
            Controls.Add(status);
            FormClosed += (_, __) => uninstall?.Invoke(null, null);
        }

        private static string Setting(string key) => Environment.GetEnvironmentVariable("JOTAS_DKC3_" + key);
        private void Report(string state, string message)
        {
            status.Text = message;
            Console.WriteLine("PORTAL_DKC3_" + state + " " + message);
            if (!string.IsNullOrEmpty(resultFile))
                File.WriteAllText(resultFile, state + " " + message + Environment.NewLine);
        }

        public override void Restart()
        {
            if (initialized) return;
            initialized = true;
            resultFile = Setting("RESULT");
            try
            {
                if (!string.Equals(Emulation.GetGameInfo()?.Hash, CleanRom, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Wrong ROM; use the clean DKC3 USA (En,Fr) backup.");
                ram = Domains.Has("WRAM") ? Domains["WRAM"] : Domains.MainMemory;
                if (ram == null || ram.Size != 0x20000) throw new InvalidOperationException("SNES WRAM unavailable.");
                enter = Setting("ENTER") == "1";
                fromReset = Setting("RESET") == "1";
                toggle = Setting("EFFECT") == "banana-damage";
                capture = Setting("CAPTURE");
                string level = Setting("LEVEL");
                if (!string.IsNullOrEmpty(level)) expected = int.Parse(level, NumberStyles.HexNumber);
                status.Text = "Waiting for the requested game state…";
            }
            catch (Exception ex) { terminal = true; Report("ERROR", ex.GetBaseException().Message); }
        }

        private ushort Read(int address) => ram.PeekUshort(address, false);
        private void Write(int address, ushort value) => ram.PokeUshort(address, value, false);

        private void PositionMapNode(ushort leader, ushort node, ushort x, ushort y)
        {
            // Test fixture only: use the game’s map-node coordinates, then let
            // original input/transition code enter the destination normally.
            // Northern Kremisphere DATA_B4D092 node 4: Lake Orangatanga.
            // Lake Orangatanga DATA_B4D191 node 1: Lakeside Limbo.
            ushort follower = Read(0x04FD);
            foreach (ushort slot in new[] { leader, follower })
            {
                if (slot != 0x0878 && slot != 0x08E6) continue;
                Write(slot + 0x12, x); Write(slot + 0x16, y);
                Write(slot + 0x2A, 0); Write(slot + 0x2E, 0);
            }
            Write(0x05E7, node);
            Write(0x1C41, x); Write(0x1C57, y);
            // Completing the map fade invokes its native node dispatcher
            // at B4:B29C. Only do this in the disposable capture fixture.
            Write(0x04EC, 0);
            Joypad.Set("B", null, 1);
            Joypad.Set("Start", null, 1);
            Console.WriteLine($"PORTAL_DKC3_MAP_NODE node={node} x={x} y={y}");
        }
        public override void UpdateValues(ToolFormUpdateType type)
        {
            if (!initialized || terminal || (type != ToolFormUpdateType.PreFrame && type != ToolFormUpdateType.FastPreFrame)) return;
            try
            {
                if (++counter > (enter ? 4200 : 240))
                    throw new InvalidOperationException($"Did not reach level ${expected:X2}; last level ${Read(0xC0):X2}, map node ${Read(0x05E7):X2}.");
                int level = Read(0xC0);
                ushort leader = Read(0x04F9);
                bool kongActive = leader == 0x0878 || leader == 0x08E6;
                int modeBank = Read(0x0050) & 0xFF;
                if (fromReset && enter && expected == 0x25 && kongActive &&
                    modeBank == 0xB4 && Read(0x004E) == 0xB179 && (Read(0x05AF) & 1) == 0 && Read(0x04EC) % 256 == 15)
                {
                    if (!overworldPositioned && Read(0x05E5) == 0 && level == 0x02)
                    {
                        PositionMapNode(leader, 4, 721, 738);
                        overworldPositioned = true;
                        return;
                    }
                    if (!lakePositioned && Read(0x05E5) == 1)
                    {
                        // The clean new game has not recruited Kiddy yet.
                        // Start this disposable test fixture with both Kongs.
                        Write(0x05AF, (ushort)(Read(0x05AF) | 0x4000));
                        PositionMapNode(leader, 1, 69, 116);
                        lakePositioned = true;
                        return;
                    }
                }
                bool matches = expected < 0 || level == expected;
                bool playable = kongActive && modeBank != 0xB4 && Read(0x04EC) % 256 == 15 &&
                    (Read(0x05AF) & 0x2001) == 0 && level != 0;
                if (!matches || !playable)
                {
                    stable = 0;
                    if (enter)
                    {
                        int pulse = counter % 75;
                        if (pulse == 1) Joypad.Set("B", true, 1);
                        if (pulse == 4) Joypad.Set("B", null, 1);
                        if (fromReset && level == 0)
                        {
                            if (pulse == 25) Joypad.Set("Start", true, 1);
                            if (pulse == 28) Joypad.Set("Start", null, 1);
                        }
                    }
                    if (counter % 90 == 0)
                        Console.WriteLine($"PORTAL_DKC3_WAIT level=${level:X2} node=${Read(0x05E7):X2} leader=${leader:X4} world=${Read(0x05E5):X2} flags=${Read(0x05AF):X4} mode=${modeBank:X2}");
                    return;
                }
                if (last != level) { last = level; stable = 0; }
                if (++stable < (enter ? 24 : 2)) return;
                if (enter) { Joypad.Set("B", null, 1); Joypad.Set("Start", null, 1); }
                if (!string.IsNullOrEmpty(capture))
                {
                    if (File.Exists(capture)) throw new IOException("Capture destination already exists.");
                    if (fromReset && (Read(0x05AF) & 0x4000) == 0)
                        throw new InvalidOperationException("The test fixture did not start with both Kongs.");
                    Client.SaveState(capture.Substring(0, capture.Length - ".State".Length));
                    if (!File.Exists(capture)) throw new IOException("BizHawk did not write the captured state.");
                }
                if (toggle)
                {
                    var host = Application.OpenForms.OfType<IMainForm>().Single();
                    var a = Assembly.Load(File.ReadAllBytes(Setting("MODULE")));
                    var bridge = a.GetType("Atrapalhancias.BananaDamageNativeBridge", true);
                    const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
                    bridge.GetMethod("Install", methods).Invoke(null, new object[] { host });
                    if (bridge.GetField("active", methods).GetValue(null) == null)
                        throw new InvalidOperationException("Native Atrapalhancia did not attach to WRAM.");
                    uninstall = bridge.GetMethod("Uninstall", methods);
                    var game = a.GetType("Atrapalhancias.DonkeyKongCountry3", true);
                    ((System.Threading.Tasks.Task)game.GetMethod("BananaDamageToggle")
                        .Invoke(null, new object[] { "Local test" })).GetAwaiter().GetResult();
                }
                terminal = true;
                Report("READY", $"level=0x{level:X2} frame={Emulator.Frame} flags=0x{Read(0x05AF):X4} bananaDamage={(toggle ? "on" : "off")}" +
                    (string.IsNullOrEmpty(capture) ? "" : " stateCaptured=yes"));
            }
            catch (Exception ex) { terminal = true; Report("ERROR", ex.GetBaseException().Message); }
        }
    }
}
