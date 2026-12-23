using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FarBases.Client
{
    // A piece's "clay" model: the meshes of its simplest level of detail, each drawn in one flat colour, the average
    // colour of the texture it normally wears. Built once per kind of piece, on first need.
    public sealed class ClayModel
    {
        public struct Part
        {
            public Mesh Mesh;
            public int Submesh;
            public Matrix4x4 Local;
            public Material Material;
        }

        public readonly List<Part> Parts = new List<Part>();
        public string Name = "unknown prefab";
        // From the prefab's largest level-of-detail group: its size in metres and the screen height share below which
        // Unity stops drawing it. Zero when the piece has no group, so the game draws it at any distance.
        public float LodSize;
        public float LodCullHeight;
        public string SourceShaders = "";
        public int Triangles;
        public Vector3 PrefabScale = Vector3.one;
        // The game keeps distant objects instantiated farther out than ordinary ones.
        public bool Distant;
    }

    public sealed class ClayModels
    {
        const int ColorSteps = 24;
        const int SampleSize = 16;
        static readonly string[] ShaderNames = { "Standard", "Legacy Shaders/Diffuse", "Diffuse" };

        readonly Dictionary<int, ClayModel> models = new Dictionary<int, ClayModel>();
        readonly Dictionary<int, Color> materialColors = new Dictionary<int, Color>();
        readonly Dictionary<Color32, Material> clayMaterials = new Dictionary<Color32, Material>();
        Shader shader;
        Material template;
        Texture2D white;
        bool shaderChosen;
        RenderTexture sampleTarget;
        Texture2D sampleRead;
        float brightness = -1f;

        public int Count => models.Count;
        public int MaterialCount => clayMaterials.Count;
        public string ShaderName => shader != null ? shader.name : "none";
        public bool InstancingSafe { get; private set; }

        public bool TryGet(int prefab, out ClayModel model) => models.TryGetValue(prefab, out model);
        public IEnumerable<ClayModel> All => models.Values;

        public ClayModel Build(int prefab)
        {
            if (models.TryGetValue(prefab, out var model)) return model;
            model = new ClayModel();
            models[prefab] = model;
            var go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            if (go == null || !ChooseShader()) return model;

            model.Name = go.name;
            var root = go.transform;
            model.PrefabScale = root.localScale;
            var view = go.GetComponent<ZNetView>();
            model.Distant = view != null && view.m_distant;
            var toRoot = root.worldToLocalMatrix;
            foreach (var group in go.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                if (lods.Length == 0 || group.size < model.LodSize) continue;
                model.LodSize = group.size;
                model.LodCullHeight = lods[lods.Length - 1].screenRelativeTransitionHeight;
            }
            foreach (var renderer in DrawnRenderers(go))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                var local = toRoot * renderer.transform.localToWorldMatrix;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < mesh.subMeshCount && i < materials.Length; i++)
                {
                    if (materials[i] == null) continue;
                    string described = $"{materials[i].shader.name} (instancing {(materials[i].enableInstancing ? "on" : "off")})";
                    if (!model.SourceShaders.Contains(described)) model.SourceShaders += (model.SourceShaders.Length > 0 ? ", " : "") + described;
                    model.Parts.Add(new ClayModel.Part { Mesh = mesh, Submesh = i, Local = local, Material = ClayMaterial(AverageColor(materials[i])) });
                    if (mesh.isReadable) model.Triangles += (int)mesh.GetIndexCount(i) / 3;
                }
            }
            return model;
        }

        // The renderers the piece shows when intact and far away: active ones, from the last level of detail where a
        // level-of-detail group covers them, without shadow-only helpers.
        static IEnumerable<MeshRenderer> DrawnRenderers(GameObject go)
        {
            var root = go.transform;
            var inGroup = new HashSet<Renderer>();
            var lowest = new HashSet<Renderer>();
            foreach (var group in go.GetComponentsInChildren<LODGroup>(true))
            {
                if (!ActiveInPrefab(group.transform, root)) continue;
                var lods = group.GetLODs();
                for (int i = 0; i < lods.Length; i++)
                    foreach (var r in lods[i].renderers) if (r != null) inGroup.Add(r);
                for (int i = lods.Length - 1; i >= 0; i--)
                {
                    int found = 0;
                    foreach (var r in lods[i].renderers) if (r != null) { lowest.Add(r); found++; }
                    if (found > 0) break;
                }
            }

            foreach (var renderer in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!renderer.enabled || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                if (!ActiveInPrefab(renderer.transform, root)) continue;
                if (inGroup.Contains(renderer) && !lowest.Contains(renderer)) continue;
                yield return renderer;
            }
        }

        // A prefab is not in a scene, so activeInHierarchy says nothing; walk the parents instead.
        static bool ActiveInPrefab(Transform t, Transform root)
        {
            for (; t != null; t = t.parent)
            {
                if (t == root) return true;
                if (!t.gameObject.activeSelf) return false;
            }
            return true;
        }

        // The clay materials copy a real piece material, because Valheim's build keeps the instanced variant only of
        // shaders the game itself draws with instancing; Unity's built-in shaders draw nothing when instanced there.
        static readonly string[] TemplatePrefabs = { "woodwall", "wood_floor", "stone_wall_4x2" };
        const string PieceShader = "Custom/Piece";

        bool ChooseShader()
        {
            if (shaderChosen) return shader != null;
            shaderChosen = true;
            foreach (var name in TemplatePrefabs)
            {
                var prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(name) : null;
                if (prefab == null) continue;
                foreach (var renderer in prefab.GetComponentsInChildren<MeshRenderer>(true))
                foreach (var source in renderer.sharedMaterials)
                {
                    if (source == null || source.shader.name != PieceShader || !source.enableInstancing) continue;
                    template = PlainCopy(source);
                    shader = template.shader;
                    InstancingSafe = true;
                    Plugin.Log.LogInfo($"Distant bases are drawn with the game's '{shader.name}' shader, from {name}; GPU instancing {(SystemInfo.supportsInstancing ? "available" : "NOT available")}.");
                    return true;
                }
            }
            foreach (var name in ShaderNames)
            {
                shader = Shader.Find(name);
                if (shader != null) break;
            }
            InstancingSafe = false;
            if (shader == null) Plugin.Log.LogError($"Neither the game's {PieceShader} shader nor any of {string.Join(", ", ShaderNames)} was found, so distant bases cannot be drawn.");
            else Plugin.Log.LogWarning($"The game's {PieceShader} shader was not found; distant bases are drawn with '{shader.name}', one piece per draw call, which is slower.");
            return shader != null;
        }

        // The source material with every texture removed but a white main texture, so its colour alone shows.
        Material PlainCopy(Material source)
        {
            if (white == null)
            {
                white = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "FarBasesWhite" };
                white.SetPixel(0, 0, Color.white);
                white.Apply();
            }
            var copy = new Material(source) { name = "FarBasesClayTemplate", enableInstancing = true };
            var s = copy.shader;
            for (int i = 0; i < s.GetPropertyCount(); i++)
            {
                if (s.GetPropertyType(i) != ShaderPropertyType.Texture) continue;
                string property = s.GetPropertyName(i);
                copy.SetTexture(property, property == "_MainTex" ? white : null);
            }
            return copy;
        }

        Material ClayMaterial(Color color)
        {
            float b = Settings.Brightness.Value;
            var key = (Color32)new Color(Quantize(color.r * b), Quantize(color.g * b), Quantize(color.b * b), 1f);
            if (clayMaterials.TryGetValue(key, out var material)) return material;
            material = template != null ? new Material(template) : new Material(shader);
            material.name = $"FarBasesClay_{key.r}_{key.g}_{key.b}";
            material.color = key;
            material.enableInstancing = true;
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", 0f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            clayMaterials[key] = material;
            return material;
        }

        static float Quantize(float v) => Mathf.Clamp01(Mathf.Round(v * ColorSteps) / ColorSteps);

        // Game textures are not readable from the CPU, so the texture is drawn small into a render texture and read
        // back from there.
        Color AverageColor(Material material)
        {
            int id = material.GetInstanceID();
            if (materialColors.TryGetValue(id, out var cached)) return cached;

            var tint = material.HasProperty("_Color") ? material.color : Color.white;
            var color = tint;
            var texture = material.HasProperty("_MainTex") ? material.mainTexture as Texture2D : null;
            if (texture != null)
            {
                if (sampleTarget == null)
                {
                    sampleTarget = new RenderTexture(SampleSize, SampleSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    sampleRead = new Texture2D(SampleSize, SampleSize, TextureFormat.RGBA32, false);
                }
                var previous = RenderTexture.active;
                Graphics.Blit(texture, sampleTarget);
                RenderTexture.active = sampleTarget;
                sampleRead.ReadPixels(new Rect(0, 0, SampleSize, SampleSize), 0, 0, false);
                RenderTexture.active = previous;
                Color sum = Color.clear;
                float weight = 0f;
                foreach (var pixel in sampleRead.GetPixels())
                {
                    // Cut-out parts (leaves on a roof, holes in a fence) are transparent and should not darken it.
                    sum += pixel * pixel.a;
                    weight += pixel.a;
                }
                if (weight > 0.01f) color = new Color(sum.r / weight * tint.r, sum.g / weight * tint.g, sum.b / weight * tint.b, 1f);
            }
            materialColors[id] = color;
            return color;
        }

        // Brightness applies when a material is made, so a change throws away the models and materials made so far.
        public bool CheckBrightness()
        {
            if (Mathf.Approximately(brightness, Settings.Brightness.Value)) return false;
            bool hadAny = brightness >= 0f;
            brightness = Settings.Brightness.Value;
            if (!hadAny) return false;
            Clear(keepColors: true);
            return true;
        }

        public void Clear(bool keepColors = false)
        {
            foreach (var material in clayMaterials.Values) Object.Destroy(material);
            clayMaterials.Clear();
            models.Clear();
            if (keepColors) return;
            materialColors.Clear();
            if (template != null) { Object.Destroy(template); template = null; }
            if (white != null) { Object.Destroy(white); white = null; }
            shader = null;
            shaderChosen = false;
            if (sampleTarget != null) { sampleTarget.Release(); Object.Destroy(sampleTarget); sampleTarget = null; }
            if (sampleRead != null) { Object.Destroy(sampleRead); sampleRead = null; }
        }
    }
}
