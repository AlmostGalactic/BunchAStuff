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
    /// drive and brake, A and D steer, Space is the handbrake, R puts it back on its wheels. It runs on Unity's own
    /// vehicle physics (wheel colliders with springs, dampers and tyre grip) and weighs what a real car does, so
    /// everything it does to people is a tonne and a bit hitting them: the mod only adds the bruises and broken bones
    /// a hit that hard leaves.
    /// </summary>
    internal static class Cars
    {
        // ------------------------------------------------------------ tuning (metres, kilograms, newton-metres)

        private const float Mass = 1300f;
        private const float VoxelScale = 4f;                  // the model's voxels are 4 cm (Voxels.Size is 1 cm)
        private const float WheelRadius = 0.335f;
        private const float Sag = 0.08f;                      // how far each spring sinks under the car's weight
        private const float Bump = 0.13f;                     // travel from rest up to the bump stop
        private const float Droop = 0.12f;                    // travel from rest down to hanging free
        private const float DampingRatio = 0.32f;
        private const float DriveForce = 6800f;               // at the rear tyres together, from standstill
        private const float BrakeForce = 11000f;              // all four tyres together
        private const float TopSpeed = 38f;                   // about 135 km/h
        private const float ReverseSpeed = 9f;
        private const float Grip = 1.05f;                     // tyre friction: force per unit of load
        private const float HandbrakeGrip = 0.45f;            // the rear tyres with the handbrake on: they slide
        private const float RollingDrag = 60f;
        private const float AirDrag = 0.42f;                  // ½ ρ Cd A for a hatchback
        private const float MaxSteer = 35f, MaxSteerFast = 8f;
        private const float AntiRoll = 16000f;
        private const float EnterRange = 5f;

        // Wheel centres at rest, in the car's space (y up from the ground, z forward): front left, front right,
        // rear left, rear right.
        private static readonly Vector3[] Axles =
        {
            new(-0.76f, 0.32f, 1.28f), new(0.76f, 0.32f, 1.28f),
            new(-0.76f, 0.32f, -1.32f), new(0.76f, 0.32f, -1.32f),
        };

        private sealed class Car
        {
            internal GameObject Root;
            internal Rigidbody Body;
            internal readonly Transform[] Models = new Transform[4];
            internal Collider[] Colliders;
            internal float Steer;
            internal readonly float[] Length = { float.NaN, float.NaN, float.NaN, float.NaN };  // mount to wheel centre
            internal readonly float[] Spin = new float[4];
            internal readonly bool[] Grounded = new bool[4];
            internal readonly Dictionary<IntPtr, float> LastHurt = new();
            internal int GroundedCount => Grounded.Count(g => g);
        }

        // Each spring hangs from a mount this far above the wheel centre at rest.
        private const float MountHeight = 0.3f;
        // Game-side arrays: a plain C# array handed to a NonAlloc query is copied, and the results land in the copy.
        private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> Hits = new(16);

        private static readonly List<Car> All = new();
        private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider> Touching = new(64);
        private static Car _driving;
        private static ModProp _prop;
        private static float _lastYaw, _nextLog;
        private static Collider[] _playerColliders = new Collider[0];
        private static float _throttle, _steerInput;
        private static bool _handbrake;

        internal static bool Driving => _driving != null;

        // ------------------------------------------------------------ for the self-test

        /// <summary>Holds the throttle at this (the self-test's foot on the pedal); NaN to use the keys.</summary>
        internal static float TestThrottle = float.NaN;

        internal static GameObject Place(Vector3 position, Quaternion rotation) => _prop.Place(position, rotation);

        internal static void GetIn(GameObject copy)
        {
            var car = All.Find(c => c.Root.Pointer == copy.Pointer);
            if (car == null)
                return;
            _driving = car;
            _lastYaw = Mathf.Atan2(copy.transform.forward.x, copy.transform.forward.z) * Mathf.Rad2Deg;
            IgnorePlayer(car, true);
        }

        internal static (float Speed, int Grounded, float Height) State(GameObject copy)
        {
            var car = All.Find(c => c.Root.Pointer == copy.Pointer);
            if (car == null)
                return (0f, 0, 0f);
            // The ground under the car's middle (the ray starts inside the car, so its own body is skipped).
            float height = CastWheel(car, copy.transform.TransformPoint(Vector3.up * 0.6f), Vector3.down, 5f, out var ground)
                ? copy.transform.position.y - ground.point.y : float.NaN;
            return (car.Body.velocity.magnitude, car.GroundedCount, height);
        }

        // ------------------------------------------------------------ setup

        internal static void Create()
        {
            Inventory.AddCategory("Vehicles");
            _prop = Inventory.AddProp("Car", Model());
            _prop.WithCategory("Vehicles");
            _prop.WithDescription("A red hatchback. Look at it and press F to get in. W/S drive, A/D steer, Space handbrake, R flips it back over, F gets out.")
                .WithCard("Weight", "1300 kg")
                .WithCard("Top speed", "135 km/h");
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
            body.isKinematic = false;
            body.useGravity = true;
            body.centerOfMass = new Vector3(0f, 0.45f, 0.05f);
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.maxAngularVelocity = 10f;
            for (int i = 0; i < 4; i++)
                car.Models[i] = copy.transform.Find("Wheel " + i);
            car.Colliders = copy.GetComponentsInChildren<Collider>().ToArray();
            All.Add(car);
            FruktLog.Debug($"Car placed at {copy.transform.position}, layer {copy.layer}, kinematic {body.isKinematic}, ground mask {Ground}");
        }

        // What the tyres stand on: everything solid except the player and the animation rigs (people's ragdolls
        // count, so the wheels go over them).
        private static int Ground => Physics.AllLayers & ~Layers.Puppeteer & ~(1 << 2);

        // ------------------------------------------------------------ every frame

        internal static void Update()
        {
            All.RemoveAll(c => !c.Root.Exists());
            if (_driving != null && !_driving.Root.Exists())
                GetOut();
            if (All.Count == 0 || !GameState.InSandbox)
                return;

            if (Settings.CarKey?.WasPressed() == true && !ModMenu.IsOpen && !Inventory.TerminalOpen)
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
            }
            else
            {
                float forward = (FruktInput.GetKey(Key.W) ? 1f : 0f) - (FruktInput.GetKey(Key.S) ? 1f : 0f);
                if (!float.IsNaN(TestThrottle))
                    forward = TestThrottle;
                float side = (FruktInput.GetKey(Key.D) ? 1f : 0f) - (FruktInput.GetKey(Key.A) ? 1f : 0f);
                _throttle = forward;
                _steerInput = Mathf.MoveTowards(_steerInput, side, Time.deltaTime * (side == 0f ? 5f : 3f));
                _handbrake = FruktInput.GetKey(Key.Space);
                if (FruktInput.GetKeyDown(Key.R))
                    Flip(_driving);
                if (Time.unscaledTime >= _nextLog)
                {
                    _nextLog = Time.unscaledTime + 3f;
                    FruktLog.Debug($"Car: {_driving.Body.velocity.magnitude * 3.6f:0} km/h, {_driving.GroundedCount}/4 wheels down, springs "
                                   + string.Join(" ", _driving.Length.Select(l => l.ToString("0.00"))) + $", at {_driving.Root.transform.position}");
                }
            }

            foreach (var car in All)
                PlaceWheelModels(car);
        }

        /// <summary>Keeps the player with the car: the view rides behind it and turns with it.</summary>
        internal static void LateUpdate()
        {
            if (_driving == null || !_driving.Root.Exists())
                return;
            var t = _driving.Root.transform;
            var flatForward = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.01f)
                flatForward = Vector3.ProjectOnPlane(t.up, Vector3.up);
            flatForward.Normalize();
            LocalPlayer.Teleport(t.position + Vector3.up * 2.1f - flatForward * 6f);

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
                Drive(car, mine ? _throttle : 0f, mine ? _steerInput : 0f, mine && _handbrake, parked: !mine);
                HurtWhatItHits(car);
            }
        }

        // ------------------------------------------------------------ driving

        // Each wheel is a spring and damper hanging from the body, with a tyre where it meets the ground (the same
        // model as Unity's wheel colliders, which this game's build leaves out). The tyre pushes the car along,
        // brakes it and stops it sliding sideways, but never harder than its grip on the load it carries, so it
        // slides when pushed past that. Everything it does to the ground it also does back to whatever is under it.
        private static void Drive(Car car, float throttle, float steerInput, bool handbrake, bool parked)
        {
            var body = car.Body;
            var t = car.Root.transform;
            var up = t.up;
            float dt = Time.fixedDeltaTime;
            float stiffness = Mass * Physics.gravity.magnitude / 4f / Sag;
            float damping = DampingRatio * 2f * Mathf.Sqrt(stiffness * Mass / 4f);
            float free = MountHeight + Droop, bumpStop = MountHeight - Bump;
            float speed = Vector3.Dot(body.velocity, t.forward);
            car.Steer = steerInput * Mathf.Lerp(MaxSteer, MaxSteerFast, Mathf.Clamp01(Mathf.Abs(speed) / 30f));

            // What the pedals ask for: engine force at the rear tyres, and how hard (0 to 1) the brakes are on.
            float drive = 0f, brake = 0f;
            if (parked)
                brake = 1f;
            else if (throttle > 0f)
            {
                if (speed < -0.5f)
                    brake = 1f;
                else
                    drive = DriveForce * Mathf.Clamp01(1f - speed / TopSpeed);
            }
            else if (throttle < 0f)
            {
                if (speed > 0.5f)
                    brake = 1f;
                else
                    drive = -DriveForce * 0.6f * Mathf.Clamp01(1f + speed / ReverseSpeed);
            }

            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                var mount = t.TransformPoint(Axles[i] + Vector3.up * MountHeight);
                car.Grounded[i] = CastWheel(car, mount, -up, free + WheelRadius, out var hit);
                if (!car.Grounded[i])
                {
                    car.Length[i] = free;
                    continue;
                }

                // The spring and damper.
                float length = hit.distance - WheelRadius;
                float last = float.IsNaN(car.Length[i]) ? length : car.Length[i];
                car.Length[i] = length;
                float closing = (last - length) / dt;
                float load = stiffness * (MountHeight + Sag - length) + damping * closing;
                if (length < bumpStop)
                    load += (bumpStop - length) * stiffness * 10f;     // the bump stop: much stiffer
                load = Mathf.Max(0f, load);
                var centre = mount - up * length;
                body.AddForceAtPosition(up * load, centre);
                var under = hit.rigidbody;
                bool pushUnder = under != null && under.Pointer != body.Pointer && !under.isKinematic;
                if (pushUnder)
                    under.AddForceAtPosition(-up * load, hit.point);

                // The tyre.
                var heading = front ? Quaternion.AngleAxis(car.Steer, up) * t.forward : t.forward;
                var wheelForward = Vector3.ProjectOnPlane(heading, hit.normal).normalized;
                var wheelRight = Vector3.Cross(hit.normal, wheelForward).normalized;
                var velocity = body.GetPointVelocity(hit.point);
                if (pushUnder)
                    velocity -= under.GetPointVelocity(hit.point);
                float along = Vector3.Dot(velocity, wheelForward);
                float across = Vector3.Dot(velocity, wheelRight);
                bool locked = handbrake && !front;
                float grip = (locked ? HandbrakeGrip : Grip) * load;
                float share = Mass / 4f / dt;                          // force that stops this corner in one step

                float push = front ? 0f : drive * 0.5f;
                if (locked)
                    push = -along * share;                             // the tyre doesn't turn: it scrubs
                else if (brake > 0f)
                    push += Mathf.Clamp(-along * share, -1f, 1f) * BrakeForce * (front ? 0.3f : 0.2f) * brake;
                push -= along * RollingDrag;
                float side = -across * share * 0.8f;
                var force = wheelForward * push + wheelRight * side;
                if (force.magnitude > grip)
                    force = force.normalized * grip;
                body.AddForceAtPosition(force, hit.point);
                if (pushUnder)
                    under.AddForceAtPosition(-force, hit.point);

                if (!locked)
                    car.Spin[i] += along / WheelRadius * Mathf.Rad2Deg * dt;
            }

            // Anti-roll bars: the outside spring of a corner takes some of the inside one's load, so it leans
            // rather than tipping.
            AntiRollBar(car, 0, 1, free);
            AntiRollBar(car, 2, 3, free);

            var v = body.velocity;
            body.AddForce(-v * v.magnitude * AirDrag);
        }

        private static void AntiRollBar(Car car, int left, int right, float free)
        {
            float leftLength = float.IsNaN(car.Length[left]) ? free : car.Length[left];
            float rightLength = float.IsNaN(car.Length[right]) ? free : car.Length[right];
            float force = (leftLength - rightLength) * AntiRoll;
            var t = car.Root.transform;
            if (car.Grounded[left])
                car.Body.AddForceAtPosition(-t.up * force, t.TransformPoint(Axles[left]));
            if (car.Grounded[right])
                car.Body.AddForceAtPosition(t.up * force, t.TransformPoint(Axles[right]));
        }

        private static bool CastWheel(Car car, Vector3 origin, Vector3 direction, float length, out RaycastHit best)
        {
            best = default;
            int count = Physics.RaycastNonAlloc(origin, direction, Hits, length, Ground, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var hit = Hits[i];
                var collider = hit.collider;
                if (collider == null || hit.distance >= nearest || IsMine(car, collider))
                    continue;
                nearest = hit.distance;
                best = hit;
                found = true;
            }
            return found;
        }

        private static bool IsMine(Car car, Collider collider)
        {
            foreach (var part in car.Colliders)
                if (part != null && part.Pointer == collider.Pointer)
                    return true;
            foreach (var part in _playerColliders)
                if (part != null && part.Pointer == collider.Pointer)
                    return true;
            return false;
        }

        private static void PlaceWheelModels(Car car)
        {
            var t = car.Root.transform;
            for (int i = 0; i < 4; i++)
            {
                var model = car.Models[i];
                if (model == null)
                    continue;
                float length = float.IsNaN(car.Length[i]) ? MountHeight : car.Length[i];
                model.position = t.TransformPoint(Axles[i] + Vector3.up * (MountHeight - length));
                model.rotation = t.rotation * Quaternion.Euler(0f, i < 2 ? car.Steer : 0f, 0f) * Quaternion.Euler(car.Spin[i], 0f, 0f);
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

        // The physics already shoves people as hard as a car would. This only marks them for it: bruises where
        // they were struck, and broken bones, knock-outs and open wounds from the harder hits.
        private static void HurtWhatItHits(Car car)
        {
            var body = car.Body;
            if (body.velocity.sqrMagnitude < 9f)
                return;
            var t = car.Root.transform;
            int count = Physics.OverlapBoxNonAlloc(t.TransformPoint(new Vector3(0f, 0.75f, 0f)), new Vector3(1f, 0.75f, 2.2f),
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
                float speed = Vector3.Dot(closing, (point - body.worldCenterOfMass).normalized);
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
            Bruises.Add(limb, point, -direction, Mathf.Clamp01(speed / 10f));
            Injuries.Hit(limb, point, direction, Mathf.Clamp(speed / 9f, 0.2f, 3f));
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
            if (LocalPlayer.Raycast(out var hit, EnterRange + 4f))
                pick = All.Find(c => hit.rigidbody != null && c.Body.Pointer == hit.rigidbody.Pointer);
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
            {
                Notifications.Show("Get closer to a car, or look at it, to get in.", 2f);
                return;
            }
            _driving = pick;
            var forward = pick.Root.transform.forward;
            _lastYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            IgnorePlayer(pick, true);
            FruktLog.Debug("Car: got in");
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
            LocalPlayer.Teleport(t.position + side * 2.4f + Vector3.up * 1.2f);
            IgnorePlayer(car, false);
        }

        // The player's own body would bump the car it rides behind, so the two ignore each other while driving.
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

        // The body and wheel are voxel models made by Models\car.py (see its previews before changing them).
        private static GameObject Model()
        {
            var root = new GameObject("Car");
            root.SetActive(false);
            Object.DontDestroyOnLoad(root);
            var body = root.AddComponent<Rigidbody>();
            body.mass = Mass;

            var shell = Voxels.Load("car", new Vector3Int(0, 0, -52)).Build("Car Body");
            shell.transform.SetParent(root.transform, false);
            shell.transform.localScale = Vector3.one * VoxelScale;
            shell.SetActive(true);

            var wheelVoxels = Voxels.Load("wheel", new Vector3Int(-3, -9, -9));
            for (int i = 0; i < 4; i++)
            {
                // A holder at the wheel centre that follows the wheel collider; the model inside faces outwards.
                var holder = new GameObject("Wheel " + i);
                holder.transform.SetParent(root.transform, false);
                holder.transform.localPosition = Axles[i];
                var wheel = wheelVoxels.Build("Car Wheel");
                wheel.transform.SetParent(holder.transform, false);
                wheel.transform.localScale = Vector3.one * VoxelScale;
                wheel.transform.localRotation = i % 2 == 0 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
                wheel.SetActive(true);
            }

            // The body's shape in boxes, kept clear of the ground and the wheels (metres, the car's space).
            AddBox(root, new Vector3(0f, 0.56f, 0f), new Vector3(1.72f, 0.68f, 4.1f));     // lower body
            AddBox(root, new Vector3(0f, 1.17f, -0.62f), new Vector3(1.42f, 0.54f, 2.0f));  // cabin
            return root;
        }

        private static void AddBox(GameObject root, Vector3 center, Vector3 size)
        {
            var box = root.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
        }
    }
}
