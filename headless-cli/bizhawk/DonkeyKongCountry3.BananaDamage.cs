using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using AtrapalhanciasBase.Base;

namespace Atrapalhancias
{
    // Include in the existing DonkeyKongCountry3 DLL project and mark its
    // existing class partial. See README for the two lifecycle calls.
    public partial class DonkeyKongCountry3
    {
        private static Dkc3BananaDamage bananaDamage;

        private static void InstallBananaDamage(string loadedRomSha1)
        {
            UninstallBananaDamage();
            try
            {
                Volatile.Write(ref bananaDamage, new Dkc3BananaDamage(MainForm.Emulator, loadedRomSha1));
                BeforeFrameUpdate += UpdateBananaDamage;
            }
            catch (NotSupportedException)
            {
                MainForm.AddOnScreenMessage("Bananas perigosas: WRAM indisponível.", Color.White);
            }
        }

        private static void UninstallBananaDamage()
        {
            BeforeFrameUpdate -= UpdateBananaDamage;
            Interlocked.Exchange(ref bananaDamage, null);
        }

        private static void UpdateBananaDamage()
            => Volatile.Read(ref bananaDamage)?.TickOnEmulatorThread();

        // Optional: call from the emulator thread after loading a savestate.
        private static void ResetBananaDamageAfterStateLoad()
            => Volatile.Read(ref bananaDamage)?.Reset();

        // AtrapalhanciaListener invokes the public static Task method when it
        // receives atrapalhancia/bananadamagetoggle/... via the portal protocol.
        [Atrapalhancia("Bananas perigosas: ligar/desligar", 2, "", "")]
        public static Task BananaDamageToggle(string username)
        {
            Volatile.Read(ref bananaDamage)?.Toggle();
            return Task.CompletedTask;
        }
    }
}
