using System.Collections.Generic;
using System.Linq;
using FruktSharedLibrary.Interop;
using UnityEngine;
using Random = UnityEngine.Random;

namespace BunchAStuff
{
    // Blood on clothes, soaking in and spreading. Blood that lands on cloth is liquid: each step a part of it soaks
    // into the voxel it's on and the rest wicks into the cloth round it, mostly downwards, drying as it goes. How
    // soaked a voxel is sets its colour: the cloth's own colour going towards dark blood, so a little blood tints
    // white cloth red and soaks dark jeans nearly black, the way real blood does.
    internal static unsafe partial class Clothes
    {
        // Soaked shades per cloth colour: how soaked a voxel has to be for each, and how far towards blood it goes.
        private const int SoakLevels = 4;
        private static readonly float[] SoakAt = { 0.04f, 0.16f, 0.38f, 0.7f };
        private static readonly float[] SoakTint = { 0.32f, 0.56f, 0.76f, 0.9f };
        private static readonly Color SoakedBlood = Voxels.Hex(0x5A0A0A);

        private const float SpreadEvery = 0.2f;
        // Of the liquid left on a voxel after it soaks some up: how much stays put, and how much is left after drying.
        // Tuned so a wound that keeps bleeding under a shirt grows a stain a hand across in some seconds, longer
        // downwards, rather than stopping at the hole.
        private const float Stays = 0.2f, Dries = 0.94f;
        private const float Absorbs = 0.22f;
        private const float Smallest = 0.015f;
        private const int MostWet = 4000;

        private static float _spread;

        /// <summary>Cloth voxels with blood still spreading, and ones soaked at all (for the self-test).</summary>
        internal static int WetCells => Pieces.Sum(p => p.Wet.Count);
        internal static int SoakedCells => Pieces.Sum(p => p.Soak.Count);
        private static readonly Dictionary<(int, int, int), float> NextWet = new();
        private static readonly (int X, int Y, int Z)[] Neighbours = { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) };

        /// <summary>
        /// Gives a piece's voxels every colour of the outfit, then each cloth colour's soaked shades. Every piece of
        /// an outfit registers them in the same order, so they can all share one material.
        /// </summary>
        private static void AddKeys(Voxels voxels, Dictionary<char, Color> colours)
        {
            foreach (var colour in colours)
                voxels.Key(colour.Key, colour.Value);
            foreach (var colour in colours)
            {
                if (colour.Key == Outfits.Blood || colour.Key == Outfits.DarkBlood)
                    continue;
                for (int level = 1; level <= SoakLevels; level++)
                {
                    float tint = SoakTint[level - 1];
                    // Wet cloth is a little darker too.
                    var soaked = Color.Lerp(colour.Value, SoakedBlood, tint) * (1f - 0.15f * tint);
                    soaked.a = 1f;
                    voxels.Key(SoakKey(colour.Key, level), soaked);
                }
            }
        }

        private static char SoakKey(char cloth, int level) => (char)(0xE000 + cloth * 8 + level);

        private static char ClothOf(char key) => key >= 0xE000 ? (char)((key - 0xE000) / 8) : key;

        /// <summary>Blood lands on a piece: liquid on the cloth round the point, most in the middle.</summary>
        private static bool Wet(Piece piece, Vector3 point, float radius, float opacity)
        {
            var at = CellAt(piece, point);
            // The cloth sits a voxel out from the skin the blood was painted on.
            float reach = radius + Mathf.Max(piece.Cell.x, Mathf.Max(piece.Cell.y, piece.Cell.z));
            int x0 = Mathf.FloorToInt(at.x - reach / piece.Cell.x), x1 = Mathf.CeilToInt(at.x + reach / piece.Cell.x);
            int y0 = Mathf.FloorToInt(at.y - reach / piece.Cell.y), y1 = Mathf.CeilToInt(at.y + reach / piece.Cell.y);
            int z0 = Mathf.FloorToInt(at.z - reach / piece.Cell.z), z1 = Mathf.CeilToInt(at.z + reach / piece.Cell.z);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 20000)
                return false;
            float strength = Mathf.Clamp01(opacity * 1.5f);
            bool any = false;
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            for (int z = z0; z <= z1; z++)
            {
                if (!piece.V.Has(x, y, z))
                    continue;
                float d = Vector3.Scale(new Vector3(x, y, z) - at, piece.Cell).magnitude / reach;
                if (d > 1f)
                    continue;
                // Uneven, so the splash has a ragged edge before it starts to spread.
                float amount = strength * (1.1f - d) * Random.Range(0.6f, 1.4f);
                var cell = (x, y, z);
                // Some soaks in at once, so a splash shows straight away; the rest spreads from there.
                Soak(piece, cell, amount * 0.35f);
                if (piece.Wet.Count < MostWet || piece.Wet.ContainsKey(cell))
                    piece.Wet[cell] = piece.Wet.TryGetValue(cell, out float wet) ? wet + amount * 0.9f : amount * 0.9f;
                any = true;
            }
            return any;
        }

        /// <summary>A voxel takes up some blood; its shade changes when it's soaked enough for the next one.</summary>
        private static void Soak(Piece piece, (int X, int Y, int Z) cell, float amount)
        {
            piece.Soak.TryGetValue(cell, out float before);
            float after = Mathf.Min(1f, before + amount);
            piece.Soak[cell] = after;
            int was = LevelOf(before), now = LevelOf(after);
            if (now == was)
                return;
            char key = piece.V.At(cell.X, cell.Y, cell.Z);
            // Not cloth any more, or the torn edge's own blood.
            if (key == ' ' || key == Outfits.Blood || key == Outfits.DarkBlood)
                return;
            piece.V.Paint(cell.X, cell.X, cell.Y, cell.Y, cell.Z, cell.Z, SoakKey(ClothOf(key), now));
            piece.Stained = true;
            BloodStamps++;
        }

        private static int LevelOf(float soak)
        {
            int level = 0;
            while (level < SoakLevels && soak >= SoakAt[level])
                level++;
            return level;
        }

        /// <summary>Every few frames: wet cloth soaks some up, and the rest runs into the cloth next to it.</summary>
        private static void Spread()
        {
            foreach (var piece in Pieces)
            {
                if (piece.Wet.Count == 0)
                    continue;
                if (Clock.Elapsed.TotalMilliseconds >= BudgetMs)
                    return;
                if (!piece.Object.Exists())
                {
                    piece.Wet.Clear();
                    continue;
                }
                // Which way is down, in the piece's own grid.
                var down = piece.Object.transform.InverseTransformDirection(Vector3.down);
                down = new Vector3(down.x / piece.Cell.x, down.y / piece.Cell.y, down.z / piece.Cell.z).normalized;
                NextWet.Clear();
                foreach (var (cell, wet) in piece.Wet)
                {
                    piece.Soak.TryGetValue(cell, out float soaked);
                    float taken = Mathf.Min(wet * Absorbs, 1f - soaked);
                    if (taken > 0f)
                        Soak(piece, cell, taken);
                    float left = (wet - taken) * Dries;
                    if (left < Smallest)
                        continue;
                    Add(NextWet, cell, left * Stays);
                    // The rest runs to the cloth next to it: most downhill, some sideways, a little up.
                    float total = 0f;
                    foreach (var n in Neighbours)
                    {
                        if (piece.V.Has(cell.Item1 + n.X, cell.Item2 + n.Y, cell.Item3 + n.Z))
                            total += Flow(n, down);
                    }
                    if (total <= 0f)
                    {
                        Add(NextWet, cell, left * (1f - Stays));
                        continue;
                    }
                    foreach (var n in Neighbours)
                    {
                        var next = (cell.Item1 + n.X, cell.Item2 + n.Y, cell.Item3 + n.Z);
                        if (piece.V.Has(next.Item1, next.Item2, next.Item3))
                            Add(NextWet, next, left * (1f - Stays) * Flow(n, down) / total);
                    }
                }
                piece.Wet.Clear();
                foreach (var (cell, wet) in NextWet)
                {
                    if (wet >= Smallest && piece.Wet.Count < MostWet)
                        piece.Wet[cell] = wet;
                }
            }
        }

        private static float Flow((int X, int Y, int Z) n, Vector3 down)
        {
            float along = n.X * down.x + n.Y * down.y + n.Z * down.z;
            return Mathf.Max(0.1f, 1f + 2.2f * Mathf.Max(0f, along) - 0.7f * Mathf.Max(0f, -along));
        }

        private static void Add(Dictionary<(int, int, int), float> map, (int, int, int) cell, float amount)
            => map[cell] = map.TryGetValue(cell, out float had) ? had + amount : amount;
    }
}
