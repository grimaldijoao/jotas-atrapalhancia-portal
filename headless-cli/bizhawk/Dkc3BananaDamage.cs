using System;
using System.Collections.Generic;
using System.Threading;
using BizHawk.Emulation.Common;

namespace Atrapalhancias
{
    // Add to the existing DKC3 mod project, not the portal server project.
    internal sealed class Dkc3BananaDamage : IDisposable
    {
        internal const string CleanHash = "D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9";
        private static readonly uint[] Pickups = { 0xB7EC9B, 0xBBCFFF, 0xBBD03F };
        private readonly List<MemoryCallbackDelegate> hooks = new List<MemoryCallbackDelegate>();
        private readonly IMemoryCallbackSystem callbacks;
        private readonly MemoryDomain ram;
        private readonly byte[] stateFlags = new byte[0x78];

        // 1 enables and 0 disables. A Twitch websocket callback only changes this
        // value; every emulated WRAM access still happens on the emulation thread.
        private int enabled;
        private int disposed;

        internal Dkc3BananaDamage(IEmulator emulator, string gameHash)
        {
            if (!string.Equals(gameHash, CleanHash, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Load the clean DKC3 USA (En,Fr) ROM.", nameof(gameHash));

            var debugger = emulator.ServiceProvider.GetService<IDebuggable>();
            var memory = emulator.ServiceProvider.GetService<IMemoryDomains>();
            callbacks = debugger == null ? null : debugger.MemoryCallbacks;
            if (memory == null || !memory.Has("WRAM") || !memory.HasSystemBus ||
                callbacks == null || !callbacks.ExecuteCallbacksAvailable ||
                Array.IndexOf(callbacks.AvailableScopes, "System Bus") < 0)
                throw new NotSupportedException("Use a BizHawk SNES core with System Bus execute callbacks (BSNES).");

            ram = memory["WRAM"];
            for (var i = 0; i < stateFlags.Length; i++)
                stateFlags[i] = memory.SystemBus.PeekByte(0xF8A193 + 4 * i);

        }

        // Call once per frame on the emulator thread. The disabled effect installs
        // no CPU execute hooks and does not slow down normal gameplay.
        internal void SyncOnEmulatorThread()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (Volatile.Read(ref enabled) == 0)
            {
                RemoveHooks();
                return;
            }
            if (hooks.Count != 0) return;

            try
            {
                foreach (var address in Pickups)
                {
                    var pc = address;
                    MemoryCallbackDelegate hook = (hit, _, __) => { if (hit == pc) Pickup(); };
                    callbacks.Add(new MemoryCallback("System Bus", MemoryCallbackType.Execute,
                        "DKC3 Banana Damage", hook, pc, null));
                    hooks.Add(hook);
                }
            }
            catch
            {
                SetEnabled(false);
                RemoveHooks();
                throw;
            }
        }

        internal void SetEnabled(bool value) => Volatile.Write(ref enabled, value ? 1 : 0);
        internal bool Toggle()
        {
            int oldValue, newValue;
            do
            {
                oldValue = Volatile.Read(ref enabled);
                newValue = oldValue ^ 1;
            } while (Interlocked.CompareExchange(ref enabled, newValue, oldValue) != oldValue);
            return newValue != 0;
        }

        private void Pickup()
        {
            if (Volatile.Read(ref enabled) == 0) return;
            TryQueueEnemyHit(addr => ram.PeekUshort(addr, false),
                (addr, value) => ram.PokeUshort(addr, value, false),
                state => stateFlags[state]);
        }

        // Kept separate from BizHawk services so a headless test can feed real WRAM.
        internal static bool TryQueueEnemyHit(Func<int, ushort> read, Action<int, ushort> write,
            Func<int, byte> readStateFlags)
        {
            ushort kong = read(0x04F9);
            if (kong != 0x0878 && kong != 0x08E6) return false;
            ushort state = read(kong + 0x38);
            if ((read(0x05AF) & 0x2001) != 0 || state >= 0x78 ||
                (readStateFlags(state) & 1) != 0 || (read(kong + 0x3A) & 0x0100) != 0 ||
                read(0x00CA) != 0 || read(0x17C6) >= 0x23) return false;

            write(0x17C8, kong); // native collision payload: target the leader
            write(0x17C6, 0x0023); // normal enemy damage, not the fatal $2C interaction
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            SetEnabled(false);
            RemoveHooks();
        }

        private void RemoveHooks()
        {
            foreach (var hook in hooks) callbacks.Remove(hook);
            hooks.Clear();
        }
    }
}
