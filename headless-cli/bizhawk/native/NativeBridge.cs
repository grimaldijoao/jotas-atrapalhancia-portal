using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using AtrapalhanciasBase.Base;
using AtrapalhanciasBase.Tools;
using BizHawk.Emulation.Common;

namespace Atrapalhancias
{
    // Merged into the existing DKC3 assembly at packaging time.
    internal static class BananaDamageNativeBridge
    {
        private sealed class Session
        {
            internal readonly IMainForm Host;
            internal readonly IEmulator Emulator;
            internal readonly Dkc3BananaDamage Effect;

            internal Session(IMainForm host)
            {
                Host = host;
                Emulator = host.Emulator;
                // The existing native loader selects this module by clean-ROM SHA-1.
                Effect = new Dkc3BananaDamage(Emulator, Dkc3BananaDamage.CleanHash);
            }
        }

        private static Session active;

        internal static void Install(IMainForm host)
        {
            Uninstall();
            try
            {
                Volatile.Write(ref active, new Session(host));
                BaseAtrapalhanciaGame.BeforeFrameUpdate += Frame;
            }
            catch (NotSupportedException)
            {
                host.AddOnScreenMessage("Bananas perigosas: WRAM indisponível.", Color.White);
            }
        }

        internal static void Uninstall()
        {
            Interlocked.Exchange(ref active, null);
            BaseAtrapalhanciaGame.BeforeFrameUpdate -= Frame;
        }

        private static void Frame()
        {
            var session = Volatile.Read(ref active);
            if (session == null) return;
            if (!ReferenceEquals(session.Emulator, session.Host.Emulator)) { Uninstall(); return; }
            session.Effect.TickOnEmulatorThread();
        }

        [Atrapalhancia("Bananas perigosas: ligar/desligar", 2, "", "")]
        internal static Task ToggleReward(string username)
        {
            Volatile.Read(ref active)?.Effect.Toggle();
            return Task.CompletedTask;
        }
    }
}
