using System;
using System.Collections.Generic;
using FruktSharedLibrary.Core;
using FruktSharedLibrary.Entities;
using FruktSharedLibrary.Interop;
using FruktSharedLibrary.Utilities;
using Il2CppLVA.Limbs;
using Il2CppVoxelMeshGeneration.Painting;
using UnityEngine;

namespace BunchAStuff
{
    /// <summary>
    /// Blood inside bodies. The game paints its blood onto the outside of the skin only, so a wound or a cut shows clean
    /// flesh and bone inside. Here, the moment a body loses flesh (FruktSharedLibrary's FleshLost), the walls of the new
    /// hole are painted with the game's own blood, and so is the face of anything cut off there; while the person keeps
    /// bleeding, the wound stays wet. The game's own stamps also paint all the way in, and run on into the body.
    /// </summary>
    internal static class Gore
    {
        /// <summary>Set while the mod paints its own marks (bruises), which stay on the skin.</summary>
        internal static bool Ours;

        // The extra stamp inside under the game's blood: how far in from the skin it goes, and how much wider it is.
        private const float Inward = 1.6f, Wider = 2.4f;
        // Lost voxels are grouped into cells this many voxels across, and each group gets one stamp.
        private const int GroupVoxels = 4;
        private const int MostStampsAtOnce = 40;
        // A wound stays wet this long while its owner bleeds, painted again this often.
        private const float WetFor = 25f, WetEvery = 2.5f;
        private const int MostWounds = 80;
        // Fewer voxels than this is a dent from a punch or a knock, not an open wound: coated, but not kept wet.
        private const int OpenWound = 6;

        private sealed class Wound
        {
            internal AbstractLimb Limb;
            internal Transform On;
            internal Vector3 Local, LocalNormal;
            internal float Radius, Until, Next;
        }

        private static readonly List<Wound> Wounds = new();
        private static readonly Dictionary<(int, int, int), (Vector3 Sum, int Count)> Groups = new();
        // The game's own blood: its shape and colour, taken from the first blood it paints.
        private static Texture2D _bloodShape;
        private static Il2CppSystem.Nullable<Color> _bloodTint;
        private static float _bloodSpacing, _bloodPixelation;
        private static Texture2D _fallbackShape;
        private static readonly HashSet<string> OtherPaint = new();

        internal static void Create()
        {
            try
            {
                var harmony = new HarmonyLib.Harmony("BunchAStuff.Gore");
                var original = HarmonyLib.AccessTools.Method(typeof(VoxelMeshPaintModule), nameof(VoxelMeshPaintModule.TryStamp));
                harmony.Patch(original, prefix: new HarmonyLib.HarmonyMethod(typeof(Gore), nameof(Stamping)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(Gore), nameof(Stamped)));
                harmony.Patch(HarmonyLib.AccessTools.Method(typeof(Il2CppSpawnables.Wounds.BodyWoundWalker), "Walk"),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(Gore), nameof(BulletWentIn)));
            }
            catch (Exception e)
            {
                FruktLog.Warning("Blood can't go inside bodies: " + e.Message);
            }
            GameEvents.FleshLost += FleshLost;
            GameEvents.SandboxExited += Forget;
        }

        private static void Stamping(ref PaintMode mode)
        {
            if (!Ours && mode == PaintMode.Surface && Settings.BloodInside)
                mode = PaintMode.Full;
        }

        // The game's blood on a body: remembered (to paint wounds with the same blood), and the same blood again,
        // further in and wider, so it soaks the inside of any wound under it rather than stopping at the rim.
        private static void Stamped(VoxelMeshPaintModule __instance, Vector3 worldPosition, Vector3 worldNormal, Texture2D coloredShape,
            float radius, float opacity, float rotationDegrees, Il2CppSystem.Nullable<Color> tint, float minAnchorSpacing, float pixelation)
        {
            if (Ours || radius <= 0f || worldNormal.sqrMagnitude < 0.01f || coloredShape == null)
                return;
            // Not everything painted on a body is blood (healing, other mods' marks): only red paint is followed in,
            // and only red paint is remembered as the blood to paint wounds with.
            if (!IsBlood(coloredShape, tint))
            {
                if (OtherPaint.Add(coloredShape.name ?? "?"))
                    FruktLog.Debug($"Gore: leaving other paint alone: '{coloredShape.name}', tint {(tint.HasValue ? tint.Value.ToString() : "none")}");
                return;
            }
            if (!Usable(_bloodShape))
            {
                _bloodShape = coloredShape;
                _bloodTint = tint;
                _bloodSpacing = minAnchorSpacing;
                _bloodPixelation = pixelation;
                FruktLog.Debug($"Gore: painting wounds with '{coloredShape.name}', tint {(tint.HasValue ? tint.Value.ToString() : "none")}");
            }
            if (!Settings.BloodInside)
                return;
            // The same paint as the game's own stamp, further in and wider.
            Ours = true;
            try
            {
                __instance.TryStamp(worldPosition - worldNormal.normalized * radius * Inward, worldNormal, coloredShape, radius * Wider, opacity,
                    PaintMode.Full, rotationDegrees, tint, minAnchorSpacing, pixelation);
            }
            catch (Exception e)
            {
                FruktLog.Debug("Blood couldn't go into a wound: " + e.Message);
            }
            finally
            {
                Ours = false;
            }
        }

        // Blood is red: a red tint, or (with no tint) a shape the game named for blood.
        private static bool IsBlood(Texture2D shape, Il2CppSystem.Nullable<Color> tint)
        {
            if (tint.HasValue)
            {
                var c = tint.Value;
                return c.r > 0.2f && c.r > c.g * 1.8f && c.r > c.b * 1.8f;
            }
            string name = shape.name ?? string.Empty;
            return name.IndexOf("blood", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // A texture from an earlier map may have been unloaded with it.
        private static bool Usable(Texture2D texture) => texture != null && !texture.WasCollected && texture.Exists();

        private static void Forget()
        {
            Wounds.Clear();
            _bloodShape = null;
        }

        // ------------------------------------------------------------ wounds

        private static void FleshLost(FleshLoss loss)
        {
            _losses++;
            if (loss.Count == 0 || !loss.Limb.Exists())
                return;
            var creature = loss.Limb.GetCreature();
            if (creature == null || !creature.IsHuman())
                return;
            if (!Settings.BloodInside)
                return;
            // Group the lost voxels into wound-sized cells, one stamp each.
            Groups.Clear();
            float cell = Mathf.Max(0.001f, loss.VoxelSize * GroupVoxels);
            foreach (var point in loss.Points)
            {
                var key = (Mathf.FloorToInt(point.x / cell), Mathf.FloorToInt(point.y / cell), Mathf.FloorToInt(point.z / cell));
                Groups.TryGetValue(key, out var group);
                Groups[key] = (group.Sum + point, group.Count + 1);
            }
            var centre = loss.Limb.GetPosition();
            float radius = loss.VoxelSize * (GroupVoxels * 0.5f + 2.5f);
            int stamps = 0;
            foreach (var group in Groups.Values)
            {
                if (stamps++ >= MostStampsAtOnce)
                    break;
                var at = group.Sum / group.Count;
                var outward = at - centre;
                var normal = outward.sqrMagnitude > 1e-6f ? outward.normalized : Vector3.up;
                Coat(at, normal, radius, 0.95f);
                if (group.Count >= OpenWound)
                    Remember(loss.Limb, at, normal, radius);
            }
        }

        // A bullet going into someone bruises the skin round the hole: a real bruise, kept and repainted like any
        // other, so it heals through its colours and nothing painted over it later hides it for good.
        private static void BulletWentIn(Vector3 entryPoint, Vector3 entryNormal)
        {
            try
            {
                if (!Settings.Bruising)
                    return;
                AbstractLimb limb = null;
                float nearest = float.MaxValue;
                foreach (var collider in Physics.OverlapSphere(entryPoint, 0.04f, Layers.Puppet, QueryTriggerInteraction.Ignore))
                {
                    var found = Creatures.LimbFromCollider(collider);
                    float d = Vector3.Distance(collider.ClosestPoint(entryPoint), entryPoint);
                    if (found != null && d < nearest)
                    {
                        nearest = d;
                        limb = found;
                    }
                }
                if (limb != null)
                    Bruises.AddSkinOnly(limb, entryPoint, entryNormal, 0.55f);
            }
            catch (Exception e)
            {
                FruktLog.Debug("Bruising round a bullet hole failed: " + e.Message);
            }
        }

        // Blood on every body part at that spot: the walls of the hole, and the face of a piece cut off there.
        private static void Coat(Vector3 at, Vector3 normal, float radius, float opacity)
        {
            foreach (var collider in Physics.OverlapSphere(at, radius, Physics.AllLayers, QueryTriggerInteraction.Ignore))
            {
                var limb = Creatures.LimbFromCollider(collider);
                if (limb == null)
                    continue;
                var module = Bruises.PaintModule(limb);
                if (module != null)
                    Stamp(module, at, normal, radius, opacity, UnityEngine.Random.Range(0f, 360f));
            }
        }

        private static void Remember(AbstractLimb limb, Vector3 at, Vector3 normal, float radius)
        {
            var on = limb.GetMovingTransform();
            if (!on.Exists())
                return;
            if (Wounds.Count >= MostWounds)
                Wounds.RemoveAt(0);
            float now = Time.time;
            Wounds.Add(new Wound
            {
                Limb = limb,
                On = on,
                Local = on.InverseTransformPoint(at),
                LocalNormal = on.InverseTransformDirection(normal),
                Radius = radius,
                Until = now + WetFor,
                Next = now + WetEvery * UnityEngine.Random.Range(0.6f, 1.2f),
            });
        }

        /// <summary>Wounds on someone still bleeding get a little more blood now and then.</summary>
        internal static void Update()
        {
            float now = Time.time;
            Report(now);
            if (Wounds.Count == 0)
                return;
            for (int i = Wounds.Count - 1; i >= 0; i--)
            {
                var wound = Wounds[i];
                // Only wounds that are due are looked at: asking the game about a body costs something.
                if (now < wound.Next && now < wound.Until)
                    continue;
                var creature = wound.Limb.Exists() ? wound.Limb.GetCreature() : null;
                if (now >= wound.Until || !wound.On.Exists() || creature == null || !creature.IsLiving())
                {
                    Wounds.RemoveAt(i);
                    continue;
                }
                wound.Next = now + WetEvery * UnityEngine.Random.Range(0.8f, 1.2f);
                var module = Bruises.PaintModule(wound.Limb);
                if (module != null)
                    Stamp(module, wound.On.TransformPoint(wound.Local), wound.On.TransformDirection(wound.LocalNormal), wound.Radius, 0.35f,
                        UnityEngine.Random.Range(0f, 360f));
            }
        }

        // What it's been doing, in the debug log, for when blood inside wounds seems to stop: whether flesh losses still
        // arrive, and whether the game still takes the blood painted on them.
        private static int _losses, _stamped, _refused, _noSurface;
        private static float _nextReport;

        private static void Report(float now)
        {
            if (now < _nextReport)
                return;
            _nextReport = now + 15f;
            if (_losses + _stamped + _refused + _noSurface == 0)
                return;
            FruktLog.Debug($"Gore: last 15 s: {_losses} flesh losses, {_stamped} stamps painted, {_refused} declined, {_noSurface} found no surface, " +
                           $"{Wounds.Count} wounds wet, blood {(Usable(_bloodShape) ? "the game's" : "our own")}, setting {(Settings.BloodInside ? "on" : "off")}");
            _losses = _stamped = _refused = _noSurface = 0;
        }

        // ------------------------------------------------------------ painting

        private static void Stamp(VoxelMeshPaintModule module, Vector3 at, Vector3 normal, float radius, float opacity, float rotation)
        {
            bool game = Usable(_bloodShape);
            Ours = true;
            try
            {
                var result = module.TryStamp(at, normal, game ? _bloodShape : FallbackShape(), radius, opacity, PaintMode.Full, rotation,
                    game ? _bloodTint : new Il2CppSystem.Nullable<Color>(new Color(0.45f, 0.03f, 0.03f)),
                    game ? _bloodSpacing : 0f, game ? _bloodPixelation : 0f);
                if (result == PaintResult.Painted)
                    _stamped++;
                else if (result == PaintResult.NoSurface)
                    _noSurface++;
                else
                    _refused++;
            }
            catch (Exception e)
            {
                FruktLog.Debug("Blood couldn't go into a wound: " + e.Message);
            }
            finally
            {
                Ours = false;
            }
        }

        // A soft round blot, for blood painted before the game has painted any of its own.
        private static Texture2D FallbackShape()
        {
            if (_fallbackShape != null)
                return _fallbackShape;
            const int size = 32;
            _fallbackShape = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Bunch-A-Stuff blood", hideFlags = HideFlags.DontUnloadUnusedAsset };
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float a = Mathf.Clamp01(1.2f - Mathf.Sqrt(u * u + v * v) * 1.2f);
                _fallbackShape.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
            _fallbackShape.Apply();
            return _fallbackShape;
        }
    }
}
