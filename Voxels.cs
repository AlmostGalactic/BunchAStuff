using System;
using System.Collections.Generic;
using FruktSharedLibrary.Utilities;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BunchAStuff
{
    /// <summary>
    /// A model made of voxels, built in code and turned into one mesh with only the outside faces. The game's own
    /// guns are voxel meshes about one centimetre to a voxel, so these are made at the same size. Coordinates are in
    /// voxels: x across, y up, z forward along the barrel, and the model's origin (0, 0, 0) is where the hand holds it.
    /// </summary>
    internal sealed class Voxels
    {
        /// <summary>The size of one voxel in metres, the same as the game's guns.</summary>
        internal const float Size = 0.01f;

        /// <summary>Every colour comes in this many slightly different tones, so flat areas don't look printed on.</summary>
        private const int Tones = 3;
        private static readonly float[] ToneBrightness = { 0.93f, 1f, 1.07f };

        private readonly Dictionary<(int X, int Y, int Z), char> _cells = new();
        private readonly HashSet<(int X, int Y, int Z)> _hidden = new();
        private Func<int, int, int, bool> _hiddenWhere;
        private readonly Dictionary<char, int> _keyIndex = new();
        // Scratch grid for BuildMesh, shared by every build (they all run on the main thread).
        private static int[] _dense = new int[0];
        private readonly List<(Color Color, bool Glow)> _palette = new();

        // ------------------------------------------------------------ colours

        /// <summary>Gives a letter a colour. <paramref name="glow"/> makes it light up on its own.</summary>
        internal Voxels Key(char key, Color color, bool glow = false)
        {
            if (_keyIndex.TryGetValue(key, out int existing))
            {
                _palette[existing] = (color, glow);
                return this;
            }
            _keyIndex[key] = _palette.Count;
            _palette.Add((color, glow));
            return this;
        }

        internal static Color Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);

        // ------------------------------------------------------------ shapes

        internal Voxels Set(int x, int y, int z, char key)
        {
            if (!_keyIndex.ContainsKey(key))
                throw new ArgumentException($"'{key}' has no colour.");
            _cells[(x, y, z)] = key;
            return this;
        }

        internal Voxels Clear(int x, int y, int z)
        {
            _cells.Remove((x, y, z));
            return this;
        }

        /// <summary>A solid block, both corners included.</summary>
        internal Voxels Box(int x0, int x1, int y0, int y1, int z0, int z1, char key)
        {
            for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
            for (int z = Math.Min(z0, z1); z <= Math.Max(z0, z1); z++)
                Set(x, y, z, key);
            return this;
        }

        /// <summary>Takes a block away.</summary>
        internal Voxels Carve(int x0, int x1, int y0, int y1, int z0, int z1)
        {
            for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
            for (int z = Math.Min(z0, z1); z <= Math.Max(z0, z1); z++)
                _cells.Remove((x, y, z));
            return this;
        }

        /// <summary>
        /// A block that leans: each row going down shifts the block along z by <paramref name="dzPerRow"/> voxels
        /// (the top row is at <paramref name="y1"/>). For grips and curved magazines.
        /// </summary>
        internal Voxels Lean(int x0, int x1, int y0, int y1, int z0, int z1, float dzPerRow, char key)
        {
            for (int y = Math.Max(y0, y1); y >= Math.Min(y0, y1); y--)
            {
                int shift = (int)Math.Round((Math.Max(y0, y1) - y) * dzPerRow);
                Box(x0, x1, y, y, z0 + shift, z1 + shift, key);
            }
            return this;
        }

        /// <summary>A cylinder along z (a barrel). <paramref name="inner"/> makes it hollow.</summary>
        internal Voxels Tube(float cx, float cy, int z0, int z1, float radius, char key, float inner = 0f)
        {
            int r = (int)Math.Ceiling(radius);
            for (int x = (int)Math.Floor(cx) - r - 1; x <= (int)Math.Ceiling(cx) + r + 1; x++)
            for (int y = (int)Math.Floor(cy) - r - 1; y <= (int)Math.Ceiling(cy) + r + 1; y++)
            {
                float d = (float)Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d > radius + 0.01f || (inner > 0f && d < inner - 0.01f))
                    continue;
                for (int z = Math.Min(z0, z1); z <= Math.Max(z0, z1); z++)
                    Set(x, y, z, key);
            }
            return this;
        }

        /// <summary>A cylinder along x (a dial, a wheel seen from the side).</summary>
        internal Voxels Disc(int x0, int x1, float cy, float cz, float radius, char key, float inner = 0f)
        {
            int r = (int)Math.Ceiling(radius);
            for (int y = (int)Math.Floor(cy) - r - 1; y <= (int)Math.Ceiling(cy) + r + 1; y++)
            for (int z = (int)Math.Floor(cz) - r - 1; z <= (int)Math.Ceiling(cz) + r + 1; z++)
            {
                float d = (float)Math.Sqrt((y - cy) * (y - cy) + (z - cz) * (z - cz));
                if (d > radius + 0.01f || (inner > 0f && d < inner - 0.01f))
                    continue;
                for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
                    Set(x, y, z, key);
            }
            return this;
        }

        /// <summary>A cylinder along y (a can, a tank standing up).</summary>
        internal Voxels Post(float cx, float cz, int y0, int y1, float radius, char key, float inner = 0f)
        {
            int r = (int)Math.Ceiling(radius);
            for (int x = (int)Math.Floor(cx) - r - 1; x <= (int)Math.Ceiling(cx) + r + 1; x++)
            for (int z = (int)Math.Floor(cz) - r - 1; z <= (int)Math.Ceiling(cz) + r + 1; z++)
            {
                float d = (float)Math.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                if (d > radius + 0.01f || (inner > 0f && d < inner - 0.01f))
                    continue;
                for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
                    Set(x, y, z, key);
            }
            return this;
        }

        internal Voxels Ball(float cx, float cy, float cz, float radius, char key)
        {
            int r = (int)Math.Ceiling(radius);
            for (int x = (int)Math.Floor(cx) - r - 1; x <= (int)Math.Ceiling(cx) + r + 1; x++)
            for (int y = (int)Math.Floor(cy) - r - 1; y <= (int)Math.Ceiling(cy) + r + 1; y++)
            for (int z = (int)Math.Floor(cz) - r - 1; z <= (int)Math.Ceiling(cz) + r + 1; z++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) + (z - cz) * (z - cz) <= radius * radius + 0.01f)
                    Set(x, y, z, key);
            }
            return this;
        }

        /// <summary>A one-voxel line between two points.</summary>
        internal Voxels Rod(int x0, int y0, int z0, int x1, int y1, int z1, char key, int thickness = 1)
        {
            int steps = Math.Max(Math.Abs(x1 - x0), Math.Max(Math.Abs(y1 - y0), Math.Abs(z1 - z0)));
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 0f : i / (float)steps;
                int x = (int)Math.Round(x0 + (x1 - x0) * t);
                int y = (int)Math.Round(y0 + (y1 - y0) * t);
                int z = (int)Math.Round(z0 + (z1 - z0) * t);
                Box(x, x + thickness - 1, y, y + thickness - 1, z, z, key);
            }
            return this;
        }

        /// <summary>Paints every voxel inside a block that is already there (for panels, stripes and wear).</summary>
        internal Voxels Paint(int x0, int x1, int y0, int y1, int z0, int z1, char key)
        {
            for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
            for (int z = Math.Min(z0, z1); z <= Math.Max(z0, z1); z++)
            {
                if (_cells.ContainsKey((x, y, z)))
                    _cells[(x, y, z)] = key;
            }
            return this;
        }

        /// <summary>
        /// A MagicaVoxel model from the mod's Models folder (embedded in the mod), e.g. "car" for Models\car.vox.
        /// MagicaVoxel's up (z) becomes y and its y becomes z (forward). The model is centred across and along;
        /// up, it stands on y 0, or is centred too with <paramref name="centreUp"/>. Colours with MagicaVoxel's Emit
        /// material glow.
        /// </summary>
        internal static Voxels LoadVox(string name, bool centreUp = false)
        {
            using var stream = typeof(Voxels).Assembly.GetManifestResourceStream("BunchAStuff.Models." + name + ".vox")
                ?? throw new ArgumentException($"No model called '{name}'.");
            using var reader = new System.IO.BinaryReader(stream);
            if (new string(reader.ReadChars(4)) != "VOX ")
                throw new InvalidOperationException($"'{name}.vox' isn't a MagicaVoxel file.");
            reader.ReadInt32();                                  // version
            reader.ReadChars(4);                                 // MAIN
            reader.ReadInt32();
            long end = stream.Position + 4 + reader.ReadInt32();

            int sx = 0, sy = 0, sz = 0;
            byte[] cells = null;
            var colours = new uint[256];
            bool haveColours = false;
            var glow = new bool[256];
            while (stream.Position < end)
            {
                string id = new string(reader.ReadChars(4));
                int size = reader.ReadInt32();
                reader.ReadInt32();                              // children (none inside MAIN's children)
                long next = stream.Position + size;
                switch (id)
                {
                    case "SIZE" when cells == null:
                        sx = reader.ReadInt32(); sy = reader.ReadInt32(); sz = reader.ReadInt32();
                        break;
                    case "XYZI" when cells == null:
                        cells = reader.ReadBytes(reader.ReadInt32() * 4);
                        break;
                    case "RGBA":
                        for (int i = 0; i < 256; i++)
                            colours[(i + 1) & 255] = reader.ReadUInt32();
                        haveColours = true;
                        break;
                    case "MATL":
                        int material = reader.ReadInt32();
                        int pairs = reader.ReadInt32();
                        for (int i = 0; i < pairs; i++)
                        {
                            string key = new string(reader.ReadChars(reader.ReadInt32()));
                            string value = new string(reader.ReadChars(reader.ReadInt32()));
                            if (key == "_type" && value == "_emit" && material is > 0 and < 256)
                                glow[material] = true;
                        }
                        break;
                }
                stream.Position = next;
            }
            if (cells == null)
                throw new InvalidOperationException($"'{name}.vox' has no voxels.");
            if (!haveColours)
                throw new InvalidOperationException($"'{name}.vox' has no palette of its own; save it with one.");

            var v = new Voxels();
            int ox = -(sx / 2), oz = -(sy / 2), oy = centreUp ? -(sz / 2) : 0;
            for (int i = 0; i < cells.Length; i += 4)
            {
                int index = cells[i + 3];
                char key = (char)(0x100 + index);
                if (!v._keyIndex.ContainsKey(key))
                {
                    uint c = colours[index];
                    v.Key(key, new Color((c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f), glow[index]);
                }
                v._cells[(cells[i] + ox, cells[i + 2] + oy, cells[i + 1] + oz)] = key;
            }
            return v;
        }

        /// <summary>Copies everything on the +x side onto the -x side, so a model only has to be built once.</summary>
        internal Voxels MirrorX()
        {
            foreach (var cell in new List<KeyValuePair<(int X, int Y, int Z), char>>(_cells))
            {
                if (cell.Key.X > 0)
                    _cells[(-cell.Key.X, cell.Key.Y, cell.Key.Z)] = cell.Value;
            }
            return this;
        }

        internal bool Has(int x, int y, int z) => _cells.ContainsKey((x, y, z));

        /// <summary>The colour letter at a voxel, or a space for none.</summary>
        internal char At(int x, int y, int z) => _cells.TryGetValue((x, y, z), out var key) ? key : (char)32;

        /// <summary>Every voxel there is.</summary>
        internal IEnumerable<(int X, int Y, int Z)> Cells => _cells.Keys;

        /// <summary>
        /// Replaces everything marked hidden with whatever the test says is filled, asked as the mesh is built. Faces
        /// against those cells are left out.
        /// </summary>
        internal Voxels HideWhere(Func<int, int, int, bool> filled)
        {
            _hidden.Clear();
            _hiddenWhere = filled;
            return this;
        }

        /// <summary>
        /// Marks a block as filled by something else (the body under a piece of clothing): nothing is drawn there,
        /// and faces against it are left out.
        /// </summary>
        internal Voxels Hide(int x0, int x1, int y0, int y1, int z0, int z1)
        {
            for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
            for (int z = Math.Min(z0, z1); z <= Math.Max(z0, z1); z++)
                _hidden.Add((x, y, z));
            return this;
        }

        internal int Count => _cells.Count;

        // ------------------------------------------------------------ the mesh

        private static readonly Dictionary<string, Material> Materials = new();

        /// <summary>The finished model: one object, one mesh, one material. Inactive, ready to be put in a hand.</summary>
        internal GameObject Build(string name)
        {
            var root = new GameObject(name);
            root.SetActive(false);
            Object.DontDestroyOnLoad(root);
            var mesh = BuildMesh(name);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = BuildMaterial(name);
            renderer.shadowCastingMode = ShadowCastingMode.On;
            return root;
        }

        // Shared by every build, so rebuilding a mesh allocates nothing new on the managed side.
        private static readonly List<Vector3> BuildVertices = new(), BuildNormals = new();
        private static readonly List<Vector2> BuildUvs = new();
        private static readonly List<int> BuildTriangles = new();
        private static int[] _mask = new int[0];

        /// <summary>
        /// The shading pattern repeats every this many voxels. Faces are joined into bigger rectangles, but never
        /// across a tile's edge, so each voxel still shows its own tone from the colours texture.
        /// </summary>
        private const int Tile = 16;

        /// <summary>
        /// The model as a mesh with only the outside faces. Neighbouring faces of the same colour are joined into
        /// rectangles, which draws the same picture with a fraction of the vertices. Given a mesh, it's filled again
        /// in place (for a model that changes, like torn clothes) instead of a new one being made.
        /// </summary>
        internal Mesh BuildMesh(string name, Mesh into = null, bool coloursOnly = false)
        {
            var vertices = BuildVertices;
            var normals = BuildNormals;
            var uvs = BuildUvs;
            var triangles = BuildTriangles;
            vertices.Clear();
            normals.Clear();
            uvs.Clear();
            triangles.Clear();

            if (_cells.Count > 0)
            {
                int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
                foreach (var (x, y, z) in _cells.Keys)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                }
                var min = new[] { minX, minY, minZ };
                var max = new[] { maxX, maxY, maxZ };
                float width = _palette.Count * Tile;
                var cell = new int[3];

                // A dense copy of the grid, one voxel of margin all round, so the face test below is array lookups
                // rather than several dictionary lookups per position: each cell holds its colour (palette index + 1),
                // 0 for empty, or -1 for empty but hidden (a face against it isn't drawn).
                int sx = maxX - minX + 3, sy = maxY - minY + 3, sz = maxZ - minZ + 3;
                int total = sx * sy * sz;
                if (_dense.Length < total)
                    _dense = new int[total];
                var dense = _dense;
                Array.Clear(dense, 0, total);
                var hiddenWhere = _hiddenWhere;
                if (_hidden.Count > 0 || hiddenWhere != null)
                {
                    for (int x = minX - 1; x <= maxX + 1; x++)
                    for (int y = minY - 1; y <= maxY + 1; y++)
                    for (int z = minZ - 1; z <= maxZ + 1; z++)
                    {
                        if (_hidden.Contains((x, y, z)) || (hiddenWhere != null && hiddenWhere(x, y, z)))
                            dense[((x - minX + 1) * sy + (y - minY + 1)) * sz + (z - minZ + 1)] = -1;
                    }
                }
                foreach (var pair in _cells)
                {
                    var (x, y, z) = pair.Key;
                    dense[((x - minX + 1) * sy + (y - minY + 1)) * sz + (z - minZ + 1)] = _keyIndex[pair.Value] + 1;
                }
                var stride = new[] { sy * sz, sz, 1 };

                for (int d = 0; d < 3; d++)
                {
                    // Faces looking along axis d; the rectangles are laid out over the other two, u and v.
                    int ua = (d + 1) % 3, va = (d + 2) % 3;
                    int lu = max[ua] - min[ua] + 1, lv = max[va] - min[va] + 1;
                    if (_mask.Length < lu * lv)
                        _mask = new int[lu * lv];
                    var mask = _mask;
                    foreach (int sign in new[] { 1, -1 })
                    {
                        var normal = Vector3.zero;
                        normal[d] = sign;
                        for (int slice = min[d]; slice <= max[d]; slice++)
                        {
                            // Which voxels in this slice show a face this way, by colour (0 for none).
                            bool any = false;
                            for (int v = 0; v < lv; v++)
                            for (int u = 0; u < lu; u++)
                            {
                                cell[d] = slice;
                                cell[ua] = min[ua] + u;
                                cell[va] = min[va] + v;
                                int at = ((cell[0] - minX + 1) * sy + (cell[1] - minY + 1)) * sz + (cell[2] - minZ + 1);
                                int m = dense[at];
                                // A face shows where a voxel's neighbour this way is empty and not hidden.
                                if (m > 0 && dense[at + sign * stride[d]] == 0)
                                    any = true;
                                else
                                    m = 0;
                                mask[v * lu + u] = m;
                            }
                            if (!any)
                                continue;
                            float plane = (slice + 0.5f * sign) * Size;
                            for (int v = 0; v < lv; v++)
                            for (int u = 0; u < lu;)
                            {
                                int m = mask[v * lu + u];
                                if (m == 0)
                                {
                                    u++;
                                    continue;
                                }
                                // Grow the rectangle along u, then along v, while the colour holds and it stays in
                                // one tile of the pattern.
                                int au = min[ua] + u, av = min[va] + v;
                                int tileU = FloorTile(au), tileV = FloorTile(av);
                                int w = 1;
                                while (u + w < lu && mask[v * lu + u + w] == m && FloorTile(au + w) == tileU)
                                    w++;
                                int h = 1;
                                while (v + h < lv && FloorTile(av + h) == tileV)
                                {
                                    bool row = true;
                                    for (int k = 0; k < w && row; k++)
                                        row = mask[(v + h) * lu + u + k] == m;
                                    if (!row)
                                        break;
                                    h++;
                                }
                                for (int dv = 0; dv < h; dv++)
                                for (int du = 0; du < w; du++)
                                    mask[(v + dv) * lu + u + du] = 0;

                                float u0 = (au - 0.5f) * Size, u1 = (au + w - 0.5f) * Size;
                                float v0 = (av - 0.5f) * Size, v1 = (av + h - 0.5f) * Size;
                                float tu0 = ((m - 1) * Tile + (au - tileU)) / width, tu1 = ((m - 1) * Tile + (au + w - tileU)) / width;
                                float tv0 = (av - tileV) / (float)Tile, tv1 = (av + h - tileV) / (float)Tile;
                                int first = vertices.Count;
                                Corner(vertices, uvs, d, ua, va, plane, u0, v0, tu0, tv0);
                                Corner(vertices, uvs, d, ua, va, plane, u1, v0, tu1, tv0);
                                Corner(vertices, uvs, d, ua, va, plane, u1, v1, tu1, tv1);
                                Corner(vertices, uvs, d, ua, va, plane, u0, v1, tu0, tv1);
                                for (int c = 0; c < 4; c++)
                                    normals.Add(normal);
                                // Wound so the front faces outwards: u then v goes round the +d axis.
                                if (sign > 0)
                                {
                                    triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
                                    triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 3);
                                }
                                else
                                {
                                    triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 1);
                                    triangles.Add(first); triangles.Add(first + 3); triangles.Add(first + 2);
                                }
                                u += w;
                            }
                        }
                    }
                }
            }

            var mesh = into != null ? into : new Mesh { name = name };
            mesh.Clear();
            mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = vertices.ToArray();
            mesh.normals = normals.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int FloorTile(int a) => (int)Math.Floor(a / (double)Tile) * Tile;

        private static void Corner(List<Vector3> vertices, List<Vector2> uvs, int d, int ua, int va, float plane, float u, float v, float tu, float tv)
        {
            var at = Vector3.zero;
            at[d] = plane;
            at[ua] = u;
            at[va] = v;
            vertices.Add(at);
            uvs.Add(new Vector2(tu, tv));
        }

        // The tone of each voxel in the repeating pattern.
        private static int ToneAt(int u, int v) => (((u * 73856093) ^ (v * 19349663) ^ 83492791) & int.MaxValue) % Tones;

        internal Material BuildMaterial(string name)
        {
            // Each colour gets a tile of the shading pattern: every voxel one of its tones.
            int width = Math.Max(1, _palette.Count) * Tile;
            var colours = new Texture2D(width, Tile, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = name + " colours" };
            var glow = new Texture2D(width, Tile, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = name + " glow" };
            bool anyGlow = false;
            for (int i = 0; i < _palette.Count; i++)
            {
                var c = _palette[i].Color;
                anyGlow |= _palette[i].Glow;
                for (int v = 0; v < Tile; v++)
                for (int u = 0; u < Tile; u++)
                {
                    float b = ToneBrightness[ToneAt(u, v)];
                    var tinted = new Color(Mathf.Clamp01(c.r * b), Mathf.Clamp01(c.g * b), Mathf.Clamp01(c.b * b), 1f);
                    colours.SetPixel(i * Tile + u, v, tinted);
                    glow.SetPixel(i * Tile + u, v, _palette[i].Glow ? tinted : Color.black);
                }
            }
            colours.Apply();
            glow.Apply();
            colours.hideFlags = HideFlags.HideAndDontSave;
            glow.hideFlags = HideFlags.HideAndDontSave;

            var material = Meshes.CreateMaterial(colours, Color.white);
            material.hideFlags = HideFlags.DontUnloadUnusedAsset;
            material.name = name;
            // Matte, like the game's own guns.
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", 0.12f);
            if (material.HasProperty("_Metallic"))
                material.SetFloat("_Metallic", 0f);
            if (anyGlow)
            {
                material.EnableKeyword("_EMISSION");
                material.SetTexture("_EmissionMap", glow);
                material.SetColor("_EmissionColor", Color.white * 1.6f);
            }
            return material;
        }

        private readonly struct Face
        {
            internal Face(Vector3Int normal, params Vector3Int[] corners)
            {
                Normal = normal;
                Corners = corners;
            }

            internal Vector3Int Normal { get; }
            internal Vector3Int[] Corners { get; }
        }

        // Corners go round so that the cross product of the first two edges points along the normal, which is the
        // front of a face in Unity. They're written for a cube from 0 to 1 and moved half a voxel when the mesh is
        // made, so voxel (x, y, z) is centred on (x, y, z).
        private static readonly Face[] Faces = BuildFaces();

        private static Face[] BuildFaces()
        {
            Face Make(int nx, int ny, int nz, params int[][] corners)
            {
                var list = new Vector3Int[corners.Length];
                for (int i = 0; i < corners.Length; i++)
                    list[i] = new Vector3Int(corners[i][0], corners[i][1], corners[i][2]);
                return new Face(new Vector3Int(nx, ny, nz), list);
            }

            return new[]
            {
                Make(1, 0, 0, new[] { 1, 0, 0 }, new[] { 1, 1, 0 }, new[] { 1, 1, 1 }, new[] { 1, 0, 1 }),
                Make(-1, 0, 0, new[] { 0, 0, 1 }, new[] { 0, 1, 1 }, new[] { 0, 1, 0 }, new[] { 0, 0, 0 }),
                Make(0, 1, 0, new[] { 0, 1, 0 }, new[] { 0, 1, 1 }, new[] { 1, 1, 1 }, new[] { 1, 1, 0 }),
                Make(0, -1, 0, new[] { 0, 0, 1 }, new[] { 0, 0, 0 }, new[] { 1, 0, 0 }, new[] { 1, 0, 1 }),
                Make(0, 0, 1, new[] { 1, 0, 1 }, new[] { 1, 1, 1 }, new[] { 0, 1, 1 }, new[] { 0, 0, 1 }),
                Make(0, 0, -1, new[] { 0, 0, 0 }, new[] { 0, 1, 0 }, new[] { 1, 1, 0 }, new[] { 1, 0, 0 }),
            };
        }
    }
}
