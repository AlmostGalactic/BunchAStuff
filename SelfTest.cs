using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FruktSharedLibrary.Combat;
using FruktSharedLibrary.Core;
using FruktSharedLibrary.Entities;
using FruktSharedLibrary.Gameplay;
using FruktSharedLibrary.Interop;
using FruktSharedLibrary.Spawning;
using FruktSharedLibrary.UI;
using FruktSharedLibrary.Utilities;
using Il2CppData.Maps;
using Il2CppLVA.Limbs;
using Il2CppLVA.NodesHierarchy.Benchmark.Variants;
using Il2CppLVA.Creatures;
using Il2CppSpawnables.Weapons;
using MelonLoader.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BunchAStuff
{
    /// <summary>
    /// The mod's in-game test. Create <c>UserData/BunchAStuff.selftest</c> (write "quit" in it to close the game
    /// afterwards). It loads the Yard, fires every gun at people and things, starts fist fights, tries the teams,
    /// and writes a report to <c>UserData/BunchAStuff.selftest.log</c>. Run the library's
    /// tools/selftest-watch.ps1 alongside for the real clicks and the screenshots.
    /// </summary>
    internal static class SelfTest
    {
        private static readonly List<string> Report = new();
        private static readonly List<GameObject> Spawned = new();
        private static int _passed, _failed;
        private static bool _quit, _started, _clothesOnly, _demo, _duelOnly, _insideOnly, _content, _meleeOnly, _bruiseOnly, _thumb, _xmas, _blood, _gore, _car, _truck, _runOver;
        private static string FlagPath => Path.Combine(MelonEnvironment.UserDataDirectory, "BunchAStuff.selftest");
        private static string LogPath => Path.Combine(MelonEnvironment.UserDataDirectory, "BunchAStuff.selftest.log");

        internal static void Initialize()
        {
            if (!File.Exists(FlagPath))
                return;
            string flag = File.ReadAllText(FlagPath);
            _quit = flag.IndexOf("quit", StringComparison.OrdinalIgnoreCase) >= 0;
            _clothesOnly = flag.IndexOf("clothes", StringComparison.OrdinalIgnoreCase) >= 0;
            _insideOnly = flag.IndexOf("inside", StringComparison.OrdinalIgnoreCase) >= 0;
            _meleeOnly = flag.IndexOf("melee", StringComparison.OrdinalIgnoreCase) >= 0;
            _bruiseOnly = flag.IndexOf("bruise", StringComparison.OrdinalIgnoreCase) >= 0;
            _runOver = flag.IndexOf("runover", StringComparison.OrdinalIgnoreCase) >= 0;
            _thumb = flag.IndexOf("thumb", StringComparison.OrdinalIgnoreCase) >= 0;
            _xmas = flag.IndexOf("xmas", StringComparison.OrdinalIgnoreCase) >= 0;
            _blood = flag.IndexOf("blood", StringComparison.OrdinalIgnoreCase) >= 0;
            _gore = flag.IndexOf("gore", StringComparison.OrdinalIgnoreCase) >= 0;
            _truck = flag.IndexOf("truck", StringComparison.OrdinalIgnoreCase) >= 0;
            _car = _truck || flag.IndexOf("car", StringComparison.OrdinalIgnoreCase) >= 0;
            _content = _meleeOnly || flag.IndexOf("content", StringComparison.OrdinalIgnoreCase) >= 0;
            _duelOnly = _insideOnly || flag.IndexOf("duel", StringComparison.OrdinalIgnoreCase) >= 0;
            _demo = _duelOnly || flag.IndexOf("demo", StringComparison.OrdinalIgnoreCase) >= 0;
            Log("Enabled; the Yard loads from the main menu.");
            GameEvents.MainMenuEntered += () =>
            {
                if (!_started)
                    Scheduler.After(3f, () => World.LoadMap(MapID.Yard));
            };
            GameEvents.SandboxReady += _ =>
            {
                if (_started)
                    return;
                _started = true;
                Scheduler.StartCoroutine(Guarded(Run()));
            };
        }

        private static IEnumerator Guarded(IEnumerator test)
        {
            while (true)
            {
                bool more;
                try
                {
                    more = test.MoveNext();
                }
                catch (Exception e)
                {
                    Check("The test ran without exceptions", false, e.ToString());
                    break;
                }
                if (!more)
                    break;
                yield return test.Current;
            }
            Finish();
        }

        private static IEnumerator Run()
        {
            yield return Wait(2f);
            for (float end = Now() + 30f; !Application.isFocused && Now() < end;)
                yield return null;
            Check("The game has focus for real input", Application.isFocused);
            if (_thumb)
            {
                // A Christmas brawl in front of the pickup truck: for the mod's picture.
                Creatures.DeleteAll();
                var right = Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized;
                var level = Vector3.ProjectOnPlane(LocalPlayer.Forward, Vector3.up).normalized;
                var truckAt = LocalPlayer.GetPointInFront(10f) + right * 1.4f;
                if (Physics.Raycast(truckAt + Vector3.up * 5f, Vector3.down, out var ground, 20f, Layers.Environment, QueryTriggerInteraction.Ignore))
                    truckAt = ground.point;
                Cars.Place(truckAt + Vector3.up * 0.3f, Quaternion.LookRotation(Quaternion.Euler(0f, -60f, 0f) * level), true);
                var crowd = new List<AbstractCreature>();
                foreach (var (ahead, across) in new[] { (4.2f, -0.5f), (4.2f, 0.5f), (5.6f, -2.2f), (5.6f, -1.3f), (5.6f, 1.3f), (5.6f, 2.2f) })
                {
                    foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(ahead) + right * across, c => crowd.Add(c)))
                        yield return step;
                }
                var outfits = new[] { "Santa", "Elf", "Christmas Jumper", "Reindeer", "Elf", "Santa" };
                for (int i = 0; i < crowd.Count; i++)
                    Clothes.Dress(crowd[i], Outfits.Named(outfits[i]));
                for (float end = Now() + 15f; Clothes.Busy && Now() < end;)
                    yield return null;
                foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                    canvas.enabled = false;
                Fights.EveryoneFights();
                yield return Wait(2.5f);
                for (int i = 1; i <= 16; i++)
                {
                    Shot("thumb-" + i);
                    yield return Wait(0.8f);
                }
                yield break;
            }
            if (_gore)
            {
                // Insides getting bloody: a deep wound in the chest and an arm off, both left to bleed, close up.
                Creatures.DeleteAll();
                yield return Wait(1f);
                AbstractCreature person = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(1.8f), c => person = c))
                    yield return step;
                Hang(person, 1.4f);
                yield return Wait(1.5f);
                var chest = person.GetLimb(HumanoidNodeTagValue.Spine);
                var front = chest.GetPosition() - LocalPlayer.Forward * 0.12f;
                var muzzle = chest.GetPosition() - LocalPlayer.Forward;
                for (int i = 0; i < 10; i++)
                    FruktSharedLibrary.Combat.Bullets.Launch(muzzle, FruktSharedLibrary.Combat.Bullets.Spread(LocalPlayer.Forward, 3f), FruktSharedLibrary.Combat.Bullets.Caliber.Pellet);
                bool hurt = true;
                bool off = person.GetLimb(HumanoidNodeTagValue.LeftForearm)?.Detach() ?? false;
                Log($"Gore: chest wound {hurt}, forearm off {off}, chest wholeness {chest.GetWholeness():0}");
                foreach (var (label, wait) in new[] { ("g1", 1f), ("g8", 7f), ("g20", 12f) })
                {
                    yield return Wait(wait);
                    Log("GORE " + label);
                }
                // The same again after changing map, which is when wounds went wrong for a player.
                World.LoadMap(MapID.Flatland);
                for (float end = Now() + 30f; Now() < end && !(GameState.InSandbox && GameState.CurrentMap == MapID.Flatland); )
                    yield return null;
                yield return Wait(3f);
                Creatures.DeleteAll();
                yield return Wait(1f);
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(1.8f), c => person = c))
                    yield return step;
                Hang(person, 1.4f);
                yield return Wait(1.5f);
                chest = person.GetLimb(HumanoidNodeTagValue.Spine);
                muzzle = chest.GetPosition() - LocalPlayer.Forward;
                for (int i = 0; i < 10; i++)
                    FruktSharedLibrary.Combat.Bullets.Launch(muzzle, FruktSharedLibrary.Combat.Bullets.Spread(LocalPlayer.Forward, 3f), FruktSharedLibrary.Combat.Bullets.Caliber.Pellet);
                foreach (var (label, wait) in new[] { ("m1", 1f), ("m15", 14f) })
                {
                    yield return Wait(wait);
                    Log("GORE " + label);
                }
                yield return Wait(2f);
                Log("GORE done");
                yield break;
            }
            if (_blood)
            {
                // Blood soaking into clothes and spreading: one rifle round in each chest, on white, grey and red cloth.
                Creatures.DeleteAll();
                yield return Wait(1f);
                var across = LocalPlayer.CameraRotation * Vector3.right;
                var outfits = new[] { "T-Shirt and Jeans", "Hoodie", "Christmas Jumper" };
                var shot = new List<AbstractCreature>();
                for (int i = 0; i < outfits.Length; i++)
                {
                    AbstractCreature person = null;
                    foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(3.6f) + across * (i - 1f) * 1.9f, c => person = c))
                        yield return step;
                    Clothes.Dress(person, Outfits.Named(outfits[i]));
                    shot.Add(person);
                }
                for (float end = Now() + 15f; Clothes.Busy && Now() < end;)
                    yield return null;
                yield return Wait(1f);
                // A wound under the shirt that keeps bleeding for five seconds, as the game paints blood on skin. No
                // real wound, so nobody covers it with their hands and the cloth can be seen.
                var feed = Scheduler.Every(0.2f, () =>
                {
                    foreach (var person in shot)
                    {
                        var chest = person.GetLimb(HumanoidNodeTagValue.Spine);
                        if (chest != null)
                            Clothes.Stain(chest, chest.GetPosition() - LocalPlayer.Forward * 0.13f + Vector3.up * 0.05f, 0.03f, 0.6f);
                    }
                });
                foreach (var (label, wait) in new[] { ("t1", 1f), ("t5", 4f), ("t15", 10f) })
                {
                    if (label == "t15")
                        feed.Cancel();
                    Clothes.SpentMs = Clothes.WorstMs = 0;
                    Clothes.SpentFrames = 0;
                    yield return Wait(wait);
                    Log($"Blood at {label}: {Clothes.WetCells} wet, {Clothes.SoakedCells} soaked, clothes {Clothes.SpentMs / Math.Max(1, Clothes.SpentFrames):0.00} ms a frame, worst {Clothes.WorstMs:0.0}");
                    Log("BLOOD " + label);
                }
                feed.Cancel();
                Check("Blood soaks into the clothes", Clothes.BloodStamps > 0, $"{Clothes.BloodStamps} stamps");
                yield return Wait(2f);
                Log("BLOOD done");
                yield break;
            }
            if (_car)
            {
                // The car: how it looks parked, that it sits on its wheels, and a short drive into someone.
                Creatures.DeleteAll();
                yield return Wait(1f);
                var ahead = Vector3.ProjectOnPlane(LocalPlayer.Forward, Vector3.up).normalized;
                var spot = LocalPlayer.GetPointInFront(7f);
                var car = Cars.Place(spot + Vector3.up * 0.3f, Quaternion.LookRotation(Quaternion.Euler(0f, 120f, 0f) * ahead), _truck);
                yield return Wait(3f);
                var parked = Cars.State(car);
                Check("The car stands on its wheels", parked.Grounded == 4 && Mathf.Abs(parked.Height) < 0.1f,
                    $"{parked.Grounded}/4 wheels down, body origin {parked.Height:0.00} m above the ground");
                Shot("car-parked");
                // Blood on its roof goes into decals that ride on it, not the world's.
                var router = UnityEngine.Object.FindObjectOfType<Il2CppVFX.Blood.BloodContactRouter>();
                var shell = car.GetComponent<Collider>();
                if (router != null && shell != null)
                {
                    var drawn = router.Draw(shell.ClosestPoint(car.transform.position + Vector3.up * 3f), Vector3.up, shell);
                    var pools = car.GetComponentsInChildren<Il2CppVFX.Blood.BloodDecalsPool>();
                    Check("Blood on the car rides with it", pools.Length > 0, $"{drawn}, {pools.Length} decal pool(s) on it");
                }
                yield return Wait(1f);
                // Right-clicking it opens its menu (Drive and the tailgate: seen in the screenshot). Only the truck
                // is tall enough to be under the cursor from where the test stands; the menu is the same for both.
                if (_truck)
                {
                    FruktLog.Msg("[SelfTest] RCLICK car-menu");
                    yield return Wait(1f);
                    Shot("car-menu");
                    yield return Wait(0.5f);
                    Check("Right-clicking the truck opens its menu", ContextMenus.IsOpen);
                    ContextMenus.Close();
                    Cars.ToggleTailgate(car);
                    yield return Wait(1.5f);
                    Shot("car-tailgate");
                    yield return Wait(1f);
                }
                car.transform.rotation = Quaternion.LookRotation(ahead);
                car.GetComponent<Rigidbody>().position = spot + Vector3.up * 0.3f;
                AbstractCreature person = null;
                foreach (var step in SpawnHuman(spot + ahead * 22f, c => person = c))
                    yield return step;
                yield return Wait(1f);
                Cars.GetIn(car);
                Cars.TestThrottle = 1f;
                yield return Wait(1.5f);
                Shot("car-driving");
                yield return Wait(2.5f);
                var driving = Cars.State(car);
                Check("The car drives", driving.Speed > 8f && driving.Grounded >= 3, $"{driving.Speed * 3.6f:0} km/h, {driving.Grounded}/4 wheels down");
                yield return Wait(2f);
                Cars.TestThrottle = float.NaN;
                yield break;
            }
            if (_xmas)
            {
                // The Christmas outfits up close: from the front, the side and the back.
                Creatures.DeleteAll();
                yield return Wait(1f);
                var across = LocalPlayer.CameraRotation * Vector3.right;
                var festive = Outfits.FestiveNames;
                var dressed = new List<AbstractCreature>();
                for (int i = 0; i < festive.Length; i++)
                {
                    AbstractCreature person = null;
                    foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) + across * (i - 1.5f) * 1.2f, c => person = c))
                        yield return step;
                    Clothes.Dress(person, Outfits.Named(festive[i]));
                    dressed.Add(person);
                }
                for (float end = Now() + 15f; Clothes.Busy && Now() < end;)
                    yield return null;
                Check("Every Christmas outfit is made", dressed.Count == festive.Length && !Clothes.Busy, $"{Clothes.Worn} pieces");
                foreach (string view in new[] { "front", "side", "back" })
                {
                    Log("XMAS " + view);
                    yield return Wait(3f);
                    foreach (var person in dressed)
                        person.SetFacing((person.GetFacing() ?? 0f) + 90f);
                    yield return Wait(2f);
                }
                Log("XMAS done");
                yield break;
            }
            if (_runOver)
            {
                // Shot, hit by a truck at 38 km/h, then shot again once they've come round.
                Creatures.DeleteAll();
                AbstractCreature bob = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(1.8f), c => bob = c))
                    yield return step;
                yield return Wait(3f);
                var chest = bob.GetLimb(HumanoidNodeTagValue.Spine);
                var aim = (chest.GetPosition() + Vector3.up * 0.1f - LocalPlayer.CameraPosition).normalized;
                Physics.Raycast(LocalPlayer.CameraPosition, aim, out var entry, 5f, Layers.Puppet);
                Bullets.Launch(LocalPlayer.CameraPosition, aim);
                yield return Wait(2f);
                Shot("runover-shot");
                float off = Bruises.Nearest(entry.point);
                Log($"Bullet went in at {entry.point} on {entry.collider?.name}");
                Check("A gunshot bruises the skin round the hole", off <= 0f, $"{Bruises.Count} bruises, nearest edge {off:0.000} m from the hole");

                // The truck's bumper right across the wound.
                Cars.Struck(chest, bob, chest.GetRigidbody().GetComponentInChildren<Collider>(), entry.point, LocalPlayer.Forward, 10.5f, false);
                yield return Wait(3f);
                Shot("runover-hit");
                Check("The gunshot bruise is still there after a truck hits it", Bruises.Nearest(entry.point) <= 0f, $"{Bruises.Count} bruises");
                yield break;
            }
            if (_bruiseOnly)
            {
                // The same spot hit again and again: it should darken each time, then split open.
                Creatures.DeleteAll();
                AbstractCreature person = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(2f), c => person = c))
                    yield return step;
                Hang(person, 1.4f);
                var chest = person.GetLimb(HumanoidNodeTagValue.Spine);
                yield return Wait(3f);

                // A mark the game painted (bright green here, to be seen) under a new bruise survives the bruise
                // being repainted. (Paint on someone in their first moments after spawning doesn't stay.)
                var skin = Bruises.PaintModule(chest);
                var markAt = chest.GetPosition() - LocalPlayer.Forward * 0.13f + Vector3.up * 0.1f;
                var dot = new Texture2D(8, 8);
                for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    dot.SetPixel(x, y, Color.white);
                dot.Apply();
                skin?.TryStamp(markAt, -LocalPlayer.Forward, dot, 0.04f, 1f, Il2CppVoxelMeshGeneration.Painting.PaintMode.Surface, 0f,
                    new Il2CppSystem.Nullable<Color>(Color.green), 0f, 0f);
                int restoredBefore = KeptPaint.Restored;
                Bruises.Add(chest, markAt, -LocalPlayer.Forward, 1f);
                yield return Wait(2.5f);
                Shot("bruise-over-mark");
                Check("A bruise puts back the game's marks it covers", KeptPaint.Restored > restoredBefore,
                    $"{KeptPaint.Count} marks kept, {KeptPaint.Restored - restoredBefore} put back");
                yield return Wait(1f);

                for (int i = 1; i <= 6; i++)
                {
                    // Two spots side by side, close enough for their bruises to overlap.
                    var side = Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized * (i % 2 == 0 ? 0.12f : -0.12f);
                    var spot = chest.GetPosition() - LocalPlayer.Forward * 0.13f - Vector3.up * 0.05f + side;
                    Bruises.Add(chest, spot, -LocalPlayer.Forward, 0.7f);
                    yield return Wait(2.5f);
                    Shot("bruise-hit-" + i);
                    yield return Wait(1f);
                }

                // A chest covered in bruises (a car does this) still takes a new one.
                var t = chest.GetMovingTransform();
                for (int i = 0; i < 8; i++)
                {
                    var face = i < 4 ? t.forward : -t.forward;
                    Bruises.Add(chest, chest.GetPosition() + face * 0.13f + t.right * (i % 2 == 0 ? 0.13f : -0.13f) + t.up * (i % 4 < 2 ? 0.13f : -0.13f),
                        face, 0.4f);
                }
                int full = Bruises.On(chest);
                var fresh = chest.GetPosition() - t.forward * 0.13f;
                Bruises.Add(chest, fresh, -t.forward, 0.4f);
                Check("A limb full of bruises still takes a new one", Bruises.At(chest, fresh), $"{full} on the chest before, {Bruises.On(chest)} after");
                yield break;
            }
            if (_content)
            {
                foreach (var step in Content())
                    yield return step;
                yield break;
            }
            if (_demo)
            {
                foreach (var step in Demo())
                    yield return step;
                yield break;
            }
            if (_clothesOnly)
            {
                foreach (var step in ClothesTests())
                    yield return step;
                yield break;
            }

            Check("All six guns are under Guns", Guns.All.Count == 6 && Guns.All.All(g => g.Registered && g.Item.CategoryName == "Guns"),
                string.Join(", ", Guns.All.Select(g => $"{g.Name} [{g.Item?.CategoryName}]")));
            Check("The guns have icons", Guns.All.All(g => g.Item?.Icon != null));
            var categories = Inventory.Categories;
            Check("The Guns and Syringes tabs are in the terminal", categories.Contains("Guns") && categories.Contains("Syringes"),
                string.Join(", ", categories));
            var terminal = GameServices.TryGet<Il2CppServices.UI.ITerminalItemsService>();
            Inventory.OpenTerminal();
            yield return Wait(1f);
            foreach (var tab in new[] { "Guns", "Syringes" })
            {
                var category = Inventory.ItemsIn(tab).FirstOrDefault()?.Data?.Category;
                if (category != null)
                    terminal?.SetCategory(category);
                yield return Wait(1f);
                Check($"The {tab} tab opens", category != null && terminal?.Category?.Pointer == category.Pointer);
                Shot("tab-" + tab.ToLowerInvariant());
                yield return Wait(1f);
            }
            Inventory.CloseTerminal();
            yield return Wait(0.5f);
            foreach (var (name, make, muzzle) in new (string, Func<GameObject>, Vector3)[]
            {
                ("Moth-9", GunModels.Smg, GunModels.SmgMuzzle), ("Barrow-12", GunModels.Shotgun, GunModels.ShotgunMuzzle),
                ("Heron-R", GunModels.Railgun, GunModels.RailgunMuzzle), ("Tusk-40", GunModels.Launcher, GunModels.LauncherMuzzle),
                ("Gale-2", GunModels.AirCannon, GunModels.AirCannonMuzzle), ("Halt-1", GunModels.FreezeGun, GunModels.FreezeGunMuzzle),
            })
            {
                var model = make();
                var mesh = model.GetComponent<MeshFilter>().sharedMesh;
                var size = mesh.bounds.size;
                bool voxels = mesh.vertexCount >= 1500 && size.z > 0.4f && size.z < 1.5f && size.y > 0.1f && size.y < 0.6f;
                float tip = mesh.bounds.max.z;
                Check($"The {name} is a detailed voxel model the size of the game's guns", voxels && mesh.vertexCount < 60000,
                    $"{mesh.vertexCount} vertices, {size.z * 100:0} x {size.y * 100:0} x {size.x * 100:0} cm");
                Check($"The {name}'s muzzle is at the end of its barrel", Mathf.Abs(muzzle.z - tip) < 0.04f && muzzle.z > size.z * 0.5f + mesh.bounds.min.z,
                    $"muzzle {muzzle.z * 100:0} cm, tip {tip * 100:0} cm");
                Object.Destroy(model);
            }
            Creatures.DeleteAll();
            yield return Wait(1f);

            foreach (var step in GunTests())
                yield return step;
            foreach (var step in FightTests())
                yield return step;
            foreach (var step in TeamTests())
                yield return step;
            foreach (var step in SyringeTests())
                yield return step;
            foreach (var step in BruiseTests())
                yield return step;
        }

        private static IEnumerable ClothesTests()
        {
            var tool = Clothes.Spawner;
            Check("The Clothed Human Spawner is in the terminal", tool != null && tool.Registered && tool.CopyOf != null,
                $"{tool?.Item?.Name} [{tool?.Item?.CategoryName}]");
            Check("It has the Human Spawner's icon", tool?.Item?.Icon != null, tool?.Item?.Icon?.name);
            int slot = tool?.Item != null ? Toolbar.Give(tool.Item) : -1;
            Toolbar.Select(slot);
            yield return Wait(1.5f);
            var held = Toolbar.HeldObject;
            Check("Holding it holds a working Human Spawner", tool != null && tool.IsHeld
                && held != null && held.GetComponent<Il2CppPlayer.Appearances.God.InventoryItems.HumanSpawnerGII>() != null, held?.name);
            yield return ShotAndWait("clothes-held");
            // Put a spawner down with a real click, then have it make someone.
            Click("bas-clothes-place");
            yield return Wait(4f);
            var spawners = GameServices.FindObjects<Il2CppSpawnables.Misc.HumanSpawner>();
            Il2CppSpawnables.Misc.HumanSpawner placed = spawners.Where(s => s.Exists())
                .OrderBy(s => Vector3.Distance(s.transform.position, LocalPlayer.GetPointInFront(4f))).FirstOrDefault();
            Check("A spawner is put down", placed != null, $"{spawners.Count} spawners");
            var clicked = Creatures.Humans.Cast<AbstractCreature>().OrderBy(c => Vector3.Distance(c.GetPosition(), LocalPlayer.GetPointInFront(6f))).FirstOrDefault();
            var clickedChest = clicked?.GetLimb(HumanoidNodeTagValue.Spine);
            Check("Clicking with it makes someone dressed", clickedChest != null && Clothes.Covers(clickedChest, clickedChest.GetPosition()),
                $"{Creatures.Count} people");
            yield return ShotAndWait("clothes-placed");
            AbstractCreature born = null;
            void Watch(AbstractCreature c) => born ??= c;
            GameEvents.CreatureSpawned += Watch;
            var pose = placed != null ? placed.BirthPose : default;
            if (placed != null)
                placed.SpawnHuman(pose.position, pose.rotation);
            for (float end = Now() + 8f; Now() < end && (born == null || Clothes.Busy || Clothes.Worn < 6);)
                yield return null;
            GameEvents.CreatureSpawned -= Watch;
            Check("Someone comes out of it dressed", born != null && Clothes.Worn >= 6, $"{Clothes.Worn} pieces worn");
            yield return Wait(1f);
            yield return ShotAndWait("clothes-born");
            // One of each outfit, in two rows, for a look from the front and the back.
            Creatures.DeleteAll();
            yield return Wait(1f);
            var right = LocalPlayer.CameraRotation * Vector3.right;
            var names = Outfits.Names;
            var people = new List<AbstractCreature>();
            for (int i = 0; i < names.Length; i++)
            {
                int row = i / 6, column = i % 6;
                AbstractCreature person = null;
                var at = LocalPlayer.GetPointInFront(6f + row * 4f) + right * (column - 2.5f) * (1.4f + row * 0.5f);
                foreach (var step in SpawnHuman(at, c => person = c))
                    yield return step;
                if (person != null)
                {
                    Clothes.Dress(person, Outfits.Named(names[i]));
                    people.Add(person);
                }
            }
            for (float end = Now() + 15f; Clothes.Busy && Now() < end;)
                yield return null;
            Check("Every outfit is made", people.Count == names.Length && !Clothes.Busy && Clothes.Worn >= names.Length * 6,
                $"{people.Count} of {names.Length}, {Clothes.Worn} pieces");
            yield return Wait(1f);
            yield return ShotAndWait("clothes-lineup");
            Clothes.SpentMs = Clothes.WorstMs = 0;
            Clothes.SpentFrames = 0;
            yield return Wait(3f);
            Check("Clothes cost little while nothing happens", Clothes.SpentMs / Math.Max(1, Clothes.SpentFrames) < 0.3,
                $"{Clothes.SpentMs / Math.Max(1, Clothes.SpentFrames):0.000} ms a frame, worst {Clothes.WorstMs:0.00} ms, {Clothes.Worn} pieces, raw voxels {Clothes.RawVoxels}, hooks {Clothes.Hooked}");
            foreach (var person in people)
                person.SetFacing((person.GetFacing() ?? 0f) + 180f);
            yield return Wait(2.5f);
            yield return ShotAndWait("clothes-backs");
            for (int i = 0; i < people.Count; i++)
            {
                people[i].SetFacing((people[i].GetFacing() ?? 0f) + 180f);
                Hang(people[i], 2.2f);
                yield return Wait(1.2f);
                yield return ShotAndWait("clothes-close-" + names[i].ToLowerInvariant().Replace(' ', '-'));
                if (i < people.Count - 1)
                {
                    people[i].Delete();
                    yield return Wait(0.3f);
                }
            }
            // The last one gets hurt: the cloth over the wounds tears, and the hat comes off the head.
            var victim = people.LastOrDefault();
            var chest = victim?.GetLimb(HumanoidNodeTagValue.Spine);
            int before = Clothes.ClothOn(chest);
            float shape = chest != null ? chest.GetWholeness() : 0f;
            Clothes.SpentMs = Clothes.WorstMs = 0;
            Clothes.SpentFrames = 0;
            if (chest != null)
            {
                // Real bullets, fired from just in front of the chest: a shotgun blast and two rifle rounds.
                var on = chest.GetMovingTransform();
                var front = on.TransformDirection(Vector3.forward);
                var at = on.TransformPoint(new Vector3(0.05f, 0.08f, 0f));
                for (int i = 0; i < 8; i++)
                    FruktSharedLibrary.Combat.Bullets.Launch(at + front, FruktSharedLibrary.Combat.Bullets.Spread(-front, 4f), FruktSharedLibrary.Combat.Bullets.Caliber.Pellet);
                FruktSharedLibrary.Combat.Bullets.Launch(on.TransformPoint(new Vector3(-0.12f, -0.02f, 0f)) + front, -front, FruktSharedLibrary.Combat.Bullets.Caliber.Rifle, 600f);
                FruktSharedLibrary.Combat.Bullets.Launch(on.TransformPoint(new Vector3(0.14f, 0.15f, 0f)) + front, -front, FruktSharedLibrary.Combat.Bullets.Caliber.Rifle, 600f);
            }
            yield return Wait(2f);
            Log($"Chest wholeness {shape:0.0} -> {(chest != null ? chest.GetWholeness() : 0f):0.0}");
            Log($"Clothes while shot: {Clothes.SpentMs / Math.Max(1, Clothes.SpentFrames):0.000} ms a frame, worst {Clothes.WorstMs:0.00} ms");
            Check("Cloth over a wound tears", chest != null && Clothes.ClothOn(chest) < before && Clothes.ClothOn(chest) > before / 3,
                $"{before} -> {Clothes.ClothOn(chest)} voxels");
            yield return Wait(2f);
            Check("The game's blood gets on the clothes", Clothes.BloodStamps > 0, $"{Clothes.BloodStamps} of {Clothes.AllStamps} stamps");
            yield return ShotAndWait("clothes-torn");
            // An arm cut off keeps its sleeve, and the body keeps the rest.
            var arm = victim?.GetLimb(HumanoidNodeTagValue.LeftArm);
            int sleeve = Clothes.ClothOn(arm), shirt = Clothes.ClothOn(chest);
            arm?.Detach();
            yield return Wait(2f);
            Check("A cut-off arm keeps its sleeve and the body its clothes", arm != null && sleeve > 0 && Clothes.ClothOn(arm) > sleeve / 2
                && Clothes.ClothOn(chest) > shirt / 2 && Clothes.ClothOn(victim.GetLimb(HumanoidNodeTagValue.LeftLeg)) > 0,
                $"sleeve {sleeve} -> {Clothes.ClothOn(arm)}, shirt {shirt} -> {Clothes.ClothOn(chest)}");
            yield return ShotAndWait("clothes-arm-off");
            // A thigh cut through the middle: the trouser leg on the part that comes off goes with it.
            var thigh = victim?.GetLimb(HumanoidNodeTagValue.RightLeg);
            int legBefore = Clothes.ClothOn(thigh);
            if (thigh != null)
            {
                var on = thigh.GetMovingTransform();
                for (float x = -0.07f; x <= 0.071f; x += 0.035f)
                for (float z = -0.07f; z <= 0.071f; z += 0.035f)
                    FruktSharedLibrary.Combat.Damage.Apply(thigh, on.TransformPoint(new Vector3(x, -0.2f, z)), 2, 100000f);
            }
            yield return Wait(2.5f);
            Check("Cutting through a leg takes its cloth with the part that comes off", Clothes.CutOff > 0 && Clothes.ClothCutOff > 50,
                $"{Clothes.CutOff} cut-off pieces, {Clothes.ClothCutOff} voxels on them, leg {legBefore} -> {Clothes.ClothOn(thigh)}");
            yield return ShotAndWait("clothes-leg-cut");
            var withHat = Outfits.Names.Select(Outfits.Named).First(o => o.Hat != null).Name;
            AbstractCreature hatted = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) + right * 1.5f, c => hatted = c))
                yield return step;
            Clothes.Dress(hatted, Outfits.Named(withHat));
            for (float end = Now() + 5f; Clothes.Busy && Now() < end;)
                yield return null;
            Check("A hat is worn", Clothes.HatOn(hatted), withHat);
            var head = hatted?.GetLimb(HumanoidNodeTagValue.Head);
            if (head != null)
            {
                // Rifle rounds through the top of the head, under the hat.
                var on = head.GetMovingTransform();
                foreach (var (x, y) in new[] { (-0.09f, 0.2f), (0f, 0.2f), (0.09f, 0.2f), (-0.05f, 0.14f), (0.05f, 0.14f), (0f, 0.08f) })
                {
                    var at = on.TransformPoint(new Vector3(x, y, 0f));
                    var across = on.TransformDirection(Vector3.forward);
                    FruktSharedLibrary.Combat.Bullets.Launch(at + across, -across, FruktSharedLibrary.Combat.Bullets.Caliber.Rifle, 600f);
                }
            }
            yield return Wait(2f);
            Check("A badly hurt head loses its hat", !Clothes.HatOn(hatted), $"head {head?.GetWholeness():0.0}");
            yield return ShotAndWait("clothes-hat-off");
        }

        private static IEnumerable BruiseTests()
        {
            // A punch on the chest: red, then purple, then green and yellow, then gone.
            AbstractCreature person = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(3f), c => person = c))
                yield return step;
            Check("Someone to bruise", person != null);
            if (person == null)
                yield break;
            Hang(person, 1.5f);
            yield return Wait(0.5f);
            var chest = person.GetLimb(HumanoidNodeTagValue.Spine);
            var from = LocalPlayer.CameraPosition;
            bool aimed = Physics.Raycast(from, chest.GetPosition() + Vector3.up * 0.08f - from, out var hit, 5f, Layers.Puppet, QueryTriggerInteraction.Ignore)
                && Creatures.LimbFromCollider(hit.collider)?.Pointer == chest.Pointer;
            Check("The chest is in front of the camera", aimed);
            // A short-lived bruise, watched as it heals: the colour has to change bit by bit, never in jumps.
            int before = Bruises.Count;
            const float life = 16f;
            Bruises.Add(chest, hit.point, hit.normal, 0.9f, life);
            Check("A knock leaves a bruise", Bruises.Count == before + 1 && Bruises.On(chest) == 1, $"{Bruises.On(chest)} on the chest");
            Bruises.Add(chest, hit.point + Vector3.right * 0.01f, hit.normal, 0.5f, life);
            Check("A knock on a bruise makes it worse, not another one", Bruises.On(chest) == 1);
            float started = Now();
            foreach (float at in new[] { 0.6f, 2f, 4f, 6f, 8f, 10f, 12f, 14f })
            {
                while (Now() - started < at)
                    yield return null;
                Shot($"bas-bruise-{at:00.0}s");
            }
            for (float end = started + life + 2f; Now() < end;)
                yield return null;
            Check("It heals away", Bruises.On(chest) == 0);
            Shot("bas-bruise-gone");
            yield return Wait(1f);

            // A Health Syringe takes them away.
            Bruises.Add(chest, hit.point, hit.normal, 0.9f);
            Syringes.Inject(SyringeKinds.Health, chest, 1f);
            yield return null;
            Check("A Health Syringe heals bruises", Bruises.On(chest) == 0);
            yield return Wait(1.5f);

            // A fall: dropped from high up, they bruise where they land.
            person.SetFrozen(false);
            person.TeleportTo(LocalPlayer.GetPointInFront(4f) + Vector3.up * 7f);
            Physics.SyncTransforms();
            int beforeFall = Bruises.Count;
            yield return Wait(3.5f);
            Shot("bas-bruise-fall");
            Check("A hard fall bruises them", Bruises.Count > beforeFall, $"{Bruises.Count - beforeFall} bruises");
            person.Delete();
        }

        // ------------------------------------------------------------ guns

        private static IEnumerable GunTests()
        {
            int slot = Enumerable.Range(0, Toolbar.SlotCount).Where(s => Toolbar.CanChange(s) && Toolbar.IsEmpty(s)).DefaultIfEmpty(Toolbar.SlotCount - 1).First();

            // A dummy hanging in the crosshair, frozen so it stays there.
            AbstractCreature dummy = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(5f), c => dummy = c))
                yield return step;
            Check("A dummy spawns", dummy != null);
            if (dummy == null)
                yield break;
            Hang(dummy, 5f);

            foreach (var gun in Guns.All)
            {
                Check($"{gun.Name} goes on the toolbar", Toolbar.Put(gun.Item, slot) && Toolbar.Select(slot));
                yield return Wait(1f);
                Check($"The player holds the {gun.Name}", gun.IsHeld && gun.HeldObject != null);
                yield return ShotAndWait("bas-held-" + gun.Name.Replace(' ', '-').ToLowerInvariant());
            }

            // Moth-9, with a real click and then held down.
            Toolbar.Put(Guns.Smg.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            Hang(dummy, 5f);
            float before = Hurt(dummy);
            int shots = Guns.Smg.ShotsFired;
            Click("bas-smg-click");
            for (float end = Now() + 3f; Guns.Smg.ShotsFired == shots && Now() < end;)
                yield return null;
            Check("A real click fires the Moth-9", Guns.Smg.ShotsFired > shots);
            shots = Guns.Smg.ShotsFired;
            FruktLog.Msg("[SelfTest] MOUSEDOWN bas-smg-hold");
            yield return Wait(1f);
            FruktLog.Msg("[SelfTest] MOUSEUP bas-smg-hold");
            yield return Wait(0.3f);
            Check("Holding the trigger keeps the Moth-9 firing", Guns.Smg.ShotsFired - shots >= 6, $"{Guns.Smg.ShotsFired - shots} shots in a second");
            yield return Wait(0.5f);
            Check("The Moth-9 hurts the dummy", Hurt(dummy) > before, $"{before:0.00} -> {Hurt(dummy):0.00}");
            Shot("bas-smg-hits");

            foreach (var step in Fire(Guns.Shotgun, dummy, slot))
                yield return step;

            // The Heron-R goes through two people in a row.
            // A fresh person for the rail: the first one's middle has been shot away by now.
            dummy.Delete();
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(5f), c => dummy = c))
                yield return step;
            AbstractCreature second = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(8f), c => second = c))
                yield return step;
            Hang(dummy, 5f);
            Hang(second, 7.5f);
            Toolbar.Put(Guns.Railgun.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            Hang(dummy, 5f);
            Hang(second, 7.5f);
            float firstBefore = Hurt(dummy), secondBefore = Hurt(second);
            Check("The Heron-R fires", Guns.Railgun.TryFire());
            yield return Wait(0.5f);
            Check("The rail goes through both people", Hurt(dummy) > firstBefore && Hurt(second) > secondBefore,
                $"first {firstBefore:0.00} -> {Hurt(dummy):0.00}, second {secondBefore:0.00} -> {Hurt(second):0.00}");
            Shot("bas-rail");
            second.Delete();

            // The Tusk-40's rocket flies and blows up on the dummy.
            Toolbar.Put(Guns.Launcher.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            Hang(dummy, 6f);
            before = Hurt(dummy);
            Vector3? blast = null;
            void OnBlast(Vector3 at) => blast = at;
            Guns.Exploded += OnBlast;
            Check("The Tusk-40 fires a rocket", Guns.Launcher.TryFire() && Guns.RocketsInFlight == 1);
            yield return Wait(0.08f);
            Shot("bas-rocket");
            for (float end = Now() + 3f; blast == null && Now() < end;)
                yield return null;
            Guns.Exploded -= OnBlast;
            Check("The blast throws fire, smoke and debris", FruktSharedLibrary.Combat.Effects.Count > 80, $"{FruktSharedLibrary.Combat.Effects.Count} cubes");
            Check("The rocket blows up on the dummy", blast.HasValue && Vector3.Distance(blast.Value, dummy.GetPosition()) < 1.5f,
                blast.HasValue ? $"{Vector3.Distance(blast.Value, dummy.GetPosition()):0.00} m away" : "it never went off");
            Shot("bas-blast");
            yield return Wait(0.5f);
            Check("The blast hurts the dummy", Hurt(dummy) > before, $"{before:0.00} -> {Hurt(dummy):0.00}");
            dummy.Delete();

            // A blast next to someone standing free wounds them and throws them.
            AbstractCreature standing = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(6f), c => standing = c))
                yield return step;
            Check("Someone stands for the blast", standing != null);
            if (standing != null)
            {
                yield return Wait(1f);
                var from = standing.GetPosition();
                float hurtBefore = Hurt(standing);
                Guns.Detonate(from + new Vector3(1.5f, 0f, 0f));
                yield return Wait(0.5f);
                Shot("bas-blast-person");
                yield return Wait(0.8f);
                float moved = Vector3.Distance(from, standing.GetPosition());
                Check("A blast beside someone throws them", moved > 1f, $"{moved:0.0} m");
                Check("A blast beside someone shreds them", Hurt(standing) > hurtBefore + 400f, $"{hurtBefore:0.0} -> {Hurt(standing):0.0}");
                standing.Delete();
            }

            // A blast right on someone blows them apart.
            AbstractCreature target = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(6f), c => target = c))
                yield return step;
            Check("Someone stands on the blast", target != null);
            if (target != null)
            {
                yield return Wait(1f);
                var already = new HashSet<IntPtr>(Creatures.All.Select(c => c.Pointer));
                var centre = target.GetPosition();
                Guns.Detonate(centre + Vector3.up * 0.3f);
                yield return Wait(0.6f);
                Shot("bas-blast-apart");
                yield return Wait(0.6f);
                var pieces = Creatures.All.Where(c => c.IsValid() && !already.Contains(c.Pointer)).ToList();
                Check("A blast on someone blows them apart", pieces.Count >= 6, $"{pieces.Count} pieces");
                float flown = pieces.Select(c => Vector3.Distance(centre, c.GetPosition())).DefaultIfEmpty(0f).Max();
                Check("The pieces fly", flown > 3f, $"furthest {flown:0.0} m");
                foreach (var piece in pieces)
                    piece.Delete();
                target.Delete();
            }

            // The Gale-2 throws a crate; the Halt-1 stops one and lets it go.
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var crate = Spawner.SpawnMesh(cube.GetComponent<MeshFilter>().sharedMesh, LocalPlayer.CameraPosition + LocalPlayer.Forward * 4f, mass: 20f);
            Object.Destroy(cube);
            Spawned.Add(crate);
            var body = crate.GetComponent<Rigidbody>();
            Toolbar.Put(Guns.AirCannon.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            Place(body, 4f);
            Check("The Gale-2 fires", Guns.AirCannon.TryFire());
            yield return new WaitForFixedUpdate();
            Check("The Gale-2 throws the crate", body.velocity.magnitude > 15f, $"{body.velocity.magnitude:0.0} m/s");
            yield return Wait(1f);

            Toolbar.Put(Guns.FreezeGun.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            body.isKinematic = false;
            Place(body, 4f);
            Guns.FreezeGun.TryFire();
            Check("The Halt-1 freezes the crate", body.isKinematic && Guns.IsFrozen(body));
            yield return Wait(0.5f);
            Place(body, 4f);
            Guns.FreezeGun.TryFire();
            Check("A second shot thaws it", !body.isKinematic && !Guns.IsFrozen(body));
            Object.Destroy(crate);
            Toolbar.Clear(slot);
            Toolbar.Select(Toolbar.CursorSlot);
        }

        private static IEnumerable Fire(ModGun gun, AbstractCreature dummy, int slot)
        {
            Toolbar.Put(gun.Item, slot);
            Toolbar.Select(slot);
            yield return Wait(0.8f);
            Hang(dummy, 5f);
            float before = Hurt(dummy);
            Check($"The {gun.Name} fires", gun.TryFire());
            yield return Wait(0.5f);
            Check($"The {gun.Name} hurts the dummy", Hurt(dummy) > before, $"{before:0.00} -> {Hurt(dummy):0.00}");
            Shot("bas-" + gun.Name.Replace(' ', '-').ToLowerInvariant());
        }

        // ------------------------------------------------------------ fights

        private static IEnumerable FightTests()
        {
            Creatures.DeleteAll();
            yield return Wait(1f);
            var right = LocalPlayer.CameraRotation * Vector3.right;
            AbstractCreature a = null, b = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) - right * 1.3f, c => a = c))
                yield return step;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) + right * 1.3f, c => b = c))
                yield return step;
            Check("Two people spawn for a fight", a != null && b != null);
            if (a == null || b == null)
                yield break;
            Log($"They're called {a.GetDisplayName()} and {b.GetDisplayName()}");
            yield return Wait(2f);

            // The right-click menu has the new lines (seen in the screenshot).
            a.SetFrozen(true);
            a.TeleportTo(LocalPlayer.CameraPosition + LocalPlayer.Forward * 3f);
            yield return Wait(0.5f);
            FruktLog.Msg("[SelfTest] RCLICK bas-context-menu");
            yield return Wait(1f);
            Shot("bas-context-menu");
            yield return Wait(0.5f);
            Check("The right-click menu opened", ContextMenus.IsOpen);
            ContextMenus.Close();
            yield return Wait(0.5f);
            a.SetFrozen(false);
            a.TeleportTo(LocalPlayer.GetPointInFront(4f) - right * 1.3f + Vector3.up * 0.9f);
            yield return Wait(3f);

            float startDistance = Vector3.Distance(a.GetPosition(), b.GetPosition());
            Check("Fight nearest starts a fight", Fights.Start(a, out string why), why);
            Check("They fight the other person", Fights.TargetOf(a)?.Pointer == b.Pointer);
            Check("The other person fights back", Fights.IsFighting(b) && Fights.TargetOf(b)?.Pointer == a.Pointer);
            float closest = startDistance;
            float hurtBefore = Hurt(a) + Hurt(b);
            float guard = float.PositiveInfinity;
            float restingDrop = Fights.FistDrop(a);
            for (float end = Now() + 15f; Now() < end && Fights.PunchesLanded + Fights.PunchesBlocked < 5;)
            {
                closest = Mathf.Min(closest, Vector3.Distance(a.GetPosition(), b.GetPosition()));
                if (closest < Fights.Reach + 0.3f)
                    guard = Mathf.Min(guard, Fights.FistDrop(a));
                yield return null;
            }
            for (int i = 1; i <= 4; i++)
            {
                Shot("bas-fight-" + i);
                yield return Wait(0.6f);
            }
            yield return Wait(1.5f);
            Check("They walk up to each other", closest < Fights.Reach + 0.4f, $"{startDistance:0.0} m -> {closest:0.0} m");
            Check("They put their fists up", guard < 0.35f, $"fists {restingDrop:0.00} m under the head at rest, {guard:0.00} m in the fight");
            Check("Punches connect", Fights.PunchesLanded >= 1 && Fights.PunchesLanded + Fights.PunchesBlocked >= 3,
                $"{Fights.PunchesLanded} landed, {Fights.PunchesBlocked} blocked");
            Check("Punches leave bruises", Bruises.Count > 0, $"{Bruises.Count} bruises");
            Check("Punches hurt", Hurt(a) + Hurt(b) > hurtBefore, $"{hurtBefore:0.00} -> {Hurt(a) + Hurt(b):0.00}");
            yield return Wait(4f);
            yield return ShotAndWait("bas-fight-later");
            Fights.Stop(a);
            Check("Stop fighting stops them", !Fights.IsFighting(a));
            Fights.StopAll();
            Check("Stop all fights stops everyone", Fights.Count == 0);
        }

        // ------------------------------------------------------------ teams

        private static IEnumerable TeamTests()
        {
            Creatures.DeleteAll();
            yield return Wait(1f);
            var right = LocalPlayer.CameraRotation * Vector3.right;
            AbstractCreature a = null, b = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(5f) - right * 1.5f, c => a = c))
                yield return step;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(5f) + right * 1.5f, c => b = c))
                yield return step;
            if (a == null || b == null)
            {
                Check("Two people spawn for the team test", false);
                yield break;
            }
            yield return Wait(2f);

            var red = Teams.Find("Red");
            var blue = Teams.Find("Blue");
            Teams.Join(a, red);
            Teams.Join(b, red);
            Check("Both are on Red", Teams.Of(a) == red && Teams.Of(b) == red && Teams.AreAllies(a, b));
            Check("Teammates won't fight each other", !Fights.Start(a, out string why), why);
            yield return Wait(0.3f);
            var tag = Teams.TagOf(a);
            Check("Team members get a name tag in the game's font", tag != null && tag.Exists && tag.Text == "Red" && tag.OnScreen);
            yield return ShotAndWait("bas-team-tags");

            Teams.Join(b, blue);
            Check("Changing team changes the tag", Teams.TagOf(b)?.Text == "Blue");
            Check("Red will fight Blue", Fights.Start(a, out why) && Fights.TargetOf(a)?.Pointer == b.Pointer, why);
            yield return Wait(1f);
            Teams.Join(b, red);
            yield return Wait(0.5f);
            Check("A fight stops when they end up on the same team", !Fights.IsFighting(a) && !Fights.IsFighting(b));

            // Teams the player makes.
            var made = Teams.Add("  Test Squad ", Teams.Colours[5].Color, out why);
            Check("A new team can be made", made != null && made.Name == "Test Squad" && Teams.All.Contains(made), why);
            Check("Team names can't be used twice", Teams.Add("test squad", Color.white, out why) == null && why != null, why);
            Check("Teams need a name", Teams.Add("   ", Color.white, out why) == null, why);
            Check("Made teams are saved", Settings.LoadTeams().Any(t => t.Name == "Test Squad"));
            Teams.Join(a, made);
            Check("People can join a made team", Teams.Of(a) == made && Teams.MembersOf(made).Count == 1);
            Check("A made team can be deleted", Teams.Remove(made) && Teams.Find("Test Squad") == null && Teams.Of(a) == null);
            Check("Deleting it takes it out of the save", !Settings.LoadTeams().Any(t => t.Name == "Test Squad"));
            Check("Any team can be deleted, even the four it starts with", Teams.Remove(red) && Teams.Find("Red") == null && !Settings.LoadTeams().Any(t => t.Name == "Red"));
            Teams.Add("Red", Teams.Colours[0].Color, out _);

            Check("Split everyone puts two people on different teams", Teams.SplitEveryone() == 2 && Teams.Of(a) != Teams.Of(b) && Teams.Of(a) != null);
            var sizes = Teams.All.Select(t => Teams.MembersOf(t).Count).ToList();
            Check("The split is as even as it can be", sizes.Max() - sizes.Min() <= 1, string.Join(", ", sizes));
            Check("Everyone fights starts both", Fights.EveryoneFights() == 2 && Fights.Count == 2);
            yield return Wait(4f);
            yield return ShotAndWait("bas-team-fight");
            Fights.StopAll();
            Teams.ClearMembers();
            Check("Leaving a team takes the tag away", tag != null && !tag.Exists && Teams.TagOf(a) == null);
        }


        // ------------------------------------------------------------ syringes

        private static IEnumerable SyringeTests()
        {
            Creatures.DeleteAll();
            yield return Wait(1f);
            var health = SyringeKinds.Health;
            Check("The Health Syringe is under Syringes", health.Prop.Registered && health.Prop.Item?.CategoryName == "Syringes", health.Prop.Item?.CategoryName);

            // A close look at one.
            var look = health.Prop.Place(LocalPlayer.CameraPosition + LocalPlayer.Forward * 0.45f,
                Quaternion.LookRotation(LocalPlayer.CameraRotation * Vector3.right) * Quaternion.Euler(0f, 0f, 0f));
            Check("A syringe can be put in the world", look.Exists());
            if (look.Exists())
            {
                look.GetComponent<Rigidbody>().isKinematic = true;
                Spawned.Add(look);
                yield return ShotAndWait("bas-syringe");
                Object.Destroy(look);
            }

            AbstractCreature patient = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => patient = c))
                yield return step;
            Check("Someone spawns for the syringe", patient != null);
            if (patient == null)
                yield break;
            // Cut first, and let it start bleeding, before they're held still.
            // Shot from just in front of each leg: fired from the camera, a bullet can catch on part of someone who has
            // only just appeared.
            foreach (var part in new[] { HumanoidNodeTagValue.LeftLeg, HumanoidNodeTagValue.RightLeg })
            {
                var limb = patient.GetLimb(part);
                if (limb == null)
                    continue;
                var line = (limb.GetPosition() - LocalPlayer.CameraPosition).normalized;
                FruktSharedLibrary.Combat.Bullets.Launch(limb.GetPosition() - line, line);
            }
            patient.DrainBlood(patient.GetBloodCapacity() * 0.5f);
            yield return Wait(1.5f);
            Hang(patient, 2.6f);
            yield return Wait(0.5f);
            float bloodBefore = patient.GetBlood();
            float hurtBefore = Hurt(patient);
            int limbsBefore = patient.GetLimbCount();
            int bleedingBefore = patient.GetLimbs().Sum(l => l.GetBleedingWoundCount());

            // Thrown at their middle the way the throw key does it, from the camera at the crosshair.
            Check("The throw key is a setting", Settings.ThrowKey != null, Settings.ThrowKey?.ToString() ?? "none");
            var from = LocalPlayer.CameraPosition + LocalPlayer.Forward * 0.9f;
            var syringe = health.Prop.Place(from, Quaternion.LookRotation(-LocalPlayer.Forward));
            Spawned.Add(syringe);
            AbstractLimb hit = null;
            void OnStab(Syringes.Kind kind, AbstractLimb limb) => hit = limb;
            Syringes.Stabbed += OnStab;
            yield return null;
            Check("A syringe can be thrown", Syringes.Throw(syringe, LocalPlayer.CameraPosition, LocalPlayer.Forward));
            for (float end = Now() + 2f; hit == null && Now() < end;)
                yield return null;
            Syringes.Stabbed -= OnStab;
            Check("A thrown syringe sticks in", hit != null && hit.GetCreature() == patient && Syringes.IsStuck(syringe), hit?.GetHumanPart().ToString() ?? "it missed");
            if (hit == null && syringe.Exists())
                Check("Stabbing it in by hand works", Syringes.StabNow(syringe, patient.GetLimb(HumanoidNodeTagValue.Spine)));
            yield return Wait(0.25f);
            Shot("bas-syringe-stuck");
            yield return Wait(1.2f);
            Check("The plunger goes down and it's empty", Syringes.IsEmpty(syringe));
            Check("The dose is working", Syringes.Active.Any(d => d.Creature == patient && d.Kind == health));
            yield return Wait(health.Seconds + 0.5f);
            float bloodAfter = patient.GetBlood();
            int bleedingAfter = patient.GetLimbs().Sum(l => l.GetBleedingWoundCount());
            Check("The Health Syringe refills the blood", bloodAfter > bloodBefore + patient.GetBloodCapacity() * 0.3f && bloodAfter >= patient.GetBloodCapacity() * 0.95f,
                $"{bloodBefore:0} -> {bloodAfter:0} of {patient.GetBloodCapacity():0}");
            Check("The Health Syringe stops the bleeding", bleedingBefore > 0 && bleedingAfter == 0, $"{bleedingBefore} -> {bleedingAfter} wounds");
            for (float end = Now() + 4f; FruktSharedLibrary.Entities.Tissue.Active > 0 && Now() < end;)
                yield return null;
            // Hurt counts from -99 a limb, so this is how much is actually missing.
            float goneBefore = hurtBefore + 99f * limbsBefore, goneAfter = Hurt(patient) + 99f * patient.GetLimbCount();
            Check("The Health Syringe grows the flesh back", goneBefore > 1f && goneAfter < goneBefore * 0.3f, $"{goneBefore:0.0} -> {goneAfter:0.0} missing");
            Check("It doesn't grow new limbs", patient.GetLimbCount() == limbsBefore, $"{limbsBefore} -> {patient.GetLimbCount()}");
            Check("The dose wears off", !Syringes.Active.Any(d => d.Creature == patient));
            Check("An empty syringe does nothing", !Syringes.StabNow(syringe, patient.GetLimb(HumanoidNodeTagValue.Head)));
            Shot("bas-syringe-after");
            yield return Wait(1f);
            patient.Delete();

            foreach (var step in SyringeKindTests())
                yield return step;
        }

        private static IEnumerable SyringeKindTests()
        {
            Check("All fifteen syringes are under Syringes", Syringes.All.Count == 15 && Syringes.All.All(k => k.Prop.Registered && k.Prop.Item?.CategoryName == "Syringes"),
                string.Join(", ", Syringes.All.Select(k => k.Name)));
            AbstractCreature person = null;
            float HeadY() => person.GetLimb(HumanoidNodeTagValue.Head)?.GetPosition().y ?? 0f;
            AbstractLimb Part(HumanoidNodeTagValue part) => person.GetLimb(part);

            // Knockout: they drop, and come round once it wears off.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            float standing = HeadY();
            Syringes.Inject(SyringeKinds.Knockout, Part(HumanoidNodeTagValue.Spine), 4f);
            yield return Wait(3f);
            Check("The Knockout Syringe drops them", standing - HeadY() > 0.7f && person.GetCognition() < 5f, $"head {standing:0.00} -> {HeadY():0.00}, awake {person.GetCognition():0}");
            yield return Wait(4f);
            Check("They come round afterwards", person.GetCognition() > 50f, $"awake {person.GetCognition():0}");
            person.Delete();

            // Acid: the part it goes into is eaten away, and the parts next to it get some.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            Hang(person, 3f);
            var forearm = Part(HumanoidNodeTagValue.LeftForearm);
            var arm = Part(HumanoidNodeTagValue.LeftArm);
            Syringes.Inject(SyringeKinds.Acid, forearm);
            yield return Wait(1.5f);
            Shot("bas-syringe-acid");
            yield return Wait(SyringeKinds.Acid.Seconds);
            float forearmLeft = forearm.Exists() ? forearm.GetWholeness() : 0f, armLeft = arm.Exists() ? arm.GetWholeness() : 0f;
            Check("The Acid Syringe eats the part away", forearmLeft < 20f, $"{forearmLeft:0}% left");
            Check("It spreads to the part next to it", armLeft < 90f, $"{armLeft:0}% left");
            person.Delete();

            // Bone Eater: the bones go.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            float Bones() => person.GetLimbs().SelectMany(l => l.GetAllOrgans()).Where(o => o.TryCast<Il2CppLVA.Organs.Variants.Human.Bone>() != null)
                .Select(o => o.GetIntegrity()).DefaultIfEmpty(-1f).Average();
            float bonesBefore = Bones();
            standing = HeadY();
            Syringes.Inject(SyringeKinds.BoneEater, Part(HumanoidNodeTagValue.Spine), 8f);
            yield return Wait(6f);
            Shot("bas-syringe-bones");
            Check("The Bone Eater Syringe eats the bones", bonesBefore > 0f && Bones() < bonesBefore * 0.2f, $"bones {bonesBefore:0.##} -> {Bones():0.##}");
            Check("They fold up", standing - HeadY() > 0.7f, $"head {standing:0.00} -> {HeadY():0.00}");
            var knee = Part(HumanoidNodeTagValue.LeftKnee);
            Check("Their joints go loose", SyringeKinds.IsLoose(knee) && SyringeKinds.IsLoose(Part(HumanoidNodeTagValue.RightForearm)));
            yield return Wait(2.5f);
            // The bones grow back with a Health Syringe, and the joints firm up again.
            Syringes.Inject(SyringeKinds.Health, Part(HumanoidNodeTagValue.Spine), 2f);
            for (float end = Now() + 8f; Now() < end && SyringeKinds.IsLoose(knee);)
                yield return null;
            Check("The joints firm up when the bones grow back", !SyringeKinds.IsLoose(knee), $"bones {Bones():0.##}");
            person.Delete();

            // Durability: a fresh wound grows back within a second or two.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            Hang(person, 3f);
            Syringes.Inject(SyringeKinds.Durability, Part(HumanoidNodeTagValue.Spine), 12f);
            yield return Wait(0.5f);
            var cut = Part(HumanoidNodeTagValue.RightForearm);
            FruktSharedLibrary.Combat.Damage.Apply(cut, cut.GetPosition(), 8, 10f);
            // It heals so fast that the lowest it gets is what counts.
            float wounded = 100f;
            for (float end = Now() + 1.5f; Now() < end;)
            {
                yield return null;
                wounded = Mathf.Min(wounded, cut.GetWholeness());
            }
            yield return Wait(1.5f);
            Check("The Durability Syringe heals new wounds fast", wounded < 99f && cut.GetWholeness() >= 99f, $"{wounded:0.0} -> {cut.GetWholeness():0.0}");
            person.Delete();

            // Adrenaline: no pain and no fainting from blood loss while it lasts.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            Syringes.Inject(SyringeKinds.Adrenaline, Part(HumanoidNodeTagValue.Spine), 6f);
            person.DrainBlood(person.GetBloodCapacity() * 0.8f);
            var leg = Part(HumanoidNodeTagValue.LeftLeg);
            FruktSharedLibrary.Combat.Damage.Apply(leg, leg.GetPosition(), 6, 5f);
            yield return Wait(3f);
            Check("The Adrenaline Syringe keeps them awake and out of pain", person.GetCognition() > 95f && person.GetPain() < 1f,
                $"awake {person.GetCognition():0}, pain {person.GetPain():0.#}");
            person.Delete();

            // Float: up they go.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                yield return step;
            standing = HeadY();
            Syringes.Inject(SyringeKinds.Float, Part(HumanoidNodeTagValue.Spine), 4f);
            yield return Wait(3f);
            Shot("bas-syringe-float");
            Check("The Float Syringe lifts them", HeadY() - standing > 1.5f, $"head {standing:0.00} -> {HeadY():0.00}");
            yield return Wait(1.5f);
            person.Delete();

            // Explosive: it goes off where they are.
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(6f), c => person = c))
                yield return step;
            var where = person.GetPosition();
            float whole = Hurt(person);
            var others = new HashSet<IntPtr>(Creatures.All.Select(c => c.Pointer));
            Syringes.Inject(SyringeKinds.Explosive, Part(HumanoidNodeTagValue.Spine));
            yield return Wait(SyringeKinds.Explosive.Seconds - 0.5f);
            Check("It hasn't gone off yet", Hurt(person) < whole + 5f);
            yield return Wait(1.2f);
            // They come apart: the pieces are new bodies of their own.
            int pieces = Creatures.All.Count(c => c.IsValid() && !others.Contains(c.Pointer));
            Check("The Explosive Syringe blows them up", Hurt(person) > whole + 300f && pieces >= 4, $"{pieces} pieces");
            foreach (var piece in Creatures.All.Where(c => c.IsValid() && !others.Contains(c.Pointer)).ToList())
                piece.Delete();
            Check("The blast throws what's left", Hurt(person) > whole + 300f && Vector3.Distance(where, person.GetPosition()) > 0.5f,
                $"{whole:0} -> {Hurt(person):0}, thrown {Vector3.Distance(where, person.GetPosition()):0.0} m");
            yield return Wait(1f);
            Creatures.DeleteAll();
            yield return Wait(0.5f);

            // Rage: they start a fight.
            var right = LocalPlayer.CameraRotation * Vector3.right;
            AbstractCreature other = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) - right, c => person = c))
                yield return step;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) + right, c => other = c))
                yield return step;
            Teams.ClearMembers();
            Syringes.Inject(SyringeKinds.Rage, Part(HumanoidNodeTagValue.Spine));
            yield return Wait(0.5f);
            Check("The Rage Syringe starts a fight", Fights.IsFighting(person) && Fights.TargetOf(person) == other);
            Fights.StopAll();
            Creatures.DeleteAll();
            yield return Wait(0.5f);
        }

        // ------------------------------------------------------------ demo

        // A crowd of dressed people fighting, with frame times logged: for judging performance and looks by eye.
        private static IEnumerable Demo()
        {
            var people = new List<AbstractCreature>();
            var right = Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized;
            for (int i = 0; i < (_duelOnly ? 0 : 10); i++)
            {
                var at = LocalPlayer.GetPointInFront(5f + (i / 5) * 3f) + right * ((i % 5) - 2f) * 2f;
                foreach (var step in SpawnHuman(at, c => people.Add(c)))
                    yield return step;
            }
            if (!_duelOnly)
            {
                foreach (var step in Frames("10 people undressed", 5f))
                    yield return step;
                foreach (var person in people)
                    Clothes.Dress(person);
                for (float end = Now() + 20f; Clothes.Busy && Now() < end;)
                    yield return null;
                Log($"Clothes: {Clothes.Worn} pieces, {Clothes.Vertices} vertices, {Clothes.Materials} materials");
                foreach (var step in Frames("10 people dressed, standing", 5f))
                    yield return step;
                Shot("demo-dressed");
                yield return Wait(1.5f);
                Fights.EveryoneFights();
                for (int round = 1; round <= 4; round++)
                {
                    foreach (var step in Frames($"10 fighting, {round * 5} s", 5f))
                        yield return step;
                }
                Shot("demo-crowd");
                Log(FightStats());
                Fights.StopAll();
                Creatures.DeleteAll();
                yield return Wait(2f);
            }

            if (!_insideOnly)
            {
                // One on one, close up, with nobody else about.
                Creatures.DeleteAll();
                yield return Wait(1f);
                AbstractCreature a = null, b = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4.5f) - right * 0.7f, c => a = c))
                    yield return step;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4.5f) + right * 0.7f, c => b = c))
                    yield return step;
                Clothes.Dress(b);
                for (float end = Now() + 10f; Clothes.Busy && Now() < end;)
                    yield return null;
                Fights.Start(a, out _);
                for (int round = 1; round <= 30; round++)
                {
                    yield return Wait(2f);
                    Shot("demo-duel-" + round);
                    Log($"duel {round * 2} s: {FightStats()}, A {Describe(a)}, B {Describe(b)}");
                }
                Fights.StopAll();
                Creatures.DeleteAll();
                yield return Wait(2f);
            }

            // The models, drawn with joined faces: the terminal's tabs and a gun in hand.
            if (_insideOnly)
            {
                var terminal = GameServices.TryGet<Il2CppServices.UI.ITerminalItemsService>();
                Inventory.OpenTerminal();
                yield return Wait(1f);
                foreach (var tab in new[] { "Guns", "Syringes" })
                {
                    var category = Inventory.ItemsIn(tab).FirstOrDefault()?.Data?.Category;
                    if (category != null)
                        terminal?.SetCategory(category);
                    yield return Wait(1f);
                    Shot("demo-tab-" + tab.ToLowerInvariant());
                    yield return Wait(1.5f);
                }
                Inventory.CloseTerminal();
                yield return Wait(0.5f);
                var gun = Guns.All.FirstOrDefault(g => g.Name == "Barrow-12");
                int slot = Enumerable.Range(0, Toolbar.SlotCount).Where(n => Toolbar.CanChange(n) && Toolbar.IsEmpty(n)).DefaultIfEmpty(Toolbar.SlotCount - 1).First();
                if (gun?.Item != null && Toolbar.Put(gun.Item, slot) && Toolbar.Select(slot))
                {
                    yield return Wait(1.5f);
                    Shot("demo-held");
                    yield return Wait(1.5f);
                    Toolbar.Select(0);
                }
            }

            // Blood inside: a body opened up by a rocket, held still in front of the camera.
            AbstractCreature open = null;
            foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(3f), c => open = c))
                yield return step;
            Hang(open, 1.6f);
            yield return Wait(0.5f);
            // A burst of rifle rounds into the chest and a leg, from just in front: the game's own wounds and blood.
            var chest = open.GetLimb(HumanoidNodeTagValue.Spine);
            var thigh = open.GetLimb(HumanoidNodeTagValue.LeftLeg);
            for (int i = 0; i < 12; i++)
            {
                var aim = (i % 3 == 2 && thigh != null ? thigh : chest).GetPosition() + UnityEngine.Random.insideUnitSphere * 0.06f;
                var from = aim - LocalPlayer.Forward * 0.6f;
                FruktSharedLibrary.Combat.Bullets.Launch(from, (aim - from).normalized, FruktSharedLibrary.Combat.Bullets.Caliber.Rifle);
                yield return Wait(0.08f);
            }
            yield return Wait(5f);
            Shot("demo-inside-1");
            yield return Wait(6f);
            Shot("demo-inside-2");
            yield return Wait(1.5f);
        }

        // The melee weapons, grenades and new syringes, each tried once, with what they did logged.
        private static IEnumerable Content()
        {
            Creatures.DeleteAll();
            var terminal = GameServices.TryGet<Il2CppServices.UI.ITerminalItemsService>();
            Inventory.OpenTerminal();
            yield return Wait(1f);
            foreach (var tab in new[] { "Melee", "Grenades", "Syringes" })
            {
                var category = Inventory.ItemsIn(tab).FirstOrDefault()?.Data?.Category;
                if (category != null)
                    terminal?.SetCategory(category);
                yield return Wait(1f);
                Shot("content-tab-" + tab.ToLowerInvariant());
                yield return Wait(1.5f);
            }
            Inventory.CloseTerminal();
            yield return Wait(0.5f);
            int slot = Enumerable.Range(0, Toolbar.SlotCount).Where(n => Toolbar.CanChange(n) && Toolbar.IsEmpty(n)).DefaultIfEmpty(Toolbar.SlotCount - 1).First();

            // A wound sent straight to a chest, the way the blades do it.
            {
                AbstractCreature person = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(1.8f), c => person = c))
                    yield return step;
                var chest = person.GetLimb(HumanoidNodeTagValue.Spine);
                var front = chest.GetPosition() - LocalPlayer.Forward * 0.1f;
                var down = Vector3.Cross(LocalPlayer.Forward, Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized).normalized;
                var slash = new List<(Vector3, int, float)>();
                for (int i = -5; i <= 5; i++)
                {
                    slash.Add((front + down * (i * 0.03f) + LocalPlayer.Forward * 0.03f, 6, 160f));
                    slash.Add((front + down * (i * 0.03f) + LocalPlayer.Forward * 0.09f, 4, 160f));
                }
                bool sent = Injuries.Wound(chest, slash, LocalPlayer.Forward);
                Injuries.Stab(chest, front + Vector3.up * 0.15f, LocalPlayer.Forward, 0.16f);
                yield return Wait(2f);
                Shot("content-wound-direct");
                yield return Wait(1.5f);
                Log($"Direct wound sent {sent}, chest wholeness {chest.GetWholeness():0}%");
                Creatures.DeleteAll();
                yield return Wait(0.5f);
            }

            foreach (var weapon in Melee.All.ToList())
            {
                AbstractCreature person = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(1.5f), c => person = c))
                    yield return step;
                Toolbar.Put(weapon.Item, slot);
                Toolbar.Select(slot);
                yield return Wait(1f);
                for (int i = 0; i < 3; i++)
                {
                    weapon.TryFire();
                    yield return Wait(0.12f);
                    if (i == 1)
                        Shot("content-swing-" + weapon.Name.ToLowerInvariant().Replace(' ', '-'));
                    yield return Wait(1.2f);
                }
                Log($"{weapon.Name}: {Describe(person)}, wholeness {(person.IsValid() ? person.GetLimbs().Average(l => l.GetWholeness()) : 0):0}%, " +
                    $"limbs {(person.IsValid() ? person.GetLimbCount() : 0)}");
                Shot("content-after-" + weapon.Name.ToLowerInvariant().Replace(' ', '-'));
                yield return Wait(1.5f);
                Creatures.DeleteAll();
                yield return Wait(0.5f);
            }

            if (_meleeOnly)
                yield break;
            foreach (var grenade in Grenades.All)
            {
                var targets = new List<AbstractCreature>();
                for (int i = 0; i < 3; i++)
                {
                    foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(7f) + Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized * (i - 1) * 1.2f, c => targets.Add(c)))
                        yield return step;
                }
                Toolbar.Put(grenade.Item, slot);
                Toolbar.Select(slot);
                yield return Wait(0.8f);
                grenade.TryFire();
                yield return Wait(3.6f);
                Shot("content-" + grenade.Name.ToLowerInvariant().Replace(' ', '-'));
                yield return Wait(2f);
                Log($"{grenade.Name}: " + string.Join("; ", targets.Select(Describe)));
                Creatures.DeleteAll();
                yield return Wait(0.5f);
            }
            Toolbar.Select(0);

            foreach (var kind in Syringes.All.Where(k => k.Name is "Poison Syringe" or "Blood Thinner Syringe" or "Strength Syringe"
                         or "Paralysis Syringe" or "Berserk Syringe" or "Bone Breaker Syringe"))
            {
                AbstractCreature person = null, other = null;
                foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f), c => person = c))
                    yield return step;
                if (kind.Name == "Berserk Syringe")
                {
                    foreach (var step in SpawnHuman(LocalPlayer.GetPointInFront(4f) + Vector3.Cross(Vector3.up, LocalPlayer.Forward).normalized * 1.5f, c => other = c))
                        yield return step;
                }
                Syringes.Inject(kind, person.GetLimb(HumanoidNodeTagValue.Spine) ?? person.GetRootLimb());
                yield return Wait(kind.Name == "Paralysis Syringe" ? 20f : 9f);
                Shot("content-" + kind.Name.ToLowerInvariant().Replace(' ', '-'));
                yield return Wait(1.5f);
                Log($"{kind.Name}: {Describe(person)}");
                Creatures.DeleteAll();
                Fights.StopAll();
                yield return Wait(0.5f);
            }
        }

        private static string FightStats()
            => $"thrown {Fights.PunchesThrown}, landed {Fights.PunchesLanded}, blocked {Fights.PunchesBlocked}, missed {Fights.PunchesMissed}, " +
               $"knockouts {Fights.KnockOuts}, bleeding inside {Injuries.BleedingCount}, closing/planted/circling " +
               $"{Fights.SecondsClosing:0}/{Fights.SecondsPlanted:0}/{Fights.SecondsCircling:0} s, down {Fights.SecondsDown:0} s";

        private static string Describe(AbstractCreature c)
        {
            if (c == null || !c.IsValid())
                return "gone";
            if (!c.IsLiving())
                return "lifeless" + $" mind {c.GetParameterValue<Il2CppLVA.Creatures.Parameters.CognitionLevel>() ?? -1:0}" + (c.HasPuppeteer() ? "" : " NO-PUPPETEER");
            var broken = c.GetLimbs().Where(Injuries.IsBroken).Select(l => l.GetHumanPart()?.ToString()).ToList();
            float capacity = c.GetBloodCapacity();
            return $"blood {(capacity > 0 ? c.GetBlood() / capacity * 100f : 0):0}%" + (Injuries.IsKnockedOut(c) ? " OUT" : "") + (Fights.IsDown(c) ? " lying down" : "")
                   + (broken.Count > 0 ? " broken " + string.Join("/", broken) : "") + (Fights.IsFighting(c) ? " fighting" : "")
                   + $" head {Injuries.DamageOf(c.GetLimb(HumanoidNodeTagValue.Head)):0.0}"
                   + $" mind {c.GetParameterValue<Il2CppLVA.Creatures.Parameters.CognitionLevel>() ?? -1:0} muscle {c.GetParameterValue<Il2CppLVA.Creatures.Parameters.GeneralMuscleForce>() ?? -1:0}"
                   + (c.HasPuppeteer() ? "" : " NO-PUPPETEER");
        }

        private static IEnumerable Frames(string what, float seconds)
        {
            double clothes = Clothes.SpentMs;
            int clothesFrames = Clothes.SpentFrames;
            float worst = 0f, total = 0f;
            int frames = 0;
            Timing.Clear();
            for (float end = Now() + seconds; Now() < end;)
            {
                yield return null;
                worst = Mathf.Max(worst, Time.unscaledDeltaTime);
                total += Time.unscaledDeltaTime;
                frames++;
            }
            int n = Math.Max(1, Clothes.SpentFrames - clothesFrames);
            Log($"{what}: {frames / Mathf.Max(0.001f, total):0} fps, average frame {total / Math.Max(1, frames) * 1000f:0.0} ms, " +
                $"worst {worst * 1000f:0.0} ms, clothes {(Clothes.SpentMs - clothes) / n:0.00} ms a frame");
            Log($"  by part: {Timing.Report(frames)}");
        }

        // ------------------------------------------------------------ helpers

        private static IEnumerable SpawnHuman(Vector3 position, Action<AbstractCreature> done)
        {
            AbstractCreature spawned = null;
            Creatures.SpawnHuman(position + Vector3.up * 0.1f, LocalPlayer.RotationFacingPlayer(position), c => spawned = c);
            for (float end = Now() + 10f; spawned == null && Now() < end;)
                yield return null;
            yield return Wait(1.5f);
            done(spawned);
        }

        /// <summary>Holds someone still with their hips right in the crosshair.</summary>
        private static void Hang(AbstractCreature creature, float distance)
        {
            if (creature == null || !creature.IsValid())
                return;
            creature.SetFrozen(true);
            creature.TeleportTo(LocalPlayer.CameraPosition + LocalPlayer.Forward * distance);
            Physics.SyncTransforms();
        }

        private static void Place(Rigidbody body, float distance)
        {
            body.velocity = Vector3.zero;
            body.position = LocalPlayer.CameraPosition + LocalPlayer.Forward * distance;
            body.transform.position = body.position;
            Physics.SyncTransforms();
        }

        /// <summary>How much of the body is gone, added up over the limbs (0 for someone untouched).</summary>
        private static float Hurt(AbstractCreature creature)
        {
            if (creature == null || !creature.IsValid())
                return 0f;
            return creature.GetLimbs().Sum(l => 1f - l.GetWholeness());
        }

        private static void Click(string name) => FruktLog.Msg($"[SelfTest] CLICK {name} 0.5000 0.5000");

        private static void Shot(string name) => FruktLog.Msg("[SelfTest] SCREENSHOT " + name);

        /// <summary>A screenshot, with time for the watcher to take it before anything changes.</summary>
        private static IEnumerator ShotAndWait(string name)
        {
            Shot(name);
            return Wait(1.5f);
        }

        private static float Now() => Time.realtimeSinceStartup;

        private static IEnumerator Wait(float seconds)
        {
            for (float end = Now() + seconds; Now() < end;)
                yield return null;
        }

        private static void Check(string name, bool ok, string detail = null)
        {
            if (ok)
                _passed++;
            else
                _failed++;
            string line = $"{(ok ? "PASS" : "FAIL")}  {name}{(string.IsNullOrEmpty(detail) ? "" : "  ->  " + detail)}";
            Report.Add(line);
            if (ok)
                Log(line);
            else
                FruktLog.Warning("[Bunch-A-Stuff] [SelfTest] " + line);
        }

        private static void Log(string text) => FruktLog.Msg("[Bunch-A-Stuff] [SelfTest] " + text);

        private static void Finish()
        {
            foreach (var thing in Spawned)
            {
                if (thing.Exists())
                    Object.Destroy(thing);
            }
            Spawned.Clear();
            File.WriteAllLines(LogPath, new[] { $"Bunch-A-Stuff! {Main.Version} self-test  {DateTime.Now:yyyy-MM-dd HH:mm:ss}", $"Passed: {_passed}  Failed: {_failed}", "" }.Concat(Report));
            FruktLog.Msg($"[SelfTest] Done: {_passed} passed, {_failed} failed");
            if (_quit)
                Scheduler.After(2f, Application.Quit);
        }
    }
}
