using FruktSharedLibrary.Core;
using MelonLoader;

[assembly: MelonInfo(typeof(BunchAStuff.Main), "Bunch-A-Stuff!", BunchAStuff.Main.Version, "AlmostGalactic")]
[assembly: MelonGame("tripledose", "FRUKT")]
// Loads FruktSharedLibrary first, and warns players who don't have it.
[assembly: MelonAdditionalDependencies("FruktSharedLibrary")]

namespace BunchAStuff
{
    /// <summary>
    /// A bunch of stuff for FRUKT: guns under Weapons in the terminal, fist fights from the right-click menu, and
    /// teams whose members never fight each other.
    /// </summary>
    public class Main : MelonMod
    {
        public const string Version = "1.2.0";

        public override void OnInitializeMelon()
        {
            Settings.Create();
            Guns.Create();
            Teams.Create();
            Fights.Create();
            Syringes.Create();
            Melee.Create();
            Grenades.Create();
            Injuries.CreateMenu();
            Clothes.Create();
            Gore.Create();
            KeptPaint.Create();
            Cars.Create();
            Page.Create();
            GameEvents.SandboxReady += _ => Reset();
            GameEvents.SandboxExited += Reset;
            SelfTest.Initialize();
        }

        public override void OnUpdate()
        {
            Timing.Run("Guns", Guns.Update);
            Timing.Run("Melee", Melee.Update);
            Timing.Run("Grenades", Grenades.Update);
            Timing.Run("Fights", Fights.Update);
            Timing.Run("Syringes", Syringes.Update);
            Timing.Run("Bruises", Bruises.Update);
            Timing.Run("Injuries", Injuries.Update);
            Timing.Run("Clothes", Clothes.Update);
            Timing.Run("Gore", Gore.Update);
            Timing.Run("Teams", Teams.Update);
            Timing.Run("Cars", Cars.Update);
        }

        public override void OnFixedUpdate() => Cars.FixedUpdate();

        public override void OnLateUpdate() => Cars.LateUpdate();

        private static void Reset()
        {
            Guns.Reset();
            Grenades.Reset();
            Fights.Reset();
            Syringes.Reset();
            Bruises.Reset();
            KeptPaint.Reset();
            Injuries.Reset();
            Clothes.Reset();
            Cars.Reset();
            Teams.ClearMembers();
        }
    }
}
