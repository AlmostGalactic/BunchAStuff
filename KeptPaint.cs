using System;
using System.Collections.Generic;
using System.Linq;
using FruktSharedLibrary.Core;
using FruktSharedLibrary.Interop;
using Il2CppVoxelMeshGeneration.Painting;
using UnityEngine;

namespace BunchAStuff
{
    /// <summary>
    /// The game's own paint on bodies (the bruising round a bullet hole, blood, wounds), remembered so it can be put
    /// back. A bruise changes colour as it heals, so it's taken off the skin and painted again now and then, and
    /// taking it off clears everything painted on that patch of skin. Whatever the game had painted there goes back
    /// on after the bruise, as it was.
    /// </summary>
    internal static class KeptPaint
    {
        private sealed class Stamp
        {
            internal Vector3 Local, LocalNormal;
            internal Texture2D Shape;
            internal float Radius, Opacity, Rotation, Spacing, Pixelation;
            internal Il2CppSystem.Nullable<Color> Tint;
            internal PaintMode Mode;
        }

        /// <summary>
        /// Set while bruises paint or take themselves off: that paint isn't kept (bruises repaint themselves), and
        /// their wiping doesn't count as the game taking paint off. Everything else, the game's blood and the mod's
        /// own blood in wounds, is kept.
        /// </summary>
        internal static bool Bruising;

        private sealed class Skin
        {
            internal VoxelMeshPaintModule Module;
            internal readonly List<Stamp> Stamps = new();
        }

        // A body part holds a few hundred stamps at most worth keeping: blood sprays are many small ones, and the
        // oldest go first.
        private const int MostPerSkin = 400;

        private static readonly Dictionary<IntPtr, Skin> Skins = new();
        internal static int Count { get; private set; }
        internal static int Restored { get; private set; }

        /// <summary>Marks kept on one body part's paint (for the self-test).</summary>
        internal static int On(VoxelMeshPaintModule module)
            => module != null && Skins.TryGetValue(module.Pointer, out var skin) ? skin.Stamps.Count : 0;

        internal static void Create()
        {
            try
            {
                var harmony = new HarmonyLib.Harmony("BunchAStuff.KeptPaint");
                var module = typeof(VoxelMeshPaintModule);
                harmony.Patch(HarmonyLib.AccessTools.Method(module, nameof(VoxelMeshPaintModule.TryStamp)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(KeptPaint), nameof(Stamped)));
                harmony.Patch(HarmonyLib.AccessTools.Method(module, nameof(VoxelMeshPaintModule.TryErase)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(KeptPaint), nameof(Erased)));
                harmony.Patch(HarmonyLib.AccessTools.Method(module, nameof(VoxelMeshPaintModule.ClearPaint)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(KeptPaint), nameof(Cleared)));
            }
            catch (Exception e)
            {
                FruktLog.Warning("Bruises may wipe the game's own marks near them: " + e.Message);
            }
        }

        internal static void Reset()
        {
            Skins.Clear();
            Count = 0;
        }

        private static Skin SkinOf(VoxelMeshPaintModule module, bool make)
        {
            if (Skins.TryGetValue(module.Pointer, out var skin))
            {
                // The game reuses a deleted body's memory: an address can come back as a different body part.
                if (skin.Module.Exists() && skin.Module.Pointer == module.Pointer)
                    return skin;
                Count -= skin.Stamps.Count;
                Skins.Remove(module.Pointer);
            }
            if (!make)
                return null;
            skin = new Skin { Module = module };
            Skins[module.Pointer] = skin;
            return skin;
        }

        private static void Stamped(VoxelMeshPaintModule __instance, Vector3 worldPosition, Vector3 worldNormal, Texture2D coloredShape,
            float radius, float opacity, PaintMode mode, float rotationDegrees, Il2CppSystem.Nullable<Color> tint, float minAnchorSpacing,
            float pixelation)
        {
            if (Bruising || __instance == null || coloredShape == null || radius <= 0f || opacity <= 0f)
                return;
            try
            {
                var skin = SkinOf(__instance, true);
                var t = __instance.transform;
                skin.Stamps.Add(new Stamp
                {
                    Local = t.InverseTransformPoint(worldPosition), LocalNormal = t.InverseTransformDirection(worldNormal),
                    Shape = coloredShape, Radius = radius, Opacity = opacity, Rotation = rotationDegrees, Tint = tint,
                    Spacing = minAnchorSpacing, Pixelation = pixelation, Mode = mode,
                });
                Count++;
                if (skin.Stamps.Count > MostPerSkin)
                {
                    skin.Stamps.RemoveAt(0);
                    Count--;
                }
            }
            catch (Exception e)
            {
                FruktLog.Debug("Remembering paint failed: " + e.Message);
            }
        }

        // The game took paint off itself (washing, healing): what it took off stays off.
        private static void Erased(VoxelMeshPaintModule __instance, Vector3 __0, float __3)
        {
            Vector3 worldPosition = __0;
            float radius = __3;
            if (Bruising || __instance == null)
                return;
            try
            {
                var skin = SkinOf(__instance, false);
                if (skin == null)
                    return;
                // Compared in the world: a body part's own space can be scaled.
                var t = __instance.transform;
                Count -= skin.Stamps.RemoveAll(s => Vector3.Distance(t.TransformPoint(s.Local), worldPosition) < radius + s.Radius * 0.5f);
            }
            catch (Exception e)
            {
                FruktLog.Debug("Forgetting paint failed: " + e.Message);
            }
        }

        private static void Cleared(VoxelMeshPaintModule __instance)
        {
            if (__instance == null || !Skins.TryGetValue(__instance.Pointer, out var skin))
                return;
            Count -= skin.Stamps.Count;
            Skins.Remove(__instance.Pointer);
        }

        /// <summary>
        /// Paints back the game's own marks that reach into a patch of skin that was just cleared (world space).
        /// Call with <see cref="Bruising"/> and <see cref="Gore.Ours"/> set, so it isn't remembered twice or changed.
        /// </summary>
        internal static void Restore(VoxelMeshPaintModule module, Vector3 worldCentre, float radius)
        {
            var skin = SkinOf(module, false);
            if (skin == null)
                return;
            var t = module.transform;
            foreach (var s in skin.Stamps)
            {
                var at = t.TransformPoint(s.Local);
                if (Vector3.Distance(at, worldCentre) > radius + s.Radius || !s.Shape.Exists())
                    continue;
                module.TryStamp(at, t.TransformDirection(s.LocalNormal), s.Shape, s.Radius, s.Opacity,
                    s.Mode, s.Rotation, s.Tint, s.Spacing, s.Pixelation);
                Restored++;
            }
        }
    }
}
