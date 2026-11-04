using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using ScenarioRuleLibrary;
using ScenarioRuleLibrary.YML;
using UnityEngine;

namespace FrosthavenMods
{
    /// <summary>
    /// An art build step, not a game feature: renders each ported summon's 3D model, the one the game spawns for it
    /// (AssetBundleManager.GetCharacterPrefabFromBundle: Gloomhaven's model through GHModel.SummonTemplate, or the
    /// Frosthaven stand-in), to a cut-out PNG with a transparent background, for the summon blocks' portraits
    /// (tools/gh_summon_art.py places the figure in Frosthaven's measured box). Frosthaven's own summon portraits are
    /// small whole figures; Gloomhaven digital only has close-up portraits of its summons.
    ///
    /// Runs once, when the file BepInEx\config\gh_summon_render.txt exists and the first Gloomhaven card is styled (the
    /// capture's card grid): one line per model to render ("all" or empty: every hero summon of the installed packs),
    /// optionally "out=&lt;folder&gt;" (default BepInEx\summon_renders). The file is renamed to .done afterwards. Inert
    /// without it. Each model is posed on the first frame of an idle clip, lit by a warm key light, a cool rim light and
    /// a low fill (Frosthaven's portraits), seen from the front-left three-quarter, framed on its renderers' bounds,
    /// on layer 31 far below the scene, rendered off-screen with no post-processing into an ARGB32 texture.
    /// </summary>
    internal static class GHSummonRender
    {
        private const int Size = 1024, Layer = 31;   // a bust is cropped from it: 1024 keeps it sharp
        private static bool _done;
        // the camera round from the face (degrees), higher for a headless long machine; a particle model's time
        private const float Yaw = 25f, LongYaw = 50f, Rise = 0.18f, MachineRise = 0.6f, ParticleTime = 1.6f;

        private static string FlagFile => Path.Combine(BepInEx.Paths.ConfigPath, "gh_summon_render.txt");

        /// <summary>Called from GHCardStyle when a Gloomhaven card is styled: renders once when the flag file asks.</summary>
        internal static void MaybeRun()
        {
            if (_done) return;
            if (!File.Exists(FlagFile)) { _done = true; return; }
            _done = true;
            try
            {
                var lines = File.ReadAllLines(FlagFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList();
                string outDir = lines.FirstOrDefault(l => l.StartsWith("out="))?.Substring(4) ?? Path.Combine(BepInEx.Paths.BepInExRootPath, "summon_renders");
                var wanted = lines.Where(l => !l.StartsWith("out=") && !l.Equals("all", StringComparison.OrdinalIgnoreCase)).ToList();
                Directory.CreateDirectory(outDir);
                var models = wanted.Count > 0 ? wanted : PackSummonModels();
                int ok = 0;
                foreach (string m in models)
                    if (RenderOne(m, Path.Combine(outDir, m + ".png"))) ok++;
                Plugin.Log.LogInfo($"GHRule SummonRender card 0 {ok} of {models.Count} summon models rendered to {outDir}");
                File.Move(FlagFile, FlagFile + ".done");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Summon render: " + e); }
        }

        /// <summary>Every model a hero summon of an installed pack names (the packs' HeroSummons are in the rule data).</summary>
        private static List<string> PackSummonModels()
        {
            var packIds = new HashSet<string>();
            foreach (GHClasses.Pack pack in GHClasses.Packs ?? new List<GHClasses.Pack>())
            {
                string dir = Path.Combine(pack.Folder, "art", "summons");
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.png")) packIds.Add(Path.GetFileNameWithoutExtension(f));
            }
            var models = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HeroSummonYMLData s in ScenarioRuleClient.SRLYML?.HeroSummons ?? new List<HeroSummonYMLData>())
                if (!string.IsNullOrEmpty(s?.Model) && (packIds.Contains(s.Model) || GHModel.SummonEntryFor(s.Model) != null)) models.Add(s.Model);
            foreach (string m in packIds) models.Add(m);
            if (!models.Contains("Ward")) models.Add("Ward");
            return models.ToList();
        }

        private static bool RenderOne(string model, string file)
        {
            GameObject root = null;
            RenderTexture rt = null;
            Texture2D tex = null;
            try
            {
                GameObject prefab = AssetBundleManager.Instance?.GetCharacterPrefabFromBundle(CActor.EType.HeroSummon, model)
                                    ?? AssetBundleManager.Instance?.GetCharacterPrefabFromBundle(CActor.EType.HeroSummon, model);
                GameObject visualPrefab = prefab?.GetComponent<CharacterManager>()?.CharacterChildPrefab;
                if (visualPrefab == null)
                {
                    Plugin.Log.LogWarning($"Summon render: no model for {model}");
                    return false;
                }
                root = new GameObject("GHSummonRender_" + model);
                root.transform.position = new Vector3(0f, -5000f, 0f);
                GameObject visual = UnityEngine.Object.Instantiate(visualPrefab, root.transform, false);
                visual.SetActive(true);
                foreach (MonoBehaviour mb in visual.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && !(mb is UnityEngine.EventSystems.UIBehaviour)) mb.enabled = false;   // its game scripts stay out
                foreach (Transform t in visual.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;
                Pose(visual);
                var renderers = visual.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy
                    && !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && !(r is LineRenderer)).ToList();
                if (renderers.Count == 0)
                {
                    // a model that is only particles (the Covetous Imp's whirlwind): its systems run ahead to a dense moment
                    // and are drawn as they stand then
                    var systems = visual.GetComponentsInChildren<ParticleSystem>(true);
                    foreach (ParticleSystem ps in systems.Where(ps => ps.transform.parent == null || ps.transform.parent.GetComponentInParent<ParticleSystem>() == null))
                        ps.Simulate(ParticleTime, true, true);
                    renderers = visual.GetComponentsInChildren<ParticleSystemRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy)
                        .Cast<Renderer>().ToList();
                }
                if (renderers.Count == 0) { Plugin.Log.LogWarning($"Summon render: {model} has no renderers"); return false; }
                foreach (var smr in renderers.OfType<SkinnedMeshRenderer>()) smr.updateWhenOffscreen = true;
                Bounds b = renderers[0].bounds;
                foreach (Renderer r in renderers.Skip(1)) b.Encapsulate(r.bounds);

                // camera: front-left three-quarter, a little above, the bounds filling 90% of the frame
                var camGo = new GameObject("Camera");
                camGo.transform.SetParent(root.transform, false);
                Camera cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.cullingMask = 1 << Layer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.allowHDR = false;
                cam.allowMSAA = false;
                cam.fieldOfView = 20f;
                cam.nearClipPlane = 0.05f;
                // the model faces where its head is (its transform's forward isn't always the face: the Black Unicorn came out
                // seen from the front); a long body (a horse, a rat) is seen from further round, a three-quarter view, and a
                // headless machine from higher (a spider bot read as legs from the side)
                Transform headBone = HeadBone(visual.transform);
                Vector3 face = visual.transform.forward;
                if (headBone != null)
                {
                    Vector3 off = headBone.position - b.center;
                    off.y = 0f;
                    if (off.magnitude > 0.12f * b.extents.magnitude) face = off.normalized;
                }
                float length = Mathf.Max(b.size.x, b.size.z);
                bool longBody = length > 1.3f * b.size.y;
                float yaw = longBody ? LongYaw : Yaw;
                float rise = headBone == null && longBody ? MachineRise : Rise;
                Vector3 dir = (Quaternion.AngleAxis(-yaw, Vector3.up) * face + Vector3.up * rise).normalized;
                float radius = b.extents.magnitude;
                float dist = radius / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.02f;
                cam.farClipPlane = dist + radius * 3f;
                camGo.transform.position = b.center + dir * dist;
                camGo.transform.LookAt(b.center);

                Light Add(string name, Color c, float intensity, Vector3 from)
                {
                    var lg = new GameObject(name);
                    lg.transform.SetParent(root.transform, false);
                    lg.transform.rotation = Quaternion.LookRotation(-from.normalized);
                    Light l = lg.AddComponent<Light>();
                    l.type = LightType.Directional;
                    l.color = c;
                    l.intensity = intensity;
                    l.cullingMask = 1 << Layer;
                    l.shadows = LightShadows.None;
                    return l;
                }
                Vector3 right = Vector3.Cross(Vector3.up, -dir).normalized;
                // brighter than the first pass (its figures measured a mean luminance of 36-99 in most models, Frosthaven's
                // 63-122, median 103): a stronger warm key and fill, and a strong cool rim to part the figure from the panel
                Add("Key", new Color(1f, 0.93f, 0.82f), 2.1f, dir + right * 0.8f + Vector3.up * 0.9f);    // warm, upper left of the camera
                Add("Rim", new Color(0.70f, 0.82f, 1f), 1.9f, -dir - right * 0.6f + Vector3.up * 0.4f);   // cool, behind on the right
                Add("Rim2", new Color(0.95f, 0.9f, 1f), 1.2f, -dir + right * 0.7f + Vector3.up * 0.6f);   // a second rim on the left edge
                Add("Fill", new Color(0.85f, 0.85f, 0.9f), 0.8f, dir - right * 0.5f - Vector3.up * 0.2f);

                rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 1 };
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;
                cam.targetTexture = null;
                File.WriteAllBytes(file, ImageConversion.EncodeToPNG(tex));
                // where the head is, for the bust crop (tools/gh_summon_art.py): its bone projected into the picture (from the
                // top left, in pixels), and whether the model stands upright (taller than its length)
                Transform head = headBone;
                string headJson = "null";
                if (head != null)
                {
                    Vector3 vp = cam.WorldToViewportPoint(head.position);
                    if (vp.z > 0f) headJson = $"[{vp.x * Size:0.0}, {(1f - vp.y) * Size:0.0}]";
                }
                bool upright = b.size.y >= Mathf.Max(b.size.x, b.size.z) * 1.1f;
                File.WriteAllText(Path.ChangeExtension(file, ".json"),
                    $"{{\"model\": \"{model}\", \"head\": {headJson}, \"head_bone\": \"{head?.name}\", \"upright\": {(upright ? "true" : "false")}, \"size\": {Size}}}");
                Color32[] px = tex.GetPixels32();
                int opaque = px.Count(p => p.a > 16);
                Plugin.Log.LogInfo($"Summon render: {model} -> {file} ({renderers.Count} renderers, {opaque * 100f / px.Length:0.0}% opaque)");
                return opaque > 0;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Summon render: {model}: {e}");
                return false;
            }
            finally
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
                if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }
        }

        /// <summary>The model's head bone: the transform named "Head" (any case, ending the name), else the first whose
        /// name contains "head" but isn't an end or a prop bone.</summary>
        private static Transform HeadBone(Transform root)
        {
            var all = root.GetComponentsInChildren<Transform>(true);
            return all.FirstOrDefault(t => t.name.EndsWith("head", StringComparison.OrdinalIgnoreCase) && !t.name.EndsWith("forehead", StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(t => t.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0
                    && t.name.IndexOf("end", StringComparison.OrdinalIgnoreCase) < 0 && t.name.IndexOf("prop", StringComparison.OrdinalIgnoreCase) < 0
                    && t.GetComponent<Renderer>() == null);
        }

        /// <summary>The model on the first frame of an idle clip of its animator (no time passes in a one-off render).</summary>
        private static void Pose(GameObject visual)
        {
            Animator anim = visual.GetComponentInChildren<Animator>(true);
            RuntimeAnimatorController ctl = anim?.runtimeAnimatorController;
            if (ctl == null) return;
            AnimationClip clip = ctl.animationClips.FirstOrDefault(c => c != null && c.name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0
                                     && c.name.IndexOf("combat", StringComparison.OrdinalIgnoreCase) < 0)
                                 ?? ctl.animationClips.FirstOrDefault(c => c != null && c.name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0);
            if (clip == null) return;
            clip.SampleAnimation(anim.gameObject, Mathf.Min(0.1f, clip.length * 0.25f));
        }
    }
}
