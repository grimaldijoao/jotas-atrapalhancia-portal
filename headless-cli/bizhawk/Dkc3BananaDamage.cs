using System;
using System.Collections.Generic;
using System.Threading;
using BizHawk.Emulation.Common;

namespace Atrapalhancias
{
    // Add to the existing DKC3 mod project, not the portal server project.
    internal sealed class Dkc3BananaDamage
    {
        internal const string CleanHash = "D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9";
        private readonly IEmulator emulator;
        private readonly Watcher watcher;
        private int requests;
        private int appliedRequests;

        internal Dkc3BananaDamage(IEmulator emulator, string gameHash)
        {
            if (!string.Equals(gameHash, CleanHash, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Load the clean DKC3 USA (En/Fr) ROM.", nameof(gameHash));

            var memory = emulator.ServiceProvider.GetService<IMemoryDomains>();
            var ram = memory == null ? null : memory.Has("WRAM") ? memory["WRAM"]
                : memory.Has("Work RAM") ? memory["Work RAM"] : memory.MainMemory;
            if (ram == null || ram.Size != 0x20000 || !ram.Writable)
                throw new NotSupportedException("Banana Damage needs writable 128 KiB SNES WRAM.");

            this.emulator = emulator;
            watcher = new Watcher(addr => ram.PeekUshort(addr, false),
                (addr, value) => ram.PokeUshort(addr, value, false));
        }

        // Twitch's websocket callback changes a flag only. The emulator thread owns WRAM.
        internal bool Toggle() => (Interlocked.Increment(ref requests) & 1) != 0;
        internal void Reset() => watcher.Reset();

        internal void TickOnEmulatorThread()
        {
            int requested = Volatile.Read(ref requests);
            if (requested != appliedRequests)
            {
                watcher.Reset();
                appliedRequests = requested;
            }
            watcher.Tick(emulator.Frame, (requested & 1) != 0);
        }

        internal sealed class Watcher
        {
            // Bit 0 of the clean ROM's Kong-state table rejects new normal interactions.
            private static readonly HashSet<int> LockedStates = new HashSet<int>
            {
                0x00, 0x0D, 0x1A, 0x1B, 0x1E, 0x1F, 0x20, 0x22, 0x32, 0x36, 0x5C, 0x5D,
                0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77
            };
            private readonly Func<int, ushort> read;
            private readonly Action<int, ushort> write;
            private bool hasPrevious;
            private int lastFrame, lastLevel, lastCount, lastLives;

            internal Watcher(Func<int, ushort> read, Action<int, ushort> write)
            {
                this.read = read;
                this.write = write;
            }

            internal void Reset() => hasPrevious = false;

            private static int Count(ushort bcd)
            {
                int hundreds = bcd >> 8, tens = (bcd >> 4) & 15, ones = bcd & 15;
                return hundreds > 1 || tens > 9 || ones > 9 ? -1 : hundreds * 100 + tens * 10 + ones;
            }

            internal bool Tick(int frame, bool enabled)
            {
                if (!enabled) { Reset(); return false; }
                ushort kong = read(0x04F9);
                if ((kong != 0x0878 && kong != 0x08E6) || (read(0x05AF) & 0x2001) != 0)
                { Reset(); return false; }

                int bananas = Count(read(0x05D3)), lives = read(0x05D5), level = read(0x00C0);
                if (bananas < 0) { Reset(); return false; }
                bool wrapped = lastCount >= 90 && lastCount < 100 && bananas <= 30 && lives == lastLives + 1;
                bool gained = hasPrevious && lastFrame + 1 == frame && lastLevel == level &&
                    (bananas > lastCount || wrapped);
                hasPrevious = true;
                lastFrame = frame;
                lastLevel = level;
                lastCount = bananas;
                lastLives = lives;
                if (!gained) return false;

                ushort state = read(kong + 0x38);
                if (state >= 0x78 || LockedStates.Contains(state) || (read(kong + 0x3A) & 0x0100) != 0 ||
                    read(0x00CA) != 0 || read(0x17C6) >= 0x23) return false;
                write(0x17C8, kong);
                write(0x17C6, 0x0023);
                return true;
            }
        }
    }
}
