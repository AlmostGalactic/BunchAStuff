using System;
using System.Collections.Generic;
using System.Linq;
using FruktSharedLibrary.Combat;
using FruktSharedLibrary.Controls;
using FruktSharedLibrary.Core;
using FruktSharedLibrary.Entities;
using FruktSharedLibrary.Gameplay;
using FruktSharedLibrary.Interop;
using FruktSharedLibrary.UI;
using FruktSharedLibrary.Utilities;
using Il2CppInfrastructure.Project.AssetsHandlers.SFX;
using Il2CppLVA.Creatures;
using Il2CppLVA.Limbs;
using Il2CppPlayer.Appearances.God;
using Il2CppPlayer.GeneralInput;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace BunchAStuff
{
    /// <summary>
    /// A car, under Vehicles in the terminal. Put one down, look at it and press the car key (F) to get in: W and S
    /// drive and brake, A and D steer, Space is the handbrake, R puts it back on its wheels. It weighs what a real
    /// car does, and everything it does to people is the physics of a tonne and a bit hitting them: the mod only
    /// adds the bruises and broken bones a hit that hard would leave.
    /// </summary>
    internal static class Cars
    {
        // ------------------------------------------------------------ tuning (metres, kilograms, seconds)

        private const float Mass = 1300f;
        private const float VoxelScale = 5f;                  // the model's voxels are 5 cm
        private const float WheelRadius = 0.35f;
        private const float SpringTravel = 0.3f;              // rest-to-full length of each spring
        private const float SpringSag = 0.12f;                // how far the springs sink under the car's weight
        private const float DamperRatio = 0.35f;
        private const float EngineForce = 9000f;              // at the road, all four wheels together, from standstill
        private const float TopSpeed = 33f;                   // about 120 km/h
        private const float ReverseSpeed = 9f;
        private const float BrakeForce = 14000f;
        private const float Grip = 1.15f;                     // tyre friction against the load on it
        private const float HandbrakeGrip = 0.35f;            // rear grip with the handbrake on: it slides
        private const float RollingDrag = 120f;
        private const float AirDrag = 0.45f;
        private const float MaxSteer = 34f, MaxSteerFast = 9f;
        private const float EnterRange = 4.5f;

        // Where the wheels sit on the car, in the root's space: x across, z along.
        private static readonly Vector3[] WheelMounts =
        {
            new(-0.78f, 0.45f, 1.38f), new(0.78f, 0.45f, 1.38f),   // front left, front right
            new(-0.78f, 0.45f, -1.33f), new(0.78f, 0.45f, -1.33f), // rear left, rear right
        };

        private sealed class Car
        {
            internal GameObject Root;
            internal Rigidbody Body;
            internal Transform[] Wheels = new Transform[4];
            internal Collider[] Colliders;
            internal readonly float[] LastLength = { -1f, -1f, -1f, -1f };
            internal readonly float[] Spin = new float[4];
            internal readonly bool[] Grounded = new bool[4];
            internal float Steer;
            internal readonly Dictionary<IntPtr, float> LastHurt = new();
        }

        private static readonly List<Car> All = new();
        private static readonly RaycastHit[] Hits = new RaycastHit[16];
        private static readonly Collider[] Touching = new Collider[64];
        private static Car _driving;
        private static ModProp _prop;
        private static float _lastYaw;
        private static Collider[] _playerColliders = new Collider[0];
        private static float _throttle, _steerInput;
        private static bool _handbrake;

        internal static bool Driving => _driving != null;

        // ------------------------------------------------------------ setup

        internal static void Create()
        {
            Inventory.AddCategory("Vehicles");
            _prop = Inventory.AddProp("Car", Model());
            _prop.WithCategory("Vehicles");
            _prop.WithDescription("A red hatchback. Look at it and press F to get in. W/S drive, A/D steer, Space handbrake, R flips it back over, F gets out.")
                .WithCard("Weight", "1300 kg")
                .WithCard("Top speed", "120 km/h");
            _prop.OnPlaced(Track);
            PatchMovement();
        }

        private static void Track(GameObject copy)
        {
            var body = copy.GetComponent<Rigidbody>();
            if (body == null)
                return;
            var car = new Car { Root = copy, Body = body };
            body.mass = Mass;
            body.centerOfMass = new Vector3(0f, 0.35f, 0.05f);
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.maxAngularVelocity = 12f;
            for (int i = 0; i < 4; i++)
                car.Wheels[i] = copy.transform.Find("Wheel " + i);
            car.Colliders = copy.GetComponentsInChildren<Collider>().ToArray();
            All.Add(car);
        }

        // ------------------------------------------------------------ every frame

        internal static void Update()
        {
            All.RemoveAll(c => !c.Root.Exists());
            if (_driving != null && !_driving.Root.Exists())
                GetOut();
            if (All.Count == 0 || !GameState.InSandbox)
                return;

            if (Settings.CarKey?.WasPressed() == true && !ModMenu.IsOpen)
            {
                if (_driving != null)
                    GetOut();
                else
                    TryGetIn();
            }

            if (_driving == null)
            {
                _throttle = _steerInput = 0f;
                _handbrake = false;
                return;
            }
            float forward = (FruktInput.GetKey(Key.W) ? 1f : 0f) - (FruktInput.GetKey(Key.S) ? 1f : 0f);
            float side = (FruktInput.GetKey(Key.D) ? 1f : 0f) - (FruktInput.GetKey(Key.A) ? 1f : 0f);
            _throttle = forward;
            _steerInput = Mathf.MoveTowards(_steerInput, side, Time.deltaTime * (side == 0f ? 4f : 2.5f));
            _handbrake = FruktInput.GetKey(Key.Space);
            if (FruktInput.GetKeyDown(Key.R))
                Flip(_driving);

            foreach (var car in All)
                SpinWheels(car);
        }

        /// <summary>Keeps the player in their seat: the camera rides behind the car and turns with it.</summary>
        internal static void LateUpdate()
        {
            if (_driving == null || !_driving.Root.Exists())
                return;
            var t = _driving.Root.transform;
            var flatForward = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.01f)
                flatForward = Vector3.ProjectOnPlane(t.up, Vector3.up);
            flatForward.Normalize();
            LocalPlayer.Teleport(t.position + Vector3.up * 1.6f - flatForward * 5.5f);

            // Turn the view with the car, so steering doesn't leave the player looking sideways.
            float yaw = Mathf.Atan2(flatForward.x, flatForward.z) * Mathf.Rad2Deg;
            float delta = Mathf.DeltaAngle(_lastYaw, yaw);
            _lastYaw = yaw;
            try
            {
                var panTilt = LocalPlayer.CameraService?.PanTilt;
                if (panTilt != null && Mathf.Abs(delta) < 45f)
                {
                    var pan = panTilt.PanAxis;
                    pan.Value += delta;
                    panTilt.PanAxis = pan;
                }
            }
            catch (Exception e)
            {
                FruktLog.Debug("Car camera turn failed: " + e.Message);
            }
        }

        internal static void FixedUpdate()
        {
            foreach (var car in All)
            {
                if (!car.Root.Exists() || car.Body.isKinematic)
                    continue;
                bool mine = car == _driving;
                Drive(car, mine ? _throttle : 0f, mine ? _steerInput : 0f, mine ? _handbrake : !mine);
                HurtWhatItHits(car);
            }
        }

        // ------------------------------------------------------------ physics

        private static void Drive(Car car, float throttle, float steerInput, bool handbrake)
        {
            var body = car.Body;
            var t = car.Root.transform;
            float dt = Time.fixedDeltaTime;
            float gravity = Physics.gravity.magnitude;
            float stiffness = Mass * gravity / 4f / SpringSag;
            float damping = DamperRatio * 2f * Mathf.Sqrt(stiffness * Mass / 4f);
            float rayLength = SpringTravel + WheelRadius;
            float speed = Vector3.Dot(body.velocity, t.forward);
            float steerLimit = Mathf.Lerp(MaxSteer, MaxSteerFast, Mathf.Abs(speed) / TopSpeed);
            car.Steer = steerInput * steerLimit;

            int grounded = 0;
            for (int i = 0; i < 4; i++)
                if (car.Grounded[i])
                    grounded++;

            for (int i = 0; i < 4; i++)
            {
                var origin = t.TransformPoint(WheelMounts[i]);
                var down = -t.up;
                bool front = i < 2;
                car.Grounded[i] = CastWheel(car, origin, down, rayLength, out var hit);
                if (!car.Grounded[i])
                {
                    car.LastLength[i] = -1f;
                    continue;
                }

                // Spring and damper along the car's up.
                float length = hit.distance - WheelRadius;
                float last = car.LastLength[i] < 0f ? length : car.LastLength[i];
                car.LastLength[i] = length;
                float compression = SpringTravel - length;
                float springSpeed = (last - length) / dt;
                float load = Mathf.Max(0f, stiffness * compression + damping * springSpeed);
                var up = t.up;
                body.AddForceAtPosition(up * load, hit.point);
                // Whatever the wheel is on gets pushed down just as hard: this is how being run over hurts.
                if (hit.rigidbody != null && hit.rigidbody != body && !hit.rigidbody.isKinematic)
                    hit.rigidbody.AddForceAtPosition(-up * load, hit.point);

                // Tyre forces in the ground's plane.
                var wheelRotation = front ? Quaternion.AngleAxis(car.Steer, up) : Quaternion.identity;
                var wheelForward = Vector3.ProjectOnPlane(wheelRotation * t.forward, hit.normal).normalized;
                var wheelRight = Vector3.Cross(hit.normal, wheelForward).normalized;
                var velocity = body.GetPointVelocity(hit.point);
                if (hit.rigidbody != null)
                    velocity -= hit.rigidbody.GetPointVelocity(hit.point);
                float along = Vector3.Dot(velocity, wheelForward);
                float across = Vector3.Dot(velocity, wheelRight);

                float drive = 0f;
                if (throttle > 0f)
                    drive = along < -0.5f ? BrakeForce : EngineForce * Mathf.Clamp01(1f - along / TopSpeed);
                else if (throttle < 0f)
                    drive = along > 0.5f ? -BrakeForce : -EngineForce * 0.6f * Mathf.Clamp01(1f + along / ReverseSpeed);
                drive /= Mathf.Max(1, grounded);
                if (handbrake && !front)
                    drive = -Mathf.Sign(along) * Mathf.Min(Mathf.Abs(along) * Mass / 4f / dt, BrakeForce * 0.5f);
                drive -= along * RollingDrag;

                // Sideways: cancel the slide this step, as far as the tyre's grip allows.
                float lateral = -across * (Mass / 4f) / dt;
                float grip = (handbrake && !front ? HandbrakeGrip : Grip) * load;
                var force = wheelForward * drive + wheelRight * lateral;
                if (force.magnitude > grip)
                    force = force.normalized * grip;
                body.AddForceAtPosition(force, hit.point);

                if (car.Wheels[i] != null)
                {
                    car.Wheels[i].position = origin + down * length;
                    car.Spin[i] += along / WheelRadius * Mathf.Rad2Deg * dt * (handbrake && !front ? 0f : 1f);
                }
            }

            // Air drag, so it tops out and coasts down rather than rolling for ever.
            var v = body.velocity;
            body.AddForce(-v * v.magnitude * AirDrag);
        }

        private static bool CastWheel(Car car, Vector3 origin, Vector3 direction, float length, out RaycastHit best)
        {
            best = default;
            int count = Physics.RaycastNonAlloc(origin, direction, Hits, length, Layers.Gameplay, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var hit = Hits[i];
                if (hit.collider == null || hit.rigidbody == car.Body || IsPlayer(hit.collider))
                    continue;
                if (hit.distance < nearest)
                {
                    nearest = hit.distance;
                    best = hit;
                    found = true;
                }
            }
            return found;
        }

        private static void SpinWheels(Car car)
        {
            var t = car.Root.transform;
            for (int i = 0; i < 4; i++)
            {
                var wheel = car.Wheels[i];
                if (wheel == null)
                    continue;
                if (!car.Grounded[i])
                    wheel.position = Vector3.Lerp(wheel.position, t.TransformPoint(WheelMounts[i]) - t.up * SpringTravel, Time.deltaTime * 10f);
                float steer = i < 2 ? car.Steer : 0f;
                wheel.rotation = t.rotation * Quaternion.Euler(0f, steer, 0f) * Quaternion.Euler(car.Spin[i], 0f, 0f);
            }
        }

        private static void Flip(Car car)
        {
            var t = car.Root.transform;
            if (Vector3.Dot(t.up, Vector3.up) > 0.6f)
                return;
            var forward = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f)
                forward = Vector3.forward;
            car.Body.velocity = Vector3.zero;
            car.Body.angularVelocity = Vector3.zero;
            car.Body.position = t.position + Vector3.up * 1.2f;
            car.Body.rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        // ------------------------------------------------------------ people it hits

        // The car's physics already shoves people as hard as a car would. This only marks them for it: bruises where
        // they were struck, and broken bones, knock-outs and open wounds from the harder hits.
        private static void HurtWhatItHits(Car car)
        {
            var body = car.Body;
            if (body.velocity.sqrMagnitude < 9f)
                return;
            var t = car.Root.transform;
            int count = Physics.OverlapBoxNonAlloc(t.TransformPoint(new Vector3(0f, 0.75f, 0f)), new Vector3(1.05f, 0.75f, 2.25f),
                Touching, t.rotation, Layers.Puppet, QueryTriggerInteraction.Ignore);
            float now = Time.time;
            for (int i = 0; i < count; i++)
            {
                var collider = Touching[i];
                var limb = Creatures.LimbFromCollider(collider);
                var creature = limb?.GetCreature();
                if (creature == null)
                    continue;
                if (car.LastHurt.TryGetValue(limb.Pointer, out var last) && now - last < 0.5f)
                    continue;
                var limbBody = limb.GetRigidbody();
                var point = collider.ClosestPoint(body.worldCenterOfMass);
                var closing = body.GetPointVelocity(point) - (limbBody.Exists() ? limbBody.velocity : Vector3.zero);
                var away = point - body.worldCenterOfMass;
                float speed = Vector3.Dot(closing, away.normalized);
                if (speed < 3f)
                    continue;
                car.LastHurt[limb.Pointer] = now;
                Struck(limb, creature, collider, point, closing.normalized, speed, car == _driving);
            }
            if (car.LastHurt.Count > 200)
                car.LastHurt.Clear();
        }

        private static void Struck(AbstractLimb limb, AbstractCreature creature, Collider collider, Vector3 point, Vector3 direction,
            float speed, bool driving)
        {
            float force = Mathf.Clamp(speed / 9f, 0.2f, 3f);
            Bruises.Add(limb, point, -direction, Mathf.Clamp01(speed / 10f));
            Injuries.Hit(limb, point, direction, force);
            if (speed > 9f && Injuries.Breakable(limb) && Random.value < Mathf.InverseLerp(9f, 20f, speed))
                Injuries.BreakNow(limb);
            if (speed > 8f && creature.IsLiving() && Random.value < Mathf.InverseLerp(8f, 18f, speed))
                Injuries.KnockOut(creature, Random.Range(4f, 6f) + speed * 0.3f);
            if (speed > 15f)
            {
                Injuries.Wound(limb, point + direction * 0.03f, Mathf.RoundToInt(Mathf.Lerp(2f, 5f, Mathf.InverseLerp(15f, 30f, speed))),
                    speed * 3f, direction, collider);
                limb.AddBleeding(Mathf.InverseLerp(15f, 30f, speed));
            }
            Sounds.Play(speed > 12f ? ImpactSFXType.FallDamageHardOrganic : ImpactSFXType.FallDamageLightOrganic, point, Mathf.Clamp01(speed / 12f));
            if (driving)
                LocalPlayer.ShakeCamera(Mathf.Clamp(speed / 25f, 0.1f, 0.8f));
        }

        // ------------------------------------------------------------ getting in and out

        private static void TryGetIn()
        {
            Car pick = null;
            if (LocalPlayer.Raycast(out var hit, EnterRange + 3f))
                pick = All.Find(c => c.Body == hit.rigidbody);
            if (pick == null)
            {
                float nearest = EnterRange;
                foreach (var car in All)
                {
                    float d = Vector3.Distance(car.Root.transform.position, LocalPlayer.Position);
                    if (d < nearest)
                    {
                        nearest = d;
                        pick = car;
                    }
                }
            }
            if (pick == null)
                return;
            _driving = pick;
            _lastYaw = Mathf.Atan2(pick.Root.transform.forward.x, pick.Root.transform.forward.z) * Mathf.Rad2Deg;
            IgnorePlayer(pick, true);
            Notifications.Show("W/S drive · A/D steer · Space handbrake · R flip · F get out", 4f);
        }

        private static void GetOut()
        {
            var car = _driving;
            _driving = null;
            if (car == null || !car.Root.Exists())
                return;
            var t = car.Root.transform;
            var side = Vector3.ProjectOnPlane(-t.right, Vector3.up).normalized;
            LocalPlayer.Teleport(t.position + side * 2.2f + Vector3.up * 1.2f);
            IgnorePlayer(car, false);
        }

        // The player's own body would bump the car it's riding behind, so the two ignore each other while driving.
        private static void IgnorePlayer(Car car, bool ignore)
        {
            if (ignore)
            {
                var appearance = GameServices.FindObject<GodPlayerAppearance>();
                _playerColliders = appearance.Exists() ? appearance.GetComponentsInChildren<Collider>().ToArray() : new Collider[0];
            }
            foreach (var mine in _playerColliders)
            foreach (var part in car.Colliders)
            {
                if (mine != null && part != null)
                    Physics.IgnoreCollision(mine, part, ignore);
            }
        }

        private static bool IsPlayer(Collider collider)
        {
            foreach (var mine in _playerColliders)
                if (mine != null && mine.Pointer == collider.Pointer)
                    return true;
            return false;
        }

        // While driving, WASD is the car's, not the player's.
        private static void PatchMovement()
        {
            var harmony = new HarmonyLib.Harmony("BunchAStuff.Cars");
            try
            {
                harmony.Patch(HarmonyLib.AccessTools.PropertyGetter(typeof(GameplayMoveInputService), nameof(GameplayMoveInputService.HorizontalMoveAxis)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(Cars), nameof(NoWalking)));
                harmony.Patch(HarmonyLib.AccessTools.PropertyGetter(typeof(GameplayMoveInputService), nameof(GameplayMoveInputService.VerticalMoveAxis)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(Cars), nameof(NoFlying)));
            }
            catch (Exception e)
            {
                FruktLog.Warning("Cars: couldn't take over the movement keys: " + e.Message);
            }
        }

        private static void NoWalking(ref Vector2 __result)
        {
            if (_driving != null)
                __result = Vector2.zero;
        }

        private static void NoFlying(ref float __result)
        {
            if (_driving != null)
                __result = 0f;
        }

        internal static void Reset()
        {
            if (_driving != null)
                GetOut();
            All.Clear();
        }

        // ------------------------------------------------------------ the model

        private static GameObject Model()
        {
            var root = new GameObject("Car");
            root.SetActive(false);
            Object.DontDestroyOnLoad(root);
            var body = root.AddComponent<Rigidbody>();
            body.mass = Mass;
            body.interpolation = RigidbodyInterpolation.Interpolate;

            var model = new GameObject("Model");
            model.transform.SetParent(root.transform, false);
            model.transform.localScale = Vector3.one * VoxelScale;
            var shell = CarModels.Body().Build("Car Body");
            shell.transform.SetParent(model.transform, false);
            shell.SetActive(true);

            for (int i = 0; i < 4; i++)
            {
                var holder = new GameObject("Wheel " + i);
                holder.transform.SetParent(root.transform, false);
                holder.transform.localPosition = WheelMounts[i] - Vector3.up * (SpringTravel - SpringSag);
                var wheel = CarModels.Wheel().Build("Car Wheel");
                wheel.transform.SetParent(holder.transform, false);
                wheel.transform.localScale = Vector3.one * VoxelScale;
                wheel.transform.localRotation = i % 2 == 0 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
                wheel.SetActive(true);
            }

            // Lower body, cabin, bumpers: boxes that follow the shape (in metres, the root's space).
            AddBox(root, new Vector3(0f, 0.5f, 0f), new Vector3(1.85f, 0.55f, 4.2f));
            AddBox(root, new Vector3(0f, 1.08f, -0.1f), new Vector3(1.65f, 0.62f, 2.0f));
            return root;
        }

        private static void AddBox(GameObject root, Vector3 center, Vector3 size)
        {
            var box = root.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
        }
    }

    /// <summary>The car's voxel models, 5 cm to a voxel once scaled: x across, y up, z forward.</summary>
    internal static class CarModels
    {
        private static Color C(int rgb) => Voxels.Hex(rgb);

        internal static Voxels Body()
        {
            var v = new Voxels()
                .Key('R', C(0xb3141b)).Key('r', C(0x8a0f14)).Key('K', C(0x1b1c1e)).Key('G', C(0x2a3a48)).Key('g', C(0x3d5466))
                .Key('S', C(0xa8adb3)).Key('L', C(0xfff6d8), glow: true).Key('T', C(0xe0161c), glow: true).Key('O', C(0xff9a1a), glow: true)
                .Key('P', C(0xe9e4d6));
            // Voxel y 0 is 0.2 m off the ground plane of the root (the model sits on the root's origin), z -42..42.
            v.Box(0, 18, 4, 9, -42, 42, 'R');                 // lower body
            v.Box(0, 18, 10, 14, -40, 40, 'R');               // shoulders
            v.Box(0, 17, 15, 15, -38, 22, 'R');               // hood and boot line
            v.Paint(0, 18, 9, 9, -42, 42, 'r');               // crease along the side
            v.Box(0, 18, 3, 3, -40, 40, 'K');                 // sills and underside
            // Cabin: glass all round, pillars and roof in the body colour.
            for (int y = 16; y <= 26; y++)
            {
                float lean = (y - 16) / 10f;
                int front = 18 - (int)(lean * 9f);           // the windscreen leans back
                int back = -20 + (int)(lean * 5f);
                int side = 16 - (int)(lean * 2f);
                v.Box(0, side, y, y, back, front, 'G');
            }
            v.Box(0, 14, 27, 27, -15, 9, 'R');                // roof
            v.Paint(0, 14, 16, 26, -1, 0, 'R');               // B pillar
            for (int y = 16; y <= 26; y++)
            {
                float lean = (y - 16) / 10f;
                int front = 18 - (int)(lean * 9f), back = -20 + (int)(lean * 5f), side = 16 - (int)(lean * 2f);
                v.Paint(side, side, y, y, front - 1, front, 'R'); // A pillar
                v.Paint(side, side, y, y, back, back + 1, 'R');   // C pillar
                v.Paint(0, side - 1, y, y, front, front, 'g');    // windscreen shine
            }
            // Wheel arches.
            foreach (int z in new[] { 28, -27 })
                for (int y = 0; y <= 14; y++)
                for (int dz = -10; dz <= 10; dz++)
                    if ((y - 5) * (y - 5) + dz * dz <= 81)
                        v.Carve(13, 18, y, y, z + dz, z + dz);
            // Front: grille, headlights, indicators, bumper; back: tail lights, plate, bumper.
            v.Box(0, 9, 7, 10, 43, 43, 'K');
            v.Box(11, 16, 11, 13, 42, 42, 'L').Box(17, 17, 11, 12, 41, 42, 'O');
            v.Box(0, 18, 4, 5, 43, 44, 'S');
            v.Box(12, 17, 11, 13, -42, -42, 'T');
            v.Box(0, 5, 7, 9, -43, -43, 'P');
            v.Box(0, 18, 4, 5, -44, -43, 'S');
            v.Box(17, 19, 18, 19, 12, 14, 'R');               // wing mirror
            v.Box(16, 18, 12, 12, 4, 7, 'S');                 // door handle
            v.MirrorX();
            return v;
        }

        internal static Voxels Wheel()
        {
            // Built facing +x (the outside of a right-hand wheel), centred on the axle.
            var v = new Voxels().Key('K', C(0x1a1a1a)).Key('k', C(0x2b2b2b)).Key('S', C(0xb9bec4)).Key('s', C(0x7d8288));
            v.Disc(-2, 2, 0, 0, 7f, 'K');
            v.Disc(-2, 2, 0, 0, 6f, 'k');
            v.Disc(-1, 2, 0, 0, 4.4f, 's');
            v.Disc(2, 2, 0, 0, 4.4f, 'S');
            v.Disc(3, 3, 0, 0, 1.2f, 's');
            for (int i = 0; i < 5; i++)
            {
                float a = i * Mathf.PI * 2f / 5f;
                v.Clear(2, Mathf.RoundToInt(Mathf.Cos(a) * 3f), Mathf.RoundToInt(Mathf.Sin(a) * 3f));
            }
            return v;
        }
    }
}
