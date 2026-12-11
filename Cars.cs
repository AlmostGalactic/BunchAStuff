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
    /// Vehicles, under Vehicles in the terminal: a hatchback and a pickup truck. Put one down, look at it and press
    /// the car key (F) to get in: W and S drive and brake, A and D steer, Space is the handbrake, R puts it back on
    /// its wheels. Each wheel is a spring and damper with a tyre that grips as hard as the load on it allows, and the
    /// vehicles weigh what real ones do, so everything they do to people is physics: the mod only adds the bruises
    /// and broken bones a hit that hard leaves.
    /// </summary>
    internal static class Cars
    {
        /// <summary>One kind of vehicle: its models, weight, wheels, power and shape.</summary>
        private sealed class Kind
        {
            internal string Name, Body, Wheel, Description;
            internal (string Key, string Value)[] Cards;
            internal float Mass, WheelRadius, DriveForce, TopSpeed, CameraDistance, CameraHeight;
            internal Vector3 CentreOfMass;
            internal Vector3 HalfSize;                         // half the body's size, for what it runs into
            // Wheel centres at rest, in the vehicle's space (y up from the ground, z forward): front left, front
            // right, rear left, rear right.
            internal Vector3[] Axles;
            internal (Vector3 Centre, Vector3 Size)[] Boxes;  // the body's collision shape, kept clear of the ground
            internal string Tailgate;                          // a tailgate model that opens, or null
            internal Vector3 Hinge;                            // its bottom rear edge, in the vehicle's space
            internal (Vector3 Centre, Vector3 Size) GateBox;   // its collision box, from the hinge
            internal ModProp Prop;
        }

        private static readonly Kind Hatchback = new()
        {
            Name = "Car", Body = "car", Wheel = "wheel",
            Description = "A red hatchback. Right-click it and pick Drive to send it off on its own, or look at it and press F to get in. W/S drive, A/D steer, Space handbrake, R flips it back over, F gets out.",
            Cards = new[] { ("Weight", "1300 kg"), ("Top speed", "160 km/h") },
            Mass = 1300f, WheelRadius = 0.335f, DriveForce = 12500f, TopSpeed = 45f, CameraDistance = 4.6f, CameraHeight = 1.9f,
            CentreOfMass = new Vector3(0f, 0.45f, 0.05f), HalfSize = new Vector3(1f, 0.75f, 2.2f),
            Axles = new Vector3[] { new(-0.76f, 0.32f, 1.28f), new(0.76f, 0.32f, 1.28f), new(-0.76f, 0.32f, -1.32f), new(0.76f, 0.32f, -1.32f) },
            Boxes = new[]
            {
                (new Vector3(0f, 0.56f, 0f), new Vector3(1.72f, 0.68f, 4.1f)),      // lower body
                (new Vector3(0f, 1.17f, -0.62f), new Vector3(1.42f, 0.54f, 2.0f)),   // cabin
            },
        };

        private static readonly Kind Pickup = new()
        {
            Name = "Pickup Truck", Body = "truck", Wheel = "truck_wheel",
            Description = "A crew-cab pickup with an open bed: throw someone in the back. Right-click it to send it driving off on its own or open the tailgate, or look at it and press F to get in. W/S drive, A/D steer, Space handbrake, R flips it back over, F gets out.",
            Cards = new[] { ("Weight", "2300 kg"), ("Top speed", "150 km/h") },
            Mass = 2300f, WheelRadius = 0.42f, DriveForce = 19000f, TopSpeed = 42f, CameraDistance = 5.8f, CameraHeight = 2.5f,
            CentreOfMass = new Vector3(0f, 0.7f, 0.3f), HalfSize = new Vector3(1.05f, 0.95f, 2.7f),
            Axles = new Vector3[] { new(-0.86f, 0.42f, 1.8f), new(0.86f, 0.42f, 1.8f), new(-0.86f, 0.42f, -1.56f), new(0.86f, 0.42f, -1.56f) },
            Boxes = new[]
            {
                (new Vector3(0f, 0.82f, 1.02f), new Vector3(2f, 1f, 3.32f)),        // cab and hood, lower part
                (new Vector3(0f, 1.6f, 0.14f), new Vector3(1.84f, 0.56f, 1.58f)),   // cab roof, back wall to windscreen
                (new Vector3(0f, 0.5f, -1.66f), new Vector3(2f, 0.36f, 1.96f)),     // bed floor
                (new Vector3(-0.95f, 0.92f, -1.66f), new Vector3(0.1f, 0.48f, 1.96f)), // bed sides
                (new Vector3(0.95f, 0.92f, -1.66f), new Vector3(0.1f, 0.48f, 1.96f)),
            },
            // Voxel (y 13.5, z 1 - 67 - 0.5) at 4 cm: the tailgate's bottom rear edge.
            Tailgate = "truck_tailgate", Hinge = new Vector3(0f, 0.54f, -2.66f),
            GateBox = (new Vector3(0f, 0.32f, 0.04f), new Vector3(1.72f, 0.64f, 0.08f)),
        };

        private static readonly Kind[] Kinds = { Hatchback, Pickup };

        // ------------------------------------------------------------ tuning shared by every vehicle (metres, kilograms)

        private const float VoxelScale = 4f;                  // the models' voxels are 4 cm (Voxels.Size is 1 cm)
        private const float Sag = 0.08f;                      // how far each spring sinks under the car's weight
        private const float Bump = 0.13f;                     // travel from rest up to the bump stop
        private const float Droop = 0.12f;                    // travel from rest down to hanging free
        private const float DampingRatio = 0.32f;
        private const float BrakeG = 0.85f;                   // braking, as a share of gravity
        private const float ReverseSpeed = 9f;
        private const float Grip = 1.05f;                     // tyre friction: force per unit of load
        private const float HandbrakeGrip = 0.45f;            // the rear tyres with the handbrake on: they slide
        private const float RollingDrag = 60f;
        private const float AirDrag = 0.42f;                  // ½ ρ Cd A for a hatchback
        private const float MaxSteer = 35f, MaxSteerFast = 8f;
        private const float AntiRoll = 12f;                   // per kilogram of vehicle
        private const float EnterRange = 5.5f;

        private sealed class Car
        {
            internal Kind Kind;
            internal GameObject Root;
            internal Rigidbody Body;
            internal readonly Transform[] Models = new Transform[4];
            internal Collider[] Colliders;
            internal float Steer;
            internal readonly float[] Length = { float.NaN, float.NaN, float.NaN, float.NaN };  // mount to wheel centre
            internal readonly float[] Spin = new float[4];
            internal readonly bool[] Grounded = new bool[4];
            internal readonly Dictionary<IntPtr, float> LastHurt = new();
            internal Transform Gate;                           // the tailgate's hinge, for vehicles with one
            internal bool GateOpen;
            internal bool AutoDrive;                           // driving itself, nobody at the wheel
            internal float Slide;                              // how fast the sliding tyres slide, m/s
            internal float Throttle;                           // the pedal this physics step, -1 to 1
            internal CarSounds.Voice Sound;
            internal float GateAngle;
            internal int GroundedCount => Grounded.Count(g => g);
        }

        // Each spring hangs from a mount this far above the wheel centre at rest.
        private const float MountHeight = 0.3f;
        // Game-side arrays: a plain C# array handed to a NonAlloc query is copied, and the results land in the copy.
        private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> Hits = new(16);

        private static readonly List<Car> All = new();
        private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider> Touching = new(64);
        private static Car _driving;
        private static float _nextLog;
        private static Collider[] _playerColliders = new Collider[0];
        private static float _throttle, _steerInput;
        private static bool _handbrake;

        internal static bool Driving => _driving != null;

        // ------------------------------------------------------------ for the self-test

        /// <summary>Holds the throttle at this (the self-test's foot on the pedal); NaN to use the keys.</summary>
        internal static float TestThrottle = float.NaN;

        internal static GameObject Place(Vector3 position, Quaternion rotation, bool truck = false)
            => (truck ? Pickup : Hatchback).Prop.Place(position, rotation);

        internal static void ToggleTailgate(GameObject copy)
        {
            var car = Find(copy);
            if (car?.Gate != null)
                car.GateOpen = !car.GateOpen;
        }

        internal static void GetIn(GameObject copy)
        {
            var car = Find(copy);
            if (car != null)
                Enter(car);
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
            foreach (var kind in Kinds)
            {
                var prop = Inventory.AddProp(kind.Name, Model(kind));
                prop.WithCategory("Vehicles");
                prop.WithDescription(kind.Description);
                foreach (var (key, value) in kind.Cards)
                    prop.WithCard(key, value);
                prop.OnPlaced(copy => Track(copy, kind));
                kind.Prop = prop;
            }
            // Right-click menu on a placed vehicle.
            // Drive: it sets off by itself, straight ahead with its foot down, until Stop.
            ContextMenus.AddAction(ContextMenuTarget.Prop, context => Find(context.GameObject)?.AutoDrive == true ? "Stop" : "Drive",
                context => { var car = Find(context.GameObject); if (car != null) car.AutoDrive = !car.AutoDrive; },
                context => Find(context.GameObject) != null && _driving?.Root.Pointer != context.GameObject.Pointer);
            ContextMenus.AddAction(ContextMenuTarget.Prop, context => Find(context.GameObject)?.GateOpen == true ? "Close tailgate" : "Open tailgate",
                context => { var car = Find(context.GameObject); if (car != null) car.GateOpen = !car.GateOpen; },
                context => Find(context.GameObject)?.Gate != null);
            PatchMovement();
        }

        private static void Track(GameObject copy, Kind kind)
        {
            var body = copy.GetComponent<Rigidbody>();
            if (body == null)
                return;
            var car = new Car { Kind = kind, Root = copy, Body = body };
            body.mass = kind.Mass;
            body.isKinematic = false;
            body.useGravity = true;
            body.centerOfMass = kind.CentreOfMass;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.maxAngularVelocity = 10f;
            for (int i = 0; i < 4; i++)
                car.Models[i] = copy.transform.Find("Wheel " + i);
            car.Gate = copy.transform.Find("Tailgate");
            car.Colliders = copy.GetComponentsInChildren<Collider>().ToArray();
            All.Add(car);
            FruktLog.Debug($"{kind.Name} placed at {copy.transform.position}");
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
                    _nextLog = Time.unscaledTime + 1f;
                    FruktLog.Debug($"Car: {_driving.Body.velocity.magnitude * 3.6f:0} km/h, {_driving.GroundedCount}/4 wheels down, springs "
                                   + string.Join(" ", _driving.Length.Select(l => l.ToString("0.00"))) + $", at {_driving.Root.transform.position}, "
                                   + $"throttle {_throttle:0.0} steer {_steerInput:0.00} handbrake {_handbrake}, "
                                   + _driving.Sound?.Describe());
                }
            }

            foreach (var car in All)
            {
                PlaceWheelModels(car);
                SwingTailgate(car);
                car.Sound ??= new CarSounds.Voice(car.Kind.Body, car.Root.transform, car.Kind.WheelRadius);
                float forward = Vector3.Dot(car.Body.velocity, car.Root.transform.forward);
                car.Sound.Update(car == _driving || car.AutoDrive, forward, car.Throttle, car.GroundedCount, car.Slide, Time.deltaTime);
            }
        }

        /// <summary>
        /// Keeps the view on the car: it circles a point above the car's middle as the player moves the mouse, and
        /// it doesn't turn when the car does.
        /// </summary>
        internal static void LateUpdate()
        {
            if (_driving == null || !_driving.Root.Exists())
                return;
            var t = _driving.Root.transform;
            var focus = t.position + Vector3.up * _driving.Kind.CameraHeight;   // the point the view circles: above the roof
            var look = LocalPlayer.Forward;
            float distance = _driving.Kind.CameraDistance;
            // Pulled in rather than put inside a wall or under the ground.
            if (Physics.Raycast(focus, -look, out var blocked, distance, Ground, QueryTriggerInteraction.Ignore) && !IsMine(_driving, blocked.collider))
                distance = Mathf.Max(1f, blocked.distance - 0.3f);
            var camera = focus - look * distance;
            camera.y = Mathf.Max(camera.y, t.position.y + 0.5f);
            // The player's body is moved, so where its camera ends up is wherever the body is plus the eye offset.
            var eyes = LocalPlayer.CameraPosition - LocalPlayer.Position;
            LocalPlayer.Teleport(camera - eyes);
        }

        internal static void FixedUpdate()
        {
            foreach (var car in All)
            {
                if (!car.Root.Exists() || car.Body.isKinematic)
                    continue;
                bool mine = car == _driving;
                car.Throttle = mine ? _throttle : car.AutoDrive ? 1f : 0f;
                Drive(car, car.Throttle, mine ? _steerInput : 0f, mine && _handbrake, parked: !mine && !car.AutoDrive);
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
            var kind = car.Kind;
            float mass = kind.Mass, radius = kind.WheelRadius, topSpeed = kind.TopSpeed;
            float brakeForce = BrakeG * mass * Physics.gravity.magnitude;
            var axles = kind.Axles;
            float dt = Time.fixedDeltaTime;
            float stiffness = mass * Physics.gravity.magnitude / 4f / Sag;
            float damping = DampingRatio * 2f * Mathf.Sqrt(stiffness * mass / 4f);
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
                    drive = kind.DriveForce * Mathf.Clamp01(1f - speed / topSpeed);
            }
            else if (throttle < 0f)
            {
                if (speed > 0.5f)
                    brake = 1f;
                else
                    drive = -kind.DriveForce * 0.6f * Mathf.Clamp01(1f + speed / ReverseSpeed);
            }

            float slide = 0f;
            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                var mount = t.TransformPoint(axles[i] + Vector3.up * MountHeight);
                car.Grounded[i] = CastWheel(car, mount, -up, free + radius, out var hit);
                if (!car.Grounded[i])
                {
                    car.Length[i] = free;
                    continue;
                }

                // The spring and damper.
                float length = hit.distance - radius;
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
                float share = mass / 4f / dt;                          // force that stops this corner in one step

                // All-wheel drive: the rear-wheel-drive car couldn't put more power down than its back tyres grip.
                float push = drive * 0.25f;
                if (locked)
                    push = -along * share;                             // the tyre doesn't turn: it scrubs
                else if (brake > 0f)
                    push += Mathf.Clamp(-along * share, -1f, 1f) * brakeForce * (front ? 0.3f : 0.2f) * brake;
                push -= along * RollingDrag;
                float side = -across * share * 0.8f;
                var force = wheelForward * push + wheelRight * side;
                if (force.magnitude > grip)
                {
                    force = force.normalized * grip;
                    // Past its grip the tyre slides: how fast, for the squeal.
                    slide = Mathf.Max(slide, Mathf.Abs(across) + (locked || brake > 0f ? Mathf.Abs(along) * 0.5f : 0f));
                }
                body.AddForceAtPosition(force, hit.point);
                if (pushUnder)
                    under.AddForceAtPosition(-force, hit.point);

                if (!locked)
                    car.Spin[i] += along / radius * Mathf.Rad2Deg * dt;
            }

            car.Slide = slide;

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
            float force = (leftLength - rightLength) * AntiRoll * car.Kind.Mass;
            var t = car.Root.transform;
            if (car.Grounded[left])
                car.Body.AddForceAtPosition(-t.up * force, t.TransformPoint(car.Kind.Axles[left]));
            if (car.Grounded[right])
                car.Body.AddForceAtPosition(t.up * force, t.TransformPoint(car.Kind.Axles[right]));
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
                model.position = t.TransformPoint(car.Kind.Axles[i] + Vector3.up * (MountHeight - length));
                model.rotation = t.rotation * Quaternion.Euler(0f, i < 2 ? car.Steer : 0f, 0f) * Quaternion.Euler(car.Spin[i], 0f, 0f);
            }
        }

        // The tailgate folds down backwards about its bottom edge until it lies flat, level with the bed floor.
        private static void SwingTailgate(Car car)
        {
            if (car.Gate == null)
                return;
            float target = car.GateOpen ? -90f : 0f;
            if (Mathf.Approximately(car.GateAngle, target))
                return;
            car.GateAngle = Mathf.MoveTowards(car.GateAngle, target, 220f * Time.deltaTime);
            car.Gate.localRotation = Quaternion.Euler(car.GateAngle, 0f, 0f);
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
            int count = Physics.OverlapBoxNonAlloc(t.TransformPoint(new Vector3(0f, car.Kind.HalfSize.y, 0f)), car.Kind.HalfSize,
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

        internal static void Struck(AbstractLimb limb, AbstractCreature creature, Collider collider, Vector3 point, Vector3 direction,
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
            Enter(pick);
        }

        private static void Enter(Car car)
        {
            if (_driving == car)
                return;
            if (_driving != null)
                GetOut();
            _driving = car;
            car.AutoDrive = false;                             // the player takes the wheel
            IgnorePlayer(car, true);
            FruktLog.Debug($"{car.Kind.Name}: got in");
            Notifications.Show("W/S drive · A/D steer · Space handbrake · R flip · F get out", 4f);
        }

        private static Car Find(GameObject copy)
            => copy == null ? null : All.Find(c => c.Root.Exists() && c.Root.Pointer == copy.Pointer);

        /// <summary>Sends a placed car off on its own, as the right-click Drive does (for the self-test).</summary>
        internal static void DriveOff(GameObject copy)
        {
            var car = Find(copy);
            if (car != null)
                car.AutoDrive = true;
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
            try
            {
                var router = typeof(Il2CppVFX.Blood.BloodContactRouter);
                harmony.Patch(HarmonyLib.AccessTools.Method(router, nameof(Il2CppVFX.Blood.BloodContactRouter.Draw), new[] { typeof(ParticleCollisionEvent) }),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(Cars), nameof(DropOnVehicle)));
                harmony.Patch(HarmonyLib.AccessTools.Method(router, nameof(Il2CppVFX.Blood.BloodContactRouter.Draw), new[] { typeof(Vector3), typeof(Vector3), typeof(Collider) }),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(Cars), nameof(BloodOnVehicle)));
            }
            catch (Exception e)
            {
                FruktLog.Warning("Cars: blood on vehicles will stay where it landed: " + e.Message);
            }
        }

        private static Il2CppVFX.Blood.PropDecalDrawer _propDecals;

        // Blood that lands on a vehicle would go to the world's decals, which never move: drive off and it hangs in
        // the air where the vehicle was. It goes to a decal pool that rides on the vehicle instead, the one the game
        // gives its own moving props.
        // A drop of blood landing (a particle hitting something).
        private static bool DropOnVehicle(Il2CppVFX.Blood.BloodContactRouter __instance, ParticleCollisionEvent __0, ref Il2CppVFX.Blood.BloodDrawResult __result)
        {
            if (All.Count == 0)
                return true;
            try
            {
                return !TryBloodOnVehicle(__instance, __0.intersection, __0.normal, __0.colliderComponent?.TryCast<Collider>(), ref __result);
            }
            catch (Exception e)
            {
                FruktLog.Debug("Blood on a vehicle failed: " + e.Message);
                return true;
            }
        }

        // Blood put somewhere directly (a wound's spray, a mod).
        private static bool BloodOnVehicle(Il2CppVFX.Blood.BloodContactRouter __instance, Vector3 __0, Vector3 __1, Collider __2, ref Il2CppVFX.Blood.BloodDrawResult __result)
        {
            if (All.Count == 0)
                return true;
            try
            {
                return !TryBloodOnVehicle(__instance, __0, __1, __2, ref __result);
            }
            catch (Exception e)
            {
                FruktLog.Debug("Blood on a vehicle failed: " + e.Message);
                return true;
            }
        }

        private static bool TryBloodOnVehicle(Il2CppVFX.Blood.BloodContactRouter router, Vector3 point, Vector3 normal, Collider collider,
            ref Il2CppVFX.Blood.BloodDrawResult result)
        {
            var rigidbody = collider != null ? collider.attachedRigidbody : null;
            if (rigidbody == null)
                return false;
            var car = All.Find(c => c.Root.Exists() && c.Body.Pointer == rigidbody.Pointer);
            if (car == null)
                return false;
            _propDecals ??= router.m_props?.TryCast<Il2CppVFX.Blood.PropDecalDrawer>();
            var pool = _propDecals?.GetOrCreatePool(car.Root.transform, car.Body);
            if (pool == null)
                return false;
            result = pool.TryDrawDecal(point, normal);
            return true;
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
            _propDecals = null;          // the map's blood router goes with the map
        }

        // ------------------------------------------------------------ the model

        // The body and the wheel are MagicaVoxel models in Models (e.g. car.vox and wheel.vox), 4 cm to a voxel. The
        // body faces +y in MagicaVoxel and stands on its floor; the wheel's outside faces +x, centred on its axle.
        private static GameObject Model(Kind kind)
        {
            var root = new GameObject(kind.Name);
            root.SetActive(false);
            Object.DontDestroyOnLoad(root);
            var body = root.AddComponent<Rigidbody>();
            body.mass = kind.Mass;

            var shell = Voxels.LoadVox(kind.Body).Build(kind.Name + " Body");
            shell.transform.SetParent(root.transform, false);
            shell.transform.localScale = Vector3.one * VoxelScale;
            shell.SetActive(true);

            var wheelVoxels = Voxels.LoadVox(kind.Wheel, centreUp: true);
            for (int i = 0; i < 4; i++)
            {
                // A holder at the wheel centre that the physics moves; the model inside faces outwards.
                var holder = new GameObject("Wheel " + i);
                holder.transform.SetParent(root.transform, false);
                holder.transform.localPosition = kind.Axles[i];
                var wheel = wheelVoxels.Build(kind.Name + " Wheel");
                wheel.transform.SetParent(holder.transform, false);
                wheel.transform.localScale = Vector3.one * VoxelScale;
                wheel.transform.localRotation = i % 2 == 0 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
                wheel.SetActive(true);
            }

            foreach (var (centre, size) in kind.Boxes)
                AddBox(root, centre, size);

            if (kind.Tailgate != null)
            {
                // The tailgate is the body's grid with only its voxels in, so it lines up when hung from its hinge.
                var hinge = new GameObject("Tailgate");
                hinge.transform.SetParent(root.transform, false);
                hinge.transform.localPosition = kind.Hinge;
                var gate = Voxels.LoadVox(kind.Tailgate).Build(kind.Name + " Tailgate");
                gate.transform.SetParent(hinge.transform, false);
                gate.transform.localPosition = -kind.Hinge;
                gate.transform.localScale = Vector3.one * VoxelScale;
                gate.SetActive(true);
                AddBox(hinge, kind.GateBox.Centre, kind.GateBox.Size);
            }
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
