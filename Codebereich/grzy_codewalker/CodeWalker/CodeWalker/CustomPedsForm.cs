using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using CodeWalker.Properties;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.XInput;
using Color = SharpDX.Color;

namespace CodeWalker
{
    public partial class CustomPedsForm : Form, DXForm
    {
        public Form Form { get { return this; } } //for DXForm/DXManager use

        public Renderer Renderer = null;
        public object RenderSyncRoot { get { return Renderer.RenderSyncRoot; } }

        public volatile bool formopen = false;

        public bool isLoading = true;
        volatile bool running = false;
        volatile bool pauserendering = false;
        //volatile bool initialised = false;

        Stopwatch frametimer = new Stopwatch();
        Camera camera;
        Timecycle timecycle;
        Weather weather;
        Clouds clouds;

        Entity camEntity = new Entity();


        bool MouseLButtonDown = false;
        bool MouseRButtonDown = false;
        int MouseX;
        int MouseY;
        System.Drawing.Point MouseDownPoint;
        System.Drawing.Point MouseLastPoint;

        // GustavosClothes: allow injecting a pre-loaded shared cache to avoid a second full RPF scan
        public static GameFileCache SharedCache = null;
        public GameFileCache GameFileCache { get; } = SharedCache ?? new GameFileCache(Settings.Default.CacheSize, Settings.Default.CacheTime, GTAFolder.CurrentGTAFolder, Settings.Default.DLC, false, "levels;anim;audio;data;");


        InputManager Input = new InputManager();


        bool initedOk = false;



        bool toolsPanelResizing = false;
        int toolsPanelResizeStartX = 0;
        int toolsPanelResizeStartLeft = 0;
        int toolsPanelResizeStartRight = 0;


        public string PedModel = "mp_f_freemode_01";
        Ped SelectedPed = new Ped();
        public Dictionary<string, Drawable> SavedDrawables = new Dictionary<string, Drawable>();
        public Dictionary<string, Drawable> LoadedDrawables = new Dictionary<string, Drawable>();
        public Dictionary<Drawable, TextureDictionary> LoadedTextures = new Dictionary<Drawable, TextureDictionary>();
        public Dictionary<Drawable, TextureDictionary> SavedTextures = new Dictionary<Drawable, TextureDictionary>();

        string liveTexturePath = null;
        DateTime liveTextureLastWriteTime;
        Texture LiveTexture = new Texture();

        // GustavosAssetEditor: generic model preview (vehicles / weapons). When _gcModelMode is set,
        // RenderScene renders THIS fragment drawable (with its OWN skeleton, no ped context) instead of
        // the ped — optionally with a live skin texture picked up from _gcModelLiveDir\_gcModelLiveTex.dds.
        DrawableBase _gcModelDrawable = null;
        TextureDictionary _gcModelTxd = null;
        string _gcModelLiveDir = null;
        string _gcModelLiveTex = null;
        bool _gcModelMode = false;
        Texture _gcLiveTexCache = null;
        DateTime _gcLiveTexTime;
        // Per-part live textures (GustavosClothes): drawable name → last write / cached texture.
        readonly Dictionary<string, DateTime> liveTexTimes = new Dictionary<string, DateTime>();
        readonly Dictionary<string, Texture> liveTexCache = new Dictionary<string, Texture>();

        // Resolve live DDS overrides for the normal Renderer.RenderPed component path. Before this
        // hook only separately rendered archive clothing checked the live folder, so nude body
        // components (tattoo preview) ignored correctly-written DDS files.
        private Texture GetLivePedTexture(Ped ped, int componentIndex)
        {
            if (string.IsNullOrEmpty(liveTexturePath) || ped?.Drawables == null ||
                componentIndex < 0 || componentIndex >= ped.Drawables.Length) return null;
            var name = ped.Drawables[componentIndex]?.Name;
            if (string.IsNullOrEmpty(name)) return null;
            if (!string.IsNullOrEmpty(liveTextureTargetName) &&
                !string.Equals(name, liveTextureTargetName, StringComparison.OrdinalIgnoreCase)) return null;

            var ddsPath = System.IO.Path.Combine(liveTexturePath, name + ".dds");
            if (!File.Exists(ddsPath)) return null;
            try
            {
                var lw = File.GetLastWriteTime(ddsPath);
                DateTime previous;
                if (!liveTexTimes.TryGetValue(name, out previous) || lw > previous)
                {
                    liveTexCache[name] = DDSIO.GetTexture(File.ReadAllBytes(ddsPath));
                    liveTexTimes[name] = lw;
                }
                Texture texture;
                return liveTexCache.TryGetValue(name, out texture) ? texture : null;
            }
            catch { return null; }
        }

        List<List<ComponentComboItem>> ComponentComboBoxes;
        private Dictionary<string, List<VertexTypePC>> floorVerticesDict = new Dictionary<string, List<VertexTypePC>>();
        private readonly Vector3[] floorVertices = new Vector3[]
        {
            new Vector3(-1.0f, 1.0f, -1.0f),
            new Vector3(1.0f, -1.0f, -1.0f),
            new Vector3(1.0f, 1.0f,  -1.0f),

            new Vector3(-1.0f, 1.0f, -1.0f),
            new Vector3(-1.0f, -1.0f, -1.0f),
            new Vector3(1.0f, -1.0f, -1.0f),

            new Vector3(-1.0f, 1.0f, -1.0f),
            new Vector3(1.0f, 1.0f,  -1.0f),
            new Vector3(1.0f, -1.0f, -1.0f),

            new Vector3(-1.0f, 1.0f, -1.0f),
            new Vector3(1.0f, -1.0f, -1.0f),
            new Vector3(-1.0f, -1.0f, -1.0f)
        };

        private bool highheelvaluechanged = false;
        private bool renderOnlySelected = false;

        private List<string> CustomAnimationPaths = new List<string>();
        private Dictionary<string, YcdFile> CustomAnimations = new Dictionary<string, YcdFile>();
        private bool _suppressClipDictEvent = false;
        private readonly HashSet<string> _hiddenComponentNodeNames = new HashSet<string>();


        private System.Windows.Forms.Timer autoRotateTimer;
        private float autoRotateAngle = 0f;
        private const float AutoRotateSpeed = 1.0f;

        private volatile bool _inputsUpdatePending;
        private Throttler throttler;
        private string _activePresetName = null;

        public class ComponentComboItem
        {
            public MCPVDrawblData DrawableData { get; set; }
            public int AlternativeIndex { get; set; }
            public int TextureIndex { get; set; }
            public ComponentComboItem(MCPVDrawblData drawableData, int altIndex = 0, int textureIndex = -1)
            {
                DrawableData = drawableData;
                AlternativeIndex = altIndex;
                TextureIndex = textureIndex;
            }
            public override string ToString()
            {
                if (DrawableData == null) return TextureIndex.ToString();
                var itemname = DrawableData.GetDrawableName(AlternativeIndex);
                if (DrawableData.TexData?.Length > 0) return itemname + " + " + DrawableData.GetTextureSuffix(TextureIndex);
                return itemname;
            }
            public string DrawableName
            {
                get
                {
                    return DrawableData?.GetDrawableName(AlternativeIndex) ?? "error";
                }
            }
            public string TextureName
            {
                get
                {
                    return DrawableData?.GetTextureName(TextureIndex);
                }
            }
        }

        public CustomPedsForm()
        {

            InitializeComponent();

            // GustavosClothes: hide CodeWalker's ">>" tools-panel toggle (we host our own UI).
            try { ToolsPanelShowButton.Visible = false; } catch { }

            ComponentComboBoxes = new List<List<ComponentComboItem>>
            {
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
                new List<ComponentComboItem>(),
            };

            throttler = new Throttler(1000);

            Renderer = new Renderer(this, GameFileCache);
            Renderer.PedDiffuseOverrideProvider = GetLivePedTexture;
            camera = Renderer.camera;
            timecycle = Renderer.timecycle;
            weather = Renderer.weather;
            clouds = Renderer.clouds;

            // GustavosClothes: DO NOT init the renderer here. When embedded via WindowsFormsHost,
            // setting TopLevel=false after construction recreates the window handle, which would
            // invalidate a swapchain created now. We defer Renderer.Init() to the Load event
            // (see Init()), so the swapchain binds to the FINAL handle.

            Renderer.controllightdir = !Settings.Default.Skydome;
            Renderer.rendercollisionmeshes = false;
            Renderer.renderclouds = false;
            Renderer.rendermoon = true;
            Renderer.renderskeletons = false;
            // GustavosClothes: false → render only HIGH-LOD models. true rendered ALL LOD levels
            // (high+med+low) overlapping at once, causing faceted edges / striping on clothing.
            Renderer.SelectionFlagsTestAll = false;
            Renderer.swaphemisphere = true;

            Renderer.renderskydome = false;
            Renderer.renderhdtextures = true;

            autoRotateTimer = new System.Windows.Forms.Timer();
            autoRotateTimer.Interval = 16; // About 60 FPS
            autoRotateTimer.Tick += AutoRotateTimer_Tick;
        }

        public override void Refresh()
        {
            base.Refresh();
            UpdateModelsUI();
        }

        public void InitScene(Device device)
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;
            GCT($"InitScene entered ({width}x{height})");

            try
            {
                Renderer.DeviceCreated(device, width, height);
                GCT("DeviceCreated ok");
            }
            catch (Exception ex)
            {
                GCT("DeviceCreated EXCEPTION: " + ex.Message);
                MessageBox.Show("Error loading shaders!\n" + ex.ToString());
                return;
            }


            SetDefaultCameraPosition();

            Renderer.shaders.deferred = false; //no point using this here yet
            Renderer.shaders.AnisotropicFiltering = true;
            Renderer.shaders.hdr = false;

            LoadSettings();


            formopen = true;
            GCT("formopen=true, starting ContentThread");
            var contentThread = new Thread(new ThreadStart(ContentThread));
            contentThread.IsBackground = true;
            contentThread.Start();

            frametimer.Start();

            floorVerticesDict = new Dictionary<string, List<VertexTypePC>>
            {
                { "DrawableFloor", CreateFloorVertices(new Color(50, 50, 50, 255)) },
                { "PreviewFloor", CreateFloorVertices(new Color(90, 90, 90, 255)) }
            };
        }

        private List<VertexTypePC> CreateFloorVertices(Color color)
        {
            var verticesList = new List<VertexTypePC>(floorVertices.Length);
            uint colorValue = (uint)color.ToRgba();

            foreach (var vertex in floorVertices)
            {
                verticesList.Add(new VertexTypePC
                {
                    Position = vertex,
                    Colour = colorValue
                });
            }

            return verticesList;
        }

        public void CleanupScene()
        {
            pauserendering = true;
            formopen = false;

            int count = 0;
            while (running && (count < 5000))
            {
                Thread.Sleep(1);
                count++;
            }

            Renderer.DeviceDestroyed();
        }

        private int _frameCount = 0;
        public void RenderScene(DeviceContext context)
        {
            float elapsed = (float)frametimer.Elapsed.TotalSeconds;
            frametimer.Restart();

            if (++_frameCount % 120 == 1) GCT($"RenderScene frame {_frameCount}, pause={pauserendering}, ped={SelectedPed?.Name}");

            if (pauserendering) return;

            try
            {
                GameFileCache.BeginFrame();

                if (!Monitor.TryEnter(Renderer.RenderSyncRoot, 50))
                { return; }

                try
                {
                    // GustavosClothes: render a queued clothing thumbnail (isolated item on the ped) to the
                    // backbuffer and capture it BEFORE the live frame is drawn over it — so the archive gets
                    // real 3D card previews without the user ever seeing the off-screen frame.
                    GcProcessThumbnail(context);

                    throttler.Throttle(() => UpdateCameraInputs());

                    UpdateControlInputs(elapsed);

                    Renderer.Update(elapsed, MouseLastPoint.X, MouseLastPoint.Y);

                    Renderer.BeginRender(context);

                    Renderer.RenderSkyAndClouds();

                    if (_gcModelMode && _gcModelDrawable != null)
                    {
                        // GustavosAssetEditor: vehicle/weapon model preview instead of the ped.
                        RenderGcModel();
                    }
                    else
                    {
                        RenderSelectedItems();

                        RenderFloor();

                        Renderer.SelectedDrawable = null;

                        Renderer.RenderPed(SelectedPed);
                    }

                    Renderer.RenderQueued();

                    Renderer.RenderFinalPass();

                    Renderer.EndRender();

                    Monitor.Exit(Renderer.RenderSyncRoot);
                }
                catch
                {
                    if (Monitor.IsEntered(Renderer.RenderSyncRoot))
                    {
                        Monitor.Exit(Renderer.RenderSyncRoot);
                    }
                    throw;
                }
            }
            catch (Exception ex)
            {
                pauserendering = true;
                UpdateStatus($"Rendering error - preview paused");
                LogError($"3D Preview rendering crashed: {ex.Message}");
            }
        }

        private void RenderSelectedItems()
        {
            // Avoid .ToList() — that allocation runs every render frame (60/s) and generates GC
            // pressure. Take(20) on the ValueCollection is a lazy iterator; no list is created.
            var loadedDrawables = LoadedDrawables.Values.Take(20);
            foreach(var drawable in loadedDrawables)
            {
                if (LoadedTextures.TryGetValue(drawable, out var texture))
                {
                    TryRenderSelectedItem(drawable, texture);
                }
            }

            if (SavedDrawables.Count > 0)
            {
                var savedDrawables = SavedDrawables.Values.ToList();
                foreach (var drawable in savedDrawables)
                {
                    if (LoadedDrawables.TryGetValue(drawable.Name, out var loadedDrawable) && loadedDrawable.Name.Equals(drawable.Name))
                    {
                        continue;
                    }
                    if (!SavedTextures.ContainsKey(drawable))
                    {
                        continue;
                    }

                    TryRenderSelectedItem(drawable, SavedTextures[drawable]);
                }
            }
        }

        private void TryRenderSelectedItem(Drawable d, TextureDictionary t)
        {
            try
            {
                RenderSelectedItem(d, t);
            }
            catch (Exception ex)
            {
                LoadedTextures.Remove(d);
                SavedTextures.Remove(d);

                if (Renderer.SelDrawable == d)
                {
                    Renderer.SelDrawable = null;
                    Renderer.SelectedDrawable = null;
                    Renderer.renderfloor = false;
                    Renderer.SelectedDrawableChanged = false;
                }

                LogError($"Skipped drawable '{d?.Name ?? "unknown"}' in 3D preview: {ex.Message}");
            }
        }

        private void RenderSelectedItem(Drawable d, TextureDictionary t)
        {
            // dirty hack to render drawable only when all other drawables are rendered, it fixes issue that props sometimes are not rendered attached to the head
            // GustavosClothes: skip this guard while rendering an isolated archive thumbnail (garment only,
            // no ped body) — there we WANT just this one drawable, so the dict never reaches 4.
            if (!_gcThumbRendering && Renderer.RenderedDrawablesDict.Count < 4) return;

            // Prop detection must work for BOTH the bare GTA name ("p_head_000") AND GustavosClothes'
            // normalized archive name ("mp_f_freemode_01_mp_f_GC2^p_head_000"), where the prop token
            // sits after the '^'. Without this, renamed props (glasses/hats/accessories) lost their
            // IsPedProp flag → they were skinned like clothing instead of attached to their anchor bone.
            var isProp = d.Name.StartsWith("p_") || d.Name.Contains("^p_");
            d.Owner = SelectedPed;

            if(d.Skeleton == null || d.Skeleton.Bones == null || d.Skeleton.Bones.Items.Length == 0)
            {
                var pedSkeleton = GetSelectedPedSkeleton();
                if (pedSkeleton == null)
                {
                    return;
                }

                d.Skeleton = pedSkeleton.Clone();
            }

            // GustavosClothes: PER-PART live textures. Each part being edited has its own
            // "<drawableName>.dds" in the live folder, so MANY parts (top, pants, …) can be
            // live-edited at the same time — each updates only its own geometry.
            if (liveTexturePath != null && d.Name != null)
            {
                var ddsPath = System.IO.Path.Combine(liveTexturePath, d.Name + ".dds");
                if (File.Exists(ddsPath))
                {
                    try
                    {
                        var lw = File.GetLastWriteTime(ddsPath);
                        if (!liveTexTimes.TryGetValue(d.Name, out var prev) || lw > prev)
                        {
                            liveTexCache[d.Name] = DDSIO.GetTexture(File.ReadAllBytes(ddsPath));
                            liveTexTimes[d.Name] = lw;
                        }
                        if (liveTexCache.TryGetValue(d.Name, out var ltex) && ltex != null)
                        {
                            Renderer.RenderDrawable(d, null, SelectedPed.RenderEntity, 0, null, ltex, SelectedPed.AnimClip, null, null, isProp, true);
                            return;
                        }
                    }
                    catch { }
                }
            }

            if (t.Textures.data_items.Length == 0)
            {
                return;
            }

            // GustavosClothes: normally bind the FULL texture dict (txdExtra=t) and let the renderer
            // resolve diffuse + normal + spec per geometry (diffOverride=null, shouldOverride=false).
            // grzy forced a single diffuse for all geometry which dropped normal/spec maps → flat look.
            //
            // BUT some packs' textures aren't in the string index (cache uses DoFullStringIndex=false),
            // so the shader's diffuse slot finds NO matching texture in the dict → the part renders
            // WHITE (only the live-edit override path showed colour). Detect that case and, ONLY then,
            // pass the primary texture as a direct diffuse override (normal/spec still come from the
            // dict). Items whose diffuse already binds take the original path unchanged.
            Texture diffOverride = GcDiffuseOverrideIfUnbound(d, t);
            if (diffOverride != null)
                Renderer.RenderDrawable(d, null, SelectedPed.RenderEntity, 0, t, diffOverride, SelectedPed.AnimClip, null, null, isProp, true);
            else
                Renderer.RenderDrawable(d, null, SelectedPed.RenderEntity, 0, t, null, SelectedPed.AnimClip, null, null, isProp, false);
        }

        // Returns the texture to force as the diffuse ONLY when the drawable's diffuse shader slot has
        // no matching texture in the dict (would render white); otherwise null (→ unchanged rendering).
        private static Texture GcDiffuseOverrideIfUnbound(Drawable d, TextureDictionary t)
        {
            try
            {
                var texItems = t?.Textures?.data_items;
                if (texItems == null || texItems.Length == 0) return null;

                // The texture hash the shader's DIFFUSE slot expects. Target the actual DiffuseSampler
                // param (via ParametersList.Hashes) — NOT just the first texture param, which may be a
                // normal/spec map. CRUCIAL: capture the hash even when it's 0 — broken/placeholder
                // models (e.g. the pack's "fix_broken_model" diffuse) have NameHash==0, which can NEVER
                // bind from the dict and is EXACTLY the white case that needs the override.
                bool foundDiff = false;
                uint diffHash = 0;
                var shaders = d?.ShaderGroup?.Shaders?.data_items;
                if (shaders != null)
                    foreach (var sh in shaders)
                    {
                        var pl = sh?.ParametersList;
                        if (pl?.Parameters == null || pl.Hashes == null) continue;
                        int n = Math.Min(pl.Parameters.Length, pl.Hashes.Length);
                        for (int i = 0; i < n; i++)
                            if ((ShaderParamNames)pl.Hashes[i] == ShaderParamNames.DiffuseSampler
                                && pl.Parameters[i]?.Data is TextureBase tb)
                            { foundDiff = true; diffHash = tb.NameHash; break; }
                        if (foundDiff) break;
                    }
                // Fallback for shaders without an explicit DiffuseSampler: first texture param.
                if (!foundDiff && shaders != null)
                    foreach (var sh in shaders)
                    {
                        var ps = sh?.ParametersList?.Parameters;
                        if (ps == null) continue;
                        foreach (var p in ps)
                            if (p?.Data is TextureBase tb) { foundDiff = true; diffHash = tb.NameHash; break; }
                        if (foundDiff) break;
                    }
                if (!foundDiff) return null;

                // A VALID diffuse hash that's present in the dict → binds normally → leave unchanged.
                // (A zero hash skips this and falls through to the override — it can't bind.)
                if (diffHash != 0)
                    foreach (var tx in texItems)
                        if (tx != null && tx.NameHash == diffHash) return null;

                // No texture matches the diffuse slot → pick the diffuse-looking one (or first) as override.
                Texture prim = null;
                foreach (var tx in texItems)
                {
                    var txt = tx as Texture;
                    if (txt == null) continue;
                    if (txt.Name != null && txt.Name.IndexOf("diff", StringComparison.OrdinalIgnoreCase) >= 0) return txt;
                    if (prim == null) prim = txt;
                }
                return prim;
            }
            catch { return null; }
        }

        private Skeleton GetSelectedPedSkeleton()
        {
            if (SelectedPed?.Skeleton?.Bones?.Items != null)
            {
                return SelectedPed.Skeleton;
            }

            if (SelectedPed?.Drawables == null)
            {
                return null;
            }

            foreach (var drawable in SelectedPed.Drawables)
            {
                if (drawable?.Skeleton?.Bones?.Items != null)
                {
                    return drawable.Skeleton;
                }
            }

            return null;
        }

        private void RenderFloor()
        {
            if (Renderer.renderfloor)
            {
                if (floorVerticesDict.TryGetValue("DrawableFloor", out var floorVerticesList))
                {
                    if (Renderer.SelDrawable != null && Renderer.SelDrawable.IsHighHeelsEnabled)
                    {
                        List<VertexTypePC> newFloorVerticesList = new List<VertexTypePC>();

                        if (highheelvaluechanged || newFloorVerticesList.Count == 0)
                        {
                            newFloorVerticesList.Clear();

                            foreach (var ver in floorVerticesList)
                            {
                                var newPosition = new Vector3(ver.Position.X, ver.Position.Y, ver.Position.Z - Renderer.SelDrawable.HighHeelsValue);
                                newFloorVerticesList.Add(new VertexTypePC
                                {
                                    Position = newPosition,
                                    Colour = ver.Colour
                                });
                            }

                            highheelvaluechanged = false;
                        }

                        Renderer.RenderTriangles(newFloorVerticesList);
                    }
                    else
                    {
                        Renderer.RenderTriangles(floorVerticesList);
                    }
                }
            }

            if (floorCheckbox.Checked)
            {
                if (floorVerticesDict.TryGetValue("PreviewFloor", out var previewFloorVerticesList))
                {
                    List<VertexTypePC> newPreviewFloorVerticesList = new List<VertexTypePC>();
                    float floorUpDownValue = (float)floorUpDown.Value / 10;

                    foreach (var ver in previewFloorVerticesList)
                    {
                        var newPosition = new Vector3(ver.Position.X, ver.Position.Y, ver.Position.Z - floorUpDownValue);
                        newPreviewFloorVerticesList.Add(new VertexTypePC
                        {
                            Position = newPosition,
                            Colour = ver.Colour
                        });
                    }

                    Renderer.RenderTriangles(newPreviewFloorVerticesList);
                }
            }
        }

        public void BuffersResized(int w, int h)
        {
            Renderer.BuffersResized(w, h);
        }
        public bool ConfirmQuit()
        {
            return true;
        }

        private static void GCT(string m) { /* diagnostics disabled for release */ }

        private void Init()
        {
            //called from PedForm_Load
            GCT("Init() entered");

            // GustavosClothes: initialise the renderer now — the window handle is final
            // at this point (after any TopLevel/parent changes), so the DX swapchain binds correctly.
            if (!initedOk)
            {
                GCT("calling Renderer.Init()");
                initedOk = Renderer.Init();
                GCT($"Renderer.Init() returned {initedOk}");
            }

            if (!initedOk)
            {
                GCT("initedOk false -> Close()");
                Close();
                return;
            }

            MouseWheel += PedsForm_MouseWheel;

            GCT("calling UpdateGTAFolder(true)");
            if (!GTAFolder.UpdateGTAFolder(true))
            {
                GCT("UpdateGTAFolder false -> Close()");
                Close();
                return;
            }
            GCT("UpdateGTAFolder ok");

            ShaderParamNames[] texsamplers = RenderableGeometry.GetTextureSamplerList();
            foreach (var texsampler in texsamplers)
            {
                TextureSamplerComboBox.Items.Add(texsampler);
            }

            Input.Init();

            GCT("calling Renderer.Start()");
            Renderer.Start();
            GCT("Renderer.Start() returned");

            LoadCustomAnimationsFromFolder();
            GCT("Init() complete");
        }

        private void ContentThread()
        {
            try
            {
                //main content loading thread.
                running = true;

                UpdateStatus("Scanning...");

                // GustavosClothes: if a shared cache is already initialised, skip the second scan entirely
                if (!GameFileCache.IsInited)
                {
                    try
                    {
                        GTA5Keys.LoadFromPath(GTAFolder.CurrentGTAFolder, Settings.Default.Key);
                    }
                    catch
                    {
                        MessageBox.Show("Keys not found! This shouldn't happen.");
                        running = false;
                        return;
                    }

                    try
                    {
                        GameFileCache.EnableDlc = false;
                        GameFileCache.EnableMods = false;
                        GameFileCache.LoadPeds = true;
                        GameFileCache.LoadVehicles = false;
                        GameFileCache.LoadAudio = false;
                        GameFileCache.LoadArchetypes = false;
                        GameFileCache.BuildExtendedJenkIndex = false;
                        GameFileCache.DoFullStringIndex = true;
                        GameFileCache.Init(UpdateStatus, LogError);
                    }
                    catch (Exception ex)
                    {
                        LogError("Failed to initialize game file cache: " + ex.Message);
                        UpdateStatus("Error: GTA V files not found or corrupted. 3D Preview unavailable.");
                        running = false;
                        return;
                    }
                }

                PrewarmFreemoderPeds();
                GCT("cache ready, calling UpdateGlobalPedsUI");
                UpdateGlobalPedsUI();
                GCT("UpdateGlobalPedsUI done, calling LoadWorld");

                LoadWorld();
                GCT("LoadWorld done");
                isLoading = false;
                GCT("isLoading=false");
                // GustavosClothes: with a shared (already-inited) cache the init block above is
                // skipped, so the status would stay stuck on "Scanning...". Clear it once ready.
                UpdateStatus("Ready");
                Task.Run(() => {
                    while (formopen && !IsDisposed) //renderer content loop
                    {
                        bool rcItemsPending = Renderer.ContentThreadProc();
                        if (!rcItemsPending)
                        {
                            Thread.Sleep(1); //sleep if there's nothing to do
                        }
                    }
                });

                while (formopen && !IsDisposed) //main asset loop
                {
                    bool fcItemsPending = GameFileCache.ContentThreadProc();
                    if (!fcItemsPending)
                    {
                        Thread.Sleep(1); //sleep if there's nothing to do
                    }
                }

                // GustavosClothes: don't clear a shared cache that the rest of the app still uses
                if (SharedCache == null)
                    GameFileCache.Clear();
                running = false;
            }
            catch (Exception ex)
            {
                LogError("Unhandled exception in ContentThread: " + ex.Message);
                LogError("Stack trace: " + ex.StackTrace);
                running = false;
            }
        }

        private void PrewarmFreemoderPeds()
        {
            // Pre-load both freemode ped files before UpdateGlobalPedsUI fires LoadPed.
            // Without this, WaitForFileLoad times out every first call because
            // GameFileCache.ContentThreadProc() hasn't started its loop yet (it starts
            // only after LoadWorld completes, which runs after UpdateGlobalPedsUI).
            UpdateStatus("Ped-Modelle vorwärmen...");
            var femHash = JenkHash.GenHash("mp_f_freemode_01");
            var malHash = JenkHash.GenHash("mp_m_freemode_01");

            // Queue all critical ped files. GetXxx returns a not-yet-loaded file object
            // and registers it with the load queue.
            var femYft = GameFileCache.GetYft(femHash);
            var malYft = GameFileCache.GetYft(malHash);
            var femYdd = GameFileCache.GetYdd(femHash);
            var malYdd = GameFileCache.GetYdd(malHash);
            GameFileCache.GetYtd(femHash);
            GameFileCache.GetYtd(malHash);

            bool Ready() =>
                (femYft == null || femYft.Loaded) &&
                (malYft == null || malYft.Loaded) &&
                (femYdd == null || femYdd.Loaded) &&
                (malYdd == null || malYdd.Loaded);

            // Spin ContentThreadProc manually — the main loop hasn't started yet.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!Ready() && sw.ElapsedMilliseconds < 15_000)
            {
                bool pending = GameFileCache.ContentThreadProc();
                if (!pending)
                    Thread.Sleep(1);
            }
            GCT($"PrewarmFreemoderPeds done in {sw.ElapsedMilliseconds}ms — femYft={femYft?.Loaded}, malYft={malYft?.Loaded}");
        }

        private void LoadSettings()
        {
            var s = Settings.Default;
            WireframeCheckBox.Checked = false;
            HDRRenderingCheckBox.Checked = false;
            ShadowsCheckBox.Checked = true;

            EnableAnimationCheckBox.Checked = false;
            ClipComboBox.Enabled = false;
            ClipDictComboBox.Enabled = false;
            CustomAnimComboBox.Enabled = false;
            EnableRootMotionCheckBox.Enabled = false;
            PlaybackSpeedTrackBar.Enabled = false;

            RenderModeComboBox.SelectedIndex = Math.Max(RenderModeComboBox.FindString(s.RenderMode), 0);
            TextureSamplerComboBox.SelectedIndex = Math.Max(TextureSamplerComboBox.FindString(s.RenderTextureSampler), 0);
            TextureCoordsComboBox.SelectedIndex = Math.Max(TextureCoordsComboBox.FindString(s.RenderTextureSamplerCoord), 0);

            // Camera presets
            FillDataGridView();
            LoadLastUsedPreset();
        }
        private void LoadWorld()
        {
            try
            {
                GCT("LoadWorld: timecycle.Init start");
                timecycle.Init(GameFileCache, UpdateStatus);
                timecycle.SetTime(Renderer.timeofday);
                GCT("LoadWorld: timecycle done");
            }
            catch (Exception ex) { GCT("timecycle err: " + ex.Message); }

            try
            {
                GCT("LoadWorld: materials.Init start");
                BoundsMaterialTypes.Init(GameFileCache);
                GCT("LoadWorld: materials done");
            }
            catch (Exception ex) { GCT("materials err: " + ex.Message); }

            try
            {
                GCT("LoadWorld: weather.Init start");
                weather.Init(GameFileCache, UpdateStatus, timecycle);
                GCT("LoadWorld: weather done");
            }
            catch (Exception ex) { GCT("weather err: " + ex.Message); }

            try
            {
                GCT("LoadWorld: clouds.Init start");
                clouds.Init(GameFileCache, UpdateStatus, weather);
                GCT("LoadWorld: clouds done");
            }
            catch (Exception ex) { GCT("clouds err: " + ex.Message); }
        }

        private void UpdateStatus(string text)
        {
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action(() => { UpdateStatus(text); }));
                }
                else
                {
                    StatusLabel.Text = text;
                }
            }
            catch { }
        }
        private void LogError(string text)
        {
            try
            {
                if (InvokeRequired)
                {
                    Invoke(new Action(() => { LogError(text); }));
                }
                else
                {
                    //TODO: error logging..
                    ConsoleTextBox.AppendText(text + "\r\n");
                    //StatusLabel.Text = text;
                    //MessageBox.Show(text);
                }
            }
            catch { }
        }

        private void UpdateMousePosition(MouseEventArgs e)
        {
            MouseX = e.X;
            MouseY = e.Y;
            MouseLastPoint = e.Location;
        }

        private void RotateCam(int dx, int dy)
        {
            camera.MouseRotate(dx, dy);
            ClearActivePreset();
        }

        private void MoveCameraToView(Vector3 pos, float rad)
        {
            //move the camera to a default place where the given sphere is fully visible.

            rad = Math.Max(0.01f, rad*0.1f);

            camera.FollowEntity.Position = pos;
            camera.TargetDistance = rad * 1.2f;
            camera.CurrentDistance = rad * 1.2f;

            camera.UpdateProj = true;

        }
        private void AddDrawableTreeNode(DrawableBase drawable, string name, bool check)
        {
            var tnode = TexturesTreeView.Nodes.Add(name);
            var dnode = ModelsTreeView.Nodes.Add(name);
            dnode.Tag = drawable;
            dnode.Checked = check;

            if (name.Contains("Selected"))
            {
                string drawableTypeName;
                string[] nameParts = name.Split(' ')[1].Trim('(', ')').Split('_');

                if (nameParts.Length <= 1 || nameParts[0] != "p")
                {
                    drawableTypeName = nameParts[0];
                    var sameName = ModelsTreeView.Nodes.Cast<TreeNode>().Where(n =>
                        n.Text.Contains(drawableTypeName) &&
                        !n.Text.Contains("Selected") &&
                        !n.Text.Contains("Saved")
                    ).ToList();
                    if (sameName.Count > 0)
                    {
                        foreach (var node in sameName)
                        {
                            if (_hiddenComponentNodeNames.Contains(node.Text)) continue;
                            node.Checked = !node.Checked;
                        }
                    }
                }
            }

            AddDrawableModelsTreeNodes(drawable.DrawableModels?.High, "High Detail", true, dnode, tnode);
            AddDrawableModelsTreeNodes(drawable.DrawableModels?.Med, "Medium Detail", false, dnode, tnode);
            AddDrawableModelsTreeNodes(drawable.DrawableModels?.Low, "Low Detail", false, dnode, tnode);
            AddDrawableModelsTreeNodes(drawable.DrawableModels?.VLow, "Very Low Detail", false, dnode, tnode);

        }
        private void AddDrawableModelsTreeNodes(DrawableModel[] models, string prefix, bool check, TreeNode parentDrawableNode = null, TreeNode parentTextureNode = null)
        {
            if (models == null) return;

            for (int mi = 0; mi < models.Length; mi++)
            {
                var tnc = (parentDrawableNode != null) ? parentDrawableNode.Nodes : ModelsTreeView.Nodes;

                var model = models[mi];
                string mprefix = prefix + " " + (mi + 1).ToString();
                var mnode = tnc.Add(mprefix + " " + model.ToString());
                mnode.Tag = model;
                mnode.Checked = check;

                var ttnc = (parentTextureNode != null) ? parentTextureNode.Nodes : TexturesTreeView.Nodes;
                var tmnode = ttnc.Add(mprefix + " " + model.ToString());
                tmnode.Tag = model;

                if (!check)
                {
                    Renderer.SelectionModelDrawFlags[model] = false;
                }

                if (model.Geometries == null) continue;

                foreach (var geom in model.Geometries)
                {
                    var gname = geom.ToString();
                    var gnode = mnode.Nodes.Add(gname);
                    gnode.Tag = geom;
                    gnode.Checked = true;// check;

                    var tgnode = tmnode.Nodes.Add(gname);
                    tgnode.Tag = geom;

                    if ((geom.Shader != null) && (geom.Shader.ParametersList != null) && (geom.Shader.ParametersList.Hashes != null))
                    {
                        var pl = geom.Shader.ParametersList;
                        var h = pl.Hashes;
                        var p = pl.Parameters;
                        for (int ip = 0; ip < h.Length; ip++)
                        {
                            var hash = pl.Hashes[ip];
                            var parm = pl.Parameters[ip];
                            var tex = parm.Data as TextureBase;
                            if (tex != null)
                            {
                                var t = tex as Texture;
                                var tstr = tex.Name.Trim();
                                if (t != null)
                                {
                                    tstr = string.Format("{0} ({1}x{2}, embedded)", tex.Name, t.Width, t.Height);
                                }
                                var tnode = tgnode.Nodes.Add(hash.ToString().Trim() + ": " + tstr);
                                tnode.Tag = tex;
                            }
                        }
                        tgnode.Expand();
                    }

                }

                mnode.Expand();
                tmnode.Expand();
            }
        }
        private void UpdateSelectionDrawFlags(TreeNode node)
        {
            //update the selection draw flags depending on tag and checked/unchecked
            var drwbl = node.Tag as DrawableBase;
            var model = node.Tag as DrawableModel;
            var geom = node.Tag as DrawableGeometry;
            bool rem = node.Checked;
            lock (Renderer.RenderSyncRoot)
            {
                if (drwbl != null)
                {
                    if (rem)
                    {
                        if (Renderer.SelectionDrawableDrawFlags.ContainsKey(drwbl))
                        {
                            Renderer.SelectionDrawableDrawFlags.Remove(drwbl);
                        }
                    }
                    else
                    {
                        Renderer.SelectionDrawableDrawFlags[drwbl] = false;
                    }
                }
                if (model != null)
                {
                    if (rem)
                    {
                        if (Renderer.SelectionModelDrawFlags.ContainsKey(model))
                        {
                            Renderer.SelectionModelDrawFlags.Remove(model);
                        }
                    }
                    else
                    {
                        Renderer.SelectionModelDrawFlags[model] = false;
                    }
                }
                if (geom != null)
                {
                    if (rem)
                    {
                        if (Renderer.SelectionGeometryDrawFlags.ContainsKey(geom))
                        {
                            Renderer.SelectionGeometryDrawFlags.Remove(geom);
                        }
                    }
                    else
                    {
                        Renderer.SelectionGeometryDrawFlags[geom] = false;
                    }
                }
                //updateArchetypeStatus = true;
            }
        }

        private void UpdateGlobalPedsUI()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => { UpdateGlobalPedsUI(); }));
            }
            else
            {

                var index = PedModel == "mp_f_freemode_01" ? 0 : 1;

                PedNameComboBox.Items.Add("mp_f_freemode_01");
                PedNameComboBox.Items.Add("mp_m_freemode_01");
                PedNameComboBox.SelectedIndex = index;
            }

        }

        private void UpdateModelsUI()
        {
            Renderer.SelectionDrawableDrawFlags.Clear();
            Renderer.SelectionModelDrawFlags.Clear();
            Renderer.SelectionGeometryDrawFlags.Clear();
            ModelsTreeView.Nodes.Clear();
            ModelsTreeView.ShowRootLines = true;
            TexturesTreeView.Nodes.Clear();
            TexturesTreeView.ShowRootLines = true;

            if (SelectedPed == null) return;

            // The following could be combined into a single for loop with a conditional check inside
            if (!renderOnlySelected)
            {
                for (int i = 0; i < 12; i++)
                {
                    var drawable = SelectedPed.Drawables[i];
                    var drawablename = SelectedPed.DrawableNames[i];

                    if (drawable != null)
                    {
                        AddDrawableTreeNode(drawable, drawablename, !_hiddenComponentNodeNames.Contains(drawablename));
                    }
                }
            }
            else
            {
                // Disabling rendering for all drawables.
                // Code below this for loop will override this flag for the drawable(s) we want to render.
                for (int i = 0; i < 12; i++)
                {
                    var drawable = SelectedPed.Drawables[i];

                    if (drawable != null)
                    {
                        Renderer.SelectionDrawableDrawFlags[drawable] = false;
                    }
                }
            }

            foreach (var drawable in LoadedDrawables.Values)
            {
                AddDrawableTreeNode(drawable, $"Selected ({drawable.Name})", true);
            }

            if (SavedDrawables.Count > 0)
            {
                foreach (var drawable in SavedDrawables.Values)
                {
                    if (LoadedDrawables.Values.Contains(drawable)) continue;
                    AddDrawableTreeNode(drawable, $"Saved ({drawable.Name})", true);
                }
            }
        }

        public void LoadAnimsForModel(string pedname)
        {
            if(pedname == "mp_m_freemode_01")
            {
                ClipDictComboBox.Text = "move_m@generic";
            } 
            else if(pedname == "mp_f_freemode_01")
            {
                ClipDictComboBox.Text = "move_f@generic";
            }

            ClipComboBox.Text = "idle";
            LoadClipDict(ClipDictComboBox.Text);
            SelectClip("idle");
        }

        // ── GustavosClothes: lightweight public preview controls ──────────────────────
        // Drive animation by setting SelectedPed.AnimClip directly — NOT via the
        // EnableAnimationCheckBox handler, which calls LoadPed() and would reset the worn
        // custom components. Playback is not gated by the checkbox in the render loop, so the
        // clip plays as soon as AnimClip is set.
        public void GcSetAnimation(bool on, string clip = "walk")
        {
            if (InvokeRequired) { try { BeginInvoke(new Action(() => GcSetAnimation(on, clip))); } catch { } return; }
            try
            {
                lock (Renderer.RenderSyncRoot)
                {
                    if (on)
                    {
                        var dict = (SelectedPed?.Name == "mp_m_freemode_01") ? "move_m@generic" : "move_f@generic";
                        LoadClipDict(dict);
                        SelectClip(string.IsNullOrEmpty(clip) ? "idle" : clip);
                        if (SelectedPed != null && SelectedPed.AnimClip == null && clip != "idle")
                            SelectClip("idle"); // fall back if the requested clip isn't in this dict
                    }
                    else if (SelectedPed != null)
                    {
                        SelectedPed.AnimClip = null;
                    }
                }
            }
            catch { }
        }

        // Set the scene time of day (0–24h) which drives the sun direction + ambient lighting.
        public void GcSetTimeOfDay(float hours)
        {
            if (InvokeRequired) { try { BeginInvoke(new Action(() => GcSetTimeOfDay(hours))); } catch { } return; }
            try
            {
                if (hours < 0f) hours = 0f; if (hours > 23.99f) hours = 23.99f;
                lock (Renderer.RenderSyncRoot)
                {
                    Renderer.controllightdir = false;   // let time-of-day drive the sun, not a fixed dir
                    Renderer.controltimeofday = true;
                    Renderer.timeofday = hours;
                    timecycle?.SetTime(hours);
                }
            }
            catch { }
        }

        // Re-entrancy guard: PedNameComboBox.Text assignment inside LoadPed fires
        // SelectedIndexChanged → LoadPed() recursively on the same thread. Without this guard
        // the inner call runs first (loading the ped), then the outer continues and calls
        // SelectedPed.Init + PopulateCompCombo a SECOND time → doubled ComponentComboBoxes
        // items and crashes/errors on female ped switch.
        private bool _loadPedInProgress;

        public void LoadPed(string pedname = "")
        {
            if (_loadPedInProgress) return;
            _loadPedInProgress = true;
            try
            {
                if (string.IsNullOrEmpty(pedname))
                {
                    pedname = PedNameComboBox.Text;
                }
                PedNameComboBox.Text = pedname;

                var pedhash = JenkHash.GenHash(pedname.ToLowerInvariant());
                var pedchange = SelectedPed.NameHash != pedhash;

                SelectedPed.Init(pedname, GameFileCache);

                LoadModel(SelectedPed.Yft, pedchange);
                if(EnableAnimationCheckBox.Checked)
                {
                    LoadAnimsForModel(pedname);
                }

                // Clear before repopulating — without this, successive LoadPed calls (e.g. male
                // then female) APPEND to the existing lists, doubling the item counts and making
                // the NumericUpDown maximums wrong.
                for (int i = 0; i < ComponentComboBoxes.Count; i++)
                    ComponentComboBoxes[i].Clear();

                var vi = SelectedPed.Ymt?.VariationInfo;
                if (vi != null)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        PopulateCompCombo(ComponentComboBoxes.ElementAt(i), vi.GetComponentData(i));
                    }
                }

                head_updown.Maximum = Math.Max(0, ComponentComboBoxes[0].Count - 1);
                berd_updown.Maximum = Math.Max(0, ComponentComboBoxes[1].Count - 1);
                hair_updown.Maximum = Math.Max(0, ComponentComboBoxes[2].Count - 1);
                uppr_updown.Maximum = Math.Max(0, ComponentComboBoxes[3].Count - 1);
                lowr_updown.Maximum = Math.Max(0, ComponentComboBoxes[4].Count - 1);
                feet_updown.Maximum = Math.Max(0, ComponentComboBoxes[6].Count - 1);

                var index = PedNameComboBox.SelectedIndex;
                head_updown.Value = GetCompSettingsValue("HeadComp", index);
                berd_updown.Value = GetCompSettingsValue("BerdComp", index);
                hair_updown.Value = GetCompSettingsValue("HairComp", index);
                uppr_updown.Value = GetCompSettingsValue("UpprComp", index);
                lowr_updown.Value = GetCompSettingsValue("LowrComp", index);
                feet_updown.Value = GetCompSettingsValue("FeetComp", index);

                SetComponentDrawable(0, (int)head_updown.Value);
                SetComponentDrawable(1, (int)berd_updown.Value);
                SetComponentDrawable(2, (int)hair_updown.Value);
                SetComponentDrawable(3, (int)uppr_updown.Value);
                SetComponentDrawable(4, (int)lowr_updown.Value);
                SetComponentDrawable(6, (int)feet_updown.Value);

                UpdateModelsUI();
            }
            finally
            {
                _loadPedInProgress = false;
            }
        }

        // GustavosClothes: true when the ped actually loaded its skeleton + variation data. The
        // female ped's files come from the game cache ASYNCHRONOUSLY and are often still missing on
        // the first switch (Ped.Init returns early → null Yft/Ymt → empty "0 dr" ped). The host polls
        // this after LoadPed and retries until it flips true, instead of needing 2-3 manual toggles.
        public bool GcPedLoaded => SelectedPed != null && SelectedPed.Yft != null && SelectedPed.Ymt != null;

        public int GetCompSettingsValue(string name, int index)
        {
            // GustavosClothes fix: when switching to a ped that isn't the selected combo item
            // (e.g. mp_f_freemode_01), PedNameComboBox.SelectedIndex is -1. Indexing the settings
            // array with -1 threw, aborting LoadPed AFTER the body loaded but BEFORE components were
            // applied → the ped rendered empty/invisible. Guard the index and fall back to 0.
            var raw = Settings.Default[name] as string;
            if (string.IsNullOrEmpty(raw)) return 0;
            string[] settings = raw.Split(';');
            if (index >= 0 && index < settings.Length && int.TryParse(settings[index], out var v))
                return v;
            return 0;
        }

        public void UpdateSelectedDrawable(Drawable d, TextureDictionary t, Dictionary<string, string> updates)
        {
            Renderer.SelDrawable = d;
            Renderer.SelectedDrawableChanged = true;

            UpdatePolygonVertexCountLabels();

            foreach (var update in updates)
            {
                var value = update.Value.ToString().ToLower();
                switch (update.Key)
                {
                    case "EnableKeepPreview":
                        var v = bool.Parse(value);
                        //if loadeddrawables already contains drawable, remove it
                        if (v == true && !SavedDrawables.ContainsKey(d.Name))
                        {
                            SavedDrawables.Add(d.Name, d);
                            SavedTextures.Add(d, t);
                            UpdateModelsUI();
                        }
                        else if (v == false && SavedDrawables.ContainsKey(d.Name))
                        {
                            SavedDrawables.Remove(d.Name);
                            SavedTextures.Remove(d);
                            UpdateModelsUI();
                        }
                        break;
                    case "EnableHairScale":
                        Renderer.SelDrawable.IsHairScaleEnabled = bool.Parse(value);
                        break;
                    case "HairScaleValue":
                        Renderer.SelDrawable.HairScaleValue = Convert.ToSingle(value);
                        break;
                    case "EnableHighHeels":
                        Renderer.SelDrawable.IsHighHeelsEnabled = bool.Parse(value);
                        Renderer.renderfloor = Renderer.SelDrawable.IsHighHeelsEnabled;
                        break;
                    case "HighHeelsValue":
                        Renderer.SelDrawable.HighHeelsValue = Convert.ToSingle(value) / 10;
                        Renderer.renderfloor = Renderer.SelDrawable.IsHighHeelsEnabled;
                        highheelvaluechanged = true;
                        break;
                    case "GenderChanged":
                        LoadPed(PedModel);
                        break;
                    default:
                        break;
                }
            }
        }

        private void UpdatePolygonVertexCountLabels()
        {
            if (Renderer.SelDrawable != null)
            {
                int polycount = 0;
                int vertcount = 0;
                foreach (var model in Renderer.SelDrawable.DrawableModels.High)
                {
                    if (model.Geometries != null)
                    {
                        foreach (var geom in model.Geometries)
                        {
                            polycount += (int)(geom.IndicesCount / 3);
                            vertcount += geom.VerticesCount;
                        }
                    }
                }
                PolygonCountText.Text = polycount.ToString();
                VertexCountText.Text = vertcount.ToString();
            }
            else
            {
                PolygonCountText.Text = "0";
                VertexCountText.Text = "0";
            }
        }

        public void LoadModel(YftFile yft, bool movecamera = true)
        {
            if (yft == null) return;

            //FileName = yft.Name;
            //Yft = yft;

            var dr = yft.Fragment?.Drawable;
            // Don't move camera if we have an active preset
            if (movecamera && (dr != null) && _activePresetName == null)
            {
                MoveCameraToView(dr.BoundingCenter, dr.BoundingSphereRadius);
            }

            //UpdateModelsUI(yft.Fragment.Drawable);
        }

        // ── GustavosAssetEditor: generic vehicle/weapon model preview ───────────────────────────────
        // Load a YFT (vehicle/weapon/prop) from the game cache by model name (e.g. "adder", "w_ar_carbinerifle").
        public YftFile GcGetYft(string name)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name) || GameFileCache == null) return null;
                return GameFileCache.GetYft(JenkHash.GenHash(name.ToLowerInvariant()));
            }
            catch { return null; }
        }

        // Show a fragment/drawable in the viewport (NOT via the ped path). Optional live skin: a
        // "<liveTex>.dds" in <liveDir> is picked up + hot-reloaded each frame, applied as a diffuse
        // override so the studio can preview the skin on the actual model.
        public void GcShowModel(YftFile yft, string liveDir = null, string liveTex = null)
        {
            try
            {
                DrawableBase dr = yft?.Fragment?.Drawable;
                if (dr == null) return;

                _gcModelDrawable = dr;
                _gcModelTxd = (dr as Drawable)?.ShaderGroup?.TextureDictionary;
                _gcModelLiveDir = liveDir;
                _gcModelLiveTex = liveTex;
                _gcLiveTexCache = null;
                _gcModelMode = true;

                try { MoveCameraToView(dr.BoundingCenter, dr.BoundingSphereRadius); } catch { }
            }
            catch (Exception ex) { LogError($"GcShowModel failed: {ex.Message}"); }
        }

        // Return to the normal ped view.
        public void GcClearModel()
        {
            _gcModelMode = false;
            _gcModelDrawable = null;
            _gcModelTxd = null;
            _gcLiveTexCache = null;
        }

        public bool GcModelActive => _gcModelMode;

        private void RenderGcModel()
        {
            var d = _gcModelDrawable;
            if (d == null) return;
            try
            {
                Texture ltex = null;
                if (!string.IsNullOrEmpty(_gcModelLiveDir) && !string.IsNullOrEmpty(_gcModelLiveTex))
                {
                    var ddsPath = System.IO.Path.Combine(_gcModelLiveDir, _gcModelLiveTex + ".dds");
                    if (File.Exists(ddsPath))
                    {
                        var lw = File.GetLastWriteTime(ddsPath);
                        if (_gcLiveTexCache == null || lw > _gcLiveTexTime)
                        {
                            _gcLiveTexCache = DDSIO.GetTexture(File.ReadAllBytes(ddsPath));
                            _gcLiveTexTime = lw;
                        }
                        ltex = _gcLiveTexCache;
                    }
                }

                // entity=null → identity transform; the fragment carries its own skeleton, so no ped
                // context is needed. shouldOverride=true only when we actually have a live skin.
                Renderer.RenderDrawable(d, null, null, 0, _gcModelTxd, ltex, null, null, null, false, ltex != null);
            }
            catch (Exception ex)
            {
                LogError($"GC model preview render failed: {ex.Message}");
                _gcModelMode = false;
            }
        }

        private void PopulateCompCombo(List<ComponentComboItem> c, MCPVComponentData compData)
        {
            if (compData?.DrawblData3 == null) return;
            foreach (var item in compData.DrawblData3)
            {
                c.Add(new ComponentComboItem(item));
            }
        }

        // GustavosClothes: public wrapper to set a base ped component (e.g. hair) from the host app
        public void SetComponentPublic(int compIndex, int itemIndex)
        {
            try { SetComponentDrawable(compIndex, itemIndex); } catch { }
        }

        // GustavosClothes: split a body component's LEFT/RIGHT halves onto different halves of a
        // DOUBLE-WIDE texture so mirror-shared limbs (the two arms on UPPR, the two legs on LOWR) can be
        // tattooed independently in the preview. Every U is halved (original → left texture half); the
        // +X side is shifted +0.5 into the right half. For UPPR only the arm band (UV V < 0.5, or clearly
        // lateral |X|>0.30) is split so the torso stays whole; LOWR is split entirely by side. Backs up +
        // restores the vertex bytes and invalidates the render cache so the GPU re-uploads the mesh. The
        // host app supplies the matching double-wide texture per component via SetLiveTexturePath.
        private System.Collections.Generic.Dictionary<DrawableGeometry, byte[]> _gcUpprUvBackup;

        // Legs cannot be separated by a UV-only edit: the mesh is continuous across the centre (no gap),
        // so any plane cuts through triangles and smears the texture. We instead CUT the leg mesh —
        // duplicating boundary vertices so each triangle sits wholly in one texture half — which changes
        // the vertex/index buffers, hence a richer backup to restore.
        private sealed class GcCutBackup
        {
            public byte[] VertexBytes; public int VertexCount;
            public ushort[] Indices; public uint IndicesCount;
            public ushort GeomVerticesCount; public uint GeomIndicesCount; public uint GeomTrianglesCount;
        }
        private System.Collections.Generic.Dictionary<DrawableGeometry, GcCutBackup> _gcCutBackup;

        public bool GcArmSeparationActive => _gcUpprUvBackup != null;

        public void SetTattooArmSeparation(bool on)
        {
            try
            {
                if (SelectedPed?.Drawables == null) return;

                if (!on)
                {
                    if (_gcUpprUvBackup != null)
                    {
                        foreach (var kv in _gcUpprUvBackup)
                        {
                            var vb = kv.Key?.VertexData?.VertexBytes;
                            if (vb != null && kv.Value != null && kv.Value.Length == vb.Length)
                                System.Buffer.BlockCopy(kv.Value, 0, vb, 0, vb.Length);
                        }
                        _gcUpprUvBackup = null;
                    }
                    if (_gcCutBackup != null)
                    {
                        foreach (var kv in _gcCutBackup)
                        {
                            var geom = kv.Key; var b = kv.Value;
                            if (geom?.VertexData == null || b == null) continue;
                            geom.VertexData.VertexBytes = b.VertexBytes;
                            geom.VertexData.VertexCount = b.VertexCount;
                            if (geom.IndexBuffer != null) { geom.IndexBuffer.Indices = b.Indices; geom.IndexBuffer.IndicesCount = b.IndicesCount; }
                            geom.VerticesCount = b.GeomVerticesCount;
                            geom.IndicesCount = b.GeomIndicesCount;
                            geom.TrianglesCount = b.GeomTrianglesCount;
                        }
                        _gcCutBackup = null;
                    }
                    foreach (var comp in new[] { 3, 4 })
                    {
                        var d = comp < SelectedPed.Drawables.Length ? SelectedPed.Drawables[comp] : null;
                        if (d != null) Renderer?.RenderableCache?.InvalidateDrawable(d);
                    }
                    return;
                }

                if (_gcUpprUvBackup != null) return; // already separated
                _gcUpprUvBackup = new System.Collections.Generic.Dictionary<DrawableGeometry, byte[]>();
                _gcCutBackup = new System.Collections.Generic.Dictionary<DrawableGeometry, GcCutBackup>();
                GcSplitComponent(3);      // arms: clean lateral gap → UV-only split (keep torso whole)
                // LEGS are intentionally NOT split. The leg/pelvis mesh is continuous across the centre and
                // the two legs share mirrored UV texels, so any UV split or mesh cut leaves a visible seam /
                // texture tear on one leg (measured + confirmed with the user). We keep the leg mesh intact —
                // a leg tattoo previews on BOTH legs, but the built resource still isolates it per-leg via the
                // GTA ZONE. See GcCutComponentBySide (kept, unused) if a shader-based split is attempted later.
            }
            catch { }
        }

        // UV-only split (used for arms, comp 3): halve every U into the left texture half, shift the
        // clearly-lateral +X limb into the right half. Works because arms have a real lateral gap, so no
        // triangle straddles the split — see GcCutComponentBySide for why legs need a real cut instead.
        private void GcSplitComponent(int comp)
        {
            if (comp >= SelectedPed.Drawables.Length) return;
            var drawable = SelectedPed.Drawables[comp];
            if (drawable == null) return;
            var models = drawable.DrawableModels?.High ?? drawable.AllModels;
            if (models == null) return;
            const int uvc = 6, posc = 0;
            foreach (var model in models)
            {
                if (model?.Geometries == null) continue;
                foreach (var geom in model.Geometries)
                {
                    var vd = geom?.VertexData;
                    if (vd?.VertexBytes == null || vd.Info == null) continue;
                    if ((vd.Info.Flags & (1u << uvc)) == 0) continue;
                    bool hasPos = (vd.Info.Flags & (1u << posc)) != 0;
                    bool half = vd.Info.GetComponentType(uvc) == VertexComponentType.Half2;
                    _gcUpprUvBackup[geom] = (byte[])vd.VertexBytes.Clone();
                    for (int i = 0; i < vd.VertexCount; i++)
                    {
                        Vector2 uv;
                        if (half) { var h = vd.GetHalf2(i, uvc); uv = new Vector2((float)h.X, (float)h.Y); }
                        else uv = vd.GetVector2(i, uvc);
                        float u = uv.X * 0.5f;
                        float px = hasPos ? vd.GetVector3(i, posc).X : 0f;
                        bool rightHalf = px > 0f && (uv.Y < 0.5f || System.Math.Abs(px) > 0.30f); // arm band or clearly lateral; torso stays whole
                        if (rightHalf) u += 0.5f;
                        if (half) vd.SetHalf2(i, uvc, new Half2(u, uv.Y));
                        else vd.SetVector2(i, uvc, new Vector2(u, uv.Y));
                    }
                }
            }
            Renderer?.RenderableCache?.InvalidateDrawable(drawable);
        }

        // Real mesh cut for LEGS (comp 4). The leg/pelvis mesh is continuous across the centreline
        // (measured: verts fill px -0.21..+0.21 with no gap), so a UV-only plane split cuts through
        // triangles and smears half the texture across the leg = a seam. Instead we CLIP each triangle by
        // the plane px=0: triangles that cross it get new vertices inserted exactly on the plane (position
        // on px=0, UV interpolated; other attributes copied from the nearer endpoint so normals/tangents/
        // skin weights stay valid). Each sub-triangle then sits wholly on one side and gets that side's U
        // (left half = original skin, right half = its identical copy). The boundary is a clean straight
        // line on px=0 — no zigzag, no stretch — and a per-leg tattoo shows only on its own half.
        private void GcCutComponentBySide(int comp)
        {
            if (comp >= SelectedPed.Drawables.Length) return;
            var drawable = SelectedPed.Drawables[comp];
            if (drawable == null) return;
            var models = drawable.DrawableModels?.High ?? drawable.AllModels;
            if (models == null) return;
            const int uvc = 6, posc = 0;
            foreach (var model in models)
            {
                if (model?.Geometries == null) continue;
                foreach (var geom in model.Geometries)
                {
                    var vd = geom?.VertexData;
                    if (vd?.VertexBytes == null || vd.Info == null) continue;
                    if ((vd.Info.Flags & (1u << uvc)) == 0) continue;
                    if ((vd.Info.Flags & (1u << posc)) == 0) continue;      // need positions to classify
                    var ib = geom.IndexBuffer;
                    if (ib?.Indices == null || ib.Indices.Length < 3) continue;

                    bool half = vd.Info.GetComponentType(uvc) == VertexComponentType.Half2;
                    int stride = vd.VertexStride;
                    byte[] src = vd.VertexBytes;
                    ushort[] idx = ib.Indices;
                    int vcount = vd.VertexCount;

                    // snapshot for restore
                    _gcCutBackup[geom] = new GcCutBackup
                    {
                        VertexBytes = src, VertexCount = vcount,
                        Indices = idx, IndicesCount = ib.IndicesCount,
                        GeomVerticesCount = geom.VerticesCount, GeomIndicesCount = geom.IndicesCount,
                        GeomTrianglesCount = geom.TrianglesCount,
                    };

                    // capture original UVs and positions before rebuilding
                    var origUV = new Vector2[vcount];
                    var pos = new Vector3[vcount];
                    for (int i = 0; i < vcount; i++)
                    {
                        if (half) { var h = vd.GetHalf2(i, uvc); origUV[i] = new Vector2((float)h.X, (float)h.Y); }
                        else origUV[i] = vd.GetVector2(i, uvc);
                        pos[i] = vd.GetVector3(i, posc);
                    }

                    // Extended vertex pool: originals [0..vcount), then synthesized plane-intersection verts.
                    var extBytes = new System.Collections.Generic.List<byte[]>();
                    var extUV = new System.Collections.Generic.List<Vector2>();
                    var extPos = new System.Collections.Generic.List<Vector3>();
                    int AddIntersection(int a, int b)
                    {
                        float da = pos[a].X, db = pos[b].X;
                        float t = (System.Math.Abs(da - db) < 1e-8f) ? 0f : da / (da - db);
                        if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                        var P = pos[a] + (pos[b] - pos[a]) * t; P.X = 0f;
                        var UV = origUV[a] + (origUV[b] - origUV[a]) * t;
                        int nearer = (t < 0.5f) ? a : b;
                        var by = new byte[stride];
                        System.Buffer.BlockCopy(src, nearer * stride, by, 0, stride);   // keep normal/tangent/skin of nearer vert
                        extBytes.Add(by); extUV.Add(UV); extPos.Add(P);
                        return vcount + extBytes.Count - 1;
                    }
                    Vector2 UVof(int ext) => ext < vcount ? origUV[ext] : extUV[ext - vcount];

                    var map = new System.Collections.Generic.Dictionary<long, int>(vcount * 2); // (ext*2 + side) -> newIndex
                    var newVertExt = new System.Collections.Generic.List<int>(vcount);
                    var newVertRight = new System.Collections.Generic.List<bool>(vcount);
                    var newIdx = new System.Collections.Generic.List<ushort>(idx.Length);

                    int GetOrAdd(int ext, bool right)
                    {
                        long key = (long)ext * 2 + (right ? 1 : 0);
                        if (map.TryGetValue(key, out int ni)) return ni;
                        ni = newVertExt.Count;
                        newVertExt.Add(ext); newVertRight.Add(right); map[key] = ni;
                        return ni;
                    }
                    void EmitFan(System.Collections.Generic.List<int> poly, bool right)
                    {
                        for (int k = 1; k + 1 < poly.Count; k++)
                        {
                            newIdx.Add((ushort)GetOrAdd(poly[0], right));
                            newIdx.Add((ushort)GetOrAdd(poly[k], right));
                            newIdx.Add((ushort)GetOrAdd(poly[k + 1], right));
                        }
                    }

                    var tri = new int[3]; var rs = new bool[3];
                    var rightPoly = new System.Collections.Generic.List<int>(4);
                    var leftPoly = new System.Collections.Generic.List<int>(4);
                    int tris = idx.Length / 3;
                    for (int t = 0; t < tris; t++)
                    {
                        int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
                        bool ra = pos[a].X > 0f, rb = pos[b].X > 0f, rc = pos[c].X > 0f;
                        int cnt = (ra ? 1 : 0) + (rb ? 1 : 0) + (rc ? 1 : 0);
                        if (cnt == 3) { newIdx.Add((ushort)GetOrAdd(a, true)); newIdx.Add((ushort)GetOrAdd(b, true)); newIdx.Add((ushort)GetOrAdd(c, true)); continue; }
                        if (cnt == 0) { newIdx.Add((ushort)GetOrAdd(a, false)); newIdx.Add((ushort)GetOrAdd(b, false)); newIdx.Add((ushort)GetOrAdd(c, false)); continue; }

                        // triangle crosses px=0 → clip into a right-side and a left-side polygon (winding preserved)
                        tri[0] = a; tri[1] = b; tri[2] = c; rs[0] = ra; rs[1] = rb; rs[2] = rc;
                        rightPoly.Clear(); leftPoly.Clear();
                        for (int k = 0; k < 3; k++)
                        {
                            int cur = tri[k]; bool curR = rs[k], nxtR = rs[(k + 1) % 3];
                            if (curR) rightPoly.Add(cur); else leftPoly.Add(cur);
                            if (curR != nxtR) { int ix = AddIntersection(cur, tri[(k + 1) % 3]); rightPoly.Add(ix); leftPoly.Add(ix); }
                        }
                        if (rightPoly.Count >= 3) EmitFan(rightPoly, true);
                        if (leftPoly.Count >= 3) EmitFan(leftPoly, false);
                    }

                    int nvc = newVertExt.Count;
                    if (nvc > 65535) continue;   // ushort index limit — leave this geom unsplit rather than corrupt it

                    // rebuild vertex buffer (originals copied whole; synth verts from the extended pool)
                    var nb = new byte[nvc * stride];
                    for (int ni = 0; ni < nvc; ni++)
                    {
                        int ext = newVertExt[ni];
                        if (ext < vcount) System.Buffer.BlockCopy(src, ext * stride, nb, ni * stride, stride);
                        else System.Buffer.BlockCopy(extBytes[ext - vcount], 0, nb, ni * stride, stride);
                    }

                    vd.VertexBytes = nb; vd.VertexCount = nvc;
                    ib.Indices = newIdx.ToArray(); ib.IndicesCount = (uint)newIdx.Count;
                    geom.VerticesCount = (ushort)nvc;
                    geom.IndicesCount = (uint)newIdx.Count;
                    geom.TrianglesCount = (uint)(newIdx.Count / 3);

                    for (int ni = 0; ni < nvc; ni++)
                    {
                        int ext = newVertExt[ni];
                        var uv0 = UVof(ext);
                        // Split on the V axis (texture stacked vertically), NOT U. The leg's natural cylinder
                        // seam is a constant-U line running DOWN the leg; halving U put it on the atlas boundary
                        // (u'=0.5) and it bled the full length. Halving V puts the boundary crossways → the
                        // artifact is a short ring at a leg end (hip under shorts / ankle) instead of a long line.
                        float v = uv0.Y * 0.5f + (newVertRight[ni] ? 0.5f : 0f);
                        if (half) vd.SetHalf2(ni, uvc, new Half2(uv0.X, v));
                        else vd.SetVector2(ni, uvc, new Vector2(uv0.X, v));
                        if (ext >= vcount) vd.SetVector3(ni, posc, extPos[ext - vcount]);   // move synth vert onto the plane
                    }
                }
            }
            Renderer?.RenderableCache?.InvalidateDrawable(drawable);
        }

        // GustavosClothes: how many variants a component has for the currently loaded ped (0 = unknown/not loaded)
        public int GcGetComponentCount(int compIndex)
        {
            if (compIndex < 0 || compIndex >= ComponentComboBoxes.Count) return 0;
            return ComponentComboBoxes[compIndex].Count;
        }

        // GustavosClothes: hide a base ped component entirely (empty name → null drawable)
        public void HideComponentPublic(int compIndex)
        {
            try { SelectedPed.SetComponentDrawable(compIndex, "", "", GameFileCache); } catch { }
        }

        // GustavosClothes: set the 3D viewport background (clear) colour from the host app.
        public void SetBackgroundColorPublic(float r, float g, float b)
        {
            try { if (Renderer?.DXMan != null) Renderer.DXMan.clearcolour = new Color(r, g, b, 1.0f); } catch { }
        }

        // GustavosClothes: chroma-key transparent background. The renderer clears to a magenta key
        // and the overlay window keys that colour out (LWA_COLORKEY) — so the app's background
        // artwork shows through behind the ped. Works because DXManager uses the BitBlt swap model.
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        private const int GWL_EXSTYLE_PV = -20;
        private const int WS_EX_LAYERED_PV = 0x00080000;
        private const uint LWA_COLORKEY_PV = 0x00000001;

        public void SetTransparentBackground(bool on)
        {
            try
            {
                if (on)
                {
                    // Pure magenta — practically never appears on skin/clothing.
                    if (Renderer?.DXMan != null) Renderer.DXMan.clearcolour = new Color(1.0f, 0.0f, 1.0f, 1.0f);
                    var ex = GetWindowLong(Handle, GWL_EXSTYLE_PV);
                    SetWindowLong(Handle, GWL_EXSTYLE_PV, ex | WS_EX_LAYERED_PV);
                    SetLayeredWindowAttributes(Handle, 0x00FF00FFu /* COLORREF 0x00BBGGRR */, 0, LWA_COLORKEY_PV);
                }
                else
                {
                    var ex = GetWindowLong(Handle, GWL_EXSTYLE_PV);
                    SetWindowLong(Handle, GWL_EXSTYLE_PV, ex & ~WS_EX_LAYERED_PV);
                    if (Renderer?.DXMan != null) Renderer.DXMan.clearcolour = new Color(0.04f, 0.04f, 0.06f, 1.0f);
                }
            }
            catch { }
        }

        // GustavosClothes: preview background. mode 0 = transparent (color-key → WPF brand bg shows),
        // else a solid studio colour (the color-key layering is removed so it renders opaque).
        public void GcSetBackground(int mode)
        {
            try
            {
                if (mode == 0) { SetTransparentBackground(true); return; }
                SetTransparentBackground(false);   // drop the color-key layered style
                if (Renderer?.DXMan == null) return;
                switch (mode)
                {
                    case 1: Renderer.DXMan.clearcolour = new Color(0.04f, 0.04f, 0.06f, 1.0f); break; // dark
                    case 2: Renderer.DXMan.clearcolour = new Color(0.55f, 0.55f, 0.58f, 1.0f); break; // studio grey
                    case 3: Renderer.DXMan.clearcolour = new Color(0.10f, 0.13f, 0.22f, 1.0f); break; // deep blue
                    case 4: Renderer.DXMan.clearcolour = new Color(0.95f, 0.95f, 0.96f, 1.0f); break; // white
                }
            }
            catch { }
        }

        // GustavosClothes: enable/disable live texture editing (watches folder for *.dds).
        // targetName restricts the live texture to ONE worn drawable so it doesn't bleed onto
        // every other item worn at the same time.
        public string liveTextureTargetName = null;
        // Enable per-part live textures by pointing at the shared live folder. Each worn drawable
        // picks up its own "<drawableName>.dds" — so multiple parts can be edited concurrently.
        public void SetLiveTexturePath(string path, string targetName = null)
        {
            liveTexturePath = path;
            liveTextureTargetName = targetName;
        }
        public void ClearLiveTexturePath()
        {
            liveTexturePath = null; liveTextureTargetName = null;
            liveTexTimes.Clear(); liveTexCache.Clear();
        }
        // Stop live-overriding ONE part (after its edit is baked) without affecting the others.
        public void RemoveLiveTexture(string drawableName)
        {
            if (drawableName == null) return;
            liveTexTimes.Remove(drawableName); liveTexCache.Remove(drawableName);
        }

        // ── GustavosClothes: isolated 3D clothing thumbnails ─────────────────────────────────────────
        // The archive shows the flat diffuse texture on its cards. To get a real 3D preview we render the
        // ONE garment on the ped (isolated from other worn items) to the backbuffer, capture it, and let
        // the app crop/key/resize it into a card PNG. Rendered in the render loop BEFORE the live frame so
        // the user never sees the off-screen pass. Raw frame = R8G8B8A8 (RGBA), magenta = background key.
        public sealed class GcThumbnailFrame { public byte[] Rgba; public int Width; public int Height; }
        private sealed class GcThumbReq
        {
            public Drawable Drawable; public TextureDictionary Tex; public int Component; public int Warmup;
            public DrawableBase Model; public TextureDictionary ModelTxd; public bool IsModel;   // vehicle/weapon/prop
            public System.Threading.Tasks.TaskCompletionSource<GcThumbnailFrame> Tcs;
        }
        private readonly System.Collections.Concurrent.ConcurrentQueue<GcThumbReq> _gcThumbQueue
            = new System.Collections.Concurrent.ConcurrentQueue<GcThumbReq>();
        private GcThumbReq _gcThumbActive;
        private bool _gcThumbRendering;   // true only during the isolated thumbnail render pass
        private SharpDX.Direct3D11.Texture2D _gcStaging, _gcResolve;

        /// <summary>Queue an isolated 3D thumbnail render for one clothing drawable. Completes with the
        /// captured RGBA frame (magenta background) once the item has streamed in, or null on failure.</summary>
        public System.Threading.Tasks.Task<GcThumbnailFrame> GcRequestThumbnailAsync(Drawable d, TextureDictionary t, int component)
        {
            var r = new GcThumbReq
            {
                Drawable = d, Tex = t, Component = component, Warmup = 22,
                Tcs = new System.Threading.Tasks.TaskCompletionSource<GcThumbnailFrame>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously),
            };
            if (d == null) { r.Tcs.SetResult(null); return r.Tcs.Task; }
            _gcThumbQueue.Enqueue(r);
            return r.Tcs.Task;
        }

        /// <summary>Queue an isolated 3D thumbnail render for a standalone MODEL (vehicle / weapon / prop /
        /// aircraft / boat) — framed to its bounding sphere on a magenta background.</summary>
        public System.Threading.Tasks.Task<GcThumbnailFrame> GcRequestModelThumbnailAsync(DrawableBase model, TextureDictionary txd)
        {
            var r = new GcThumbReq
            {
                Model = model, ModelTxd = txd, IsModel = true, Warmup = 26,
                Tcs = new System.Threading.Tasks.TaskCompletionSource<GcThumbnailFrame>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously),
            };
            if (model == null) { r.Tcs.SetResult(null); return r.Tcs.Task; }
            _gcThumbQueue.Enqueue(r);
            return r.Tcs.Task;
        }

        private void GcProcessThumbnail(SharpDX.Direct3D11.DeviceContext context)
        {
            if (_gcThumbActive == null && !_gcThumbQueue.TryDequeue(out _gcThumbActive)) return;
            var req = _gcThumbActive;

            // save the live camera + clear colour so the on-screen view is untouched
            var camPos = camera.FollowEntity.Position;
            var camTD = camera.TargetDistance; var camCD = camera.CurrentDistance;
            var camRot = camera.CurrentRotation; var camTRot = camera.TargetRotation;
            var savedClear = Renderer.DXMan.clearcolour;
            try
            {
                if (req.IsModel)
                {
                    MoveCameraToView(req.Model.BoundingCenter, req.Model.BoundingSphereRadius);
                    camera.CurrentRotation = new Vector3(0.9f * (float)Math.PI, 0.25f, 0f);   // 3/4 product angle
                    camera.TargetRotation = camera.CurrentRotation;
                    camera.UpdateProj = true;
                }
                else GcFrameThumbCamera(req.Component);
                Renderer.DXMan.clearcolour = new Color(1f, 0f, 1f, 1f);   // magenta background key
                Renderer.Update(0f, 0, 0);
                Renderer.BeginRender(context);
                Renderer.SelectedDrawable = null;
                if (req.IsModel)
                {
                    // entity=null → identity transform; the model carries its own skeleton (same as RenderGcModel).
                    try { Renderer.RenderDrawable(req.Model, null, null, 0, req.ModelTxd, null, null, null, null, false, false); } catch { }
                }
                else
                {
                    _gcThumbRendering = true;
                    try { RenderSelectedItem(req.Drawable, req.Tex); } catch { }   // ONLY the garment (no ped body)
                    finally { _gcThumbRendering = false; }
                }
                Renderer.RenderQueued();
                Renderer.RenderFinalPass();
                Renderer.EndRender();

                if (--req.Warmup <= 0)
                {
                    GcThumbnailFrame frame = null;
                    try { frame = GcCaptureBackbuffer(); } catch { frame = null; }
                    _gcThumbActive = null;
                    req.Tcs.TrySetResult(frame);
                }
            }
            catch
            {
                var r = _gcThumbActive; _gcThumbActive = null; r?.Tcs.TrySetResult(null);
            }
            finally
            {
                Renderer.DXMan.clearcolour = savedClear;
                camera.FollowEntity.Position = camPos;
                camera.TargetDistance = camTD; camera.CurrentDistance = camCD;
                camera.CurrentRotation = camRot; camera.TargetRotation = camTRot;
                camera.UpdateProj = true;
            }
        }

        // Front-facing framing per ped component (Z-up; ped origin ≈ waist, feet ≈ -0.97, head ≈ +0.65).
        private void GcFrameThumbCamera(int component)
        {
            float centerZ, dist;
            switch (component)
            {
                case 3: case 8: case 9: case 11:                 // uppr / undershirt / armor / top (jbib)
                    centerZ = 0.15f; dist = 1.45f; break;
                case 4: centerZ = -0.45f; dist = 1.55f; break;  // lowr — legs
                case 6: centerZ = -0.85f; dist = 0.95f; break;  // feet — shoes
                case 0: case 1: case 2: centerZ = 0.60f; dist = 0.70f; break; // head/berd/hair
                default: centerZ = -0.15f; dist = 2.10f; break; // full body
            }
            camera.FollowEntity.Position = new Vector3(0f, 0f, centerZ);
            camera.TargetDistance = camera.CurrentDistance = dist;
            camera.CurrentRotation = new Vector3((float)Math.PI, 0.12f, 0f);
            camera.TargetRotation = camera.CurrentRotation;
            camera.UpdateProj = true;
        }

        private GcThumbnailFrame GcCaptureBackbuffer()
        {
            var dx = Renderer.DXMan;
            var dev = dx.device; var ctx = dx.context; var bb = dx.backbuffer;
            if (dev == null || ctx == null || bb == null) return null;
            var desc = bb.Description;
            int w = desc.Width, h = desc.Height;

            SharpDX.Direct3D11.Texture2D copySrc = bb;
            if (desc.SampleDescription.Count > 1)   // MSAA backbuffer → resolve to a single-sample copy first
            {
                if (_gcResolve == null || _gcResolve.Description.Width != w || _gcResolve.Description.Height != h)
                {
                    _gcResolve?.Dispose();
                    _gcResolve = new SharpDX.Direct3D11.Texture2D(dev, new SharpDX.Direct3D11.Texture2DDescription
                    {
                        Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = desc.Format,
                        SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                        Usage = SharpDX.Direct3D11.ResourceUsage.Default,
                        BindFlags = SharpDX.Direct3D11.BindFlags.ShaderResource,
                        CpuAccessFlags = SharpDX.Direct3D11.CpuAccessFlags.None,
                        OptionFlags = SharpDX.Direct3D11.ResourceOptionFlags.None,
                    });
                }
                ctx.ResolveSubresource(bb, 0, _gcResolve, 0, desc.Format);
                copySrc = _gcResolve;
            }

            if (_gcStaging == null || _gcStaging.Description.Width != w || _gcStaging.Description.Height != h)
            {
                _gcStaging?.Dispose();
                _gcStaging = new SharpDX.Direct3D11.Texture2D(dev, new SharpDX.Direct3D11.Texture2DDescription
                {
                    Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = desc.Format,
                    SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                    Usage = SharpDX.Direct3D11.ResourceUsage.Staging,
                    BindFlags = SharpDX.Direct3D11.BindFlags.None,
                    CpuAccessFlags = SharpDX.Direct3D11.CpuAccessFlags.Read,
                    OptionFlags = SharpDX.Direct3D11.ResourceOptionFlags.None,
                });
            }

            ctx.CopyResource(copySrc, _gcStaging);
            var box = ctx.MapSubresource(_gcStaging, 0, SharpDX.Direct3D11.MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                var bytes = new byte[w * h * 4];
                for (int y = 0; y < h; y++)
                    System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, bytes, y * w * 4, w * 4);
                return new GcThumbnailFrame { Rgba = bytes, Width = w, Height = h };
            }
            finally { ctx.UnmapSubresource(_gcStaging, 0); }
        }

        private void SetComponentDrawable(int compIndex, int itemIndex)
        {
            var s = ComponentComboBoxes[compIndex][itemIndex];

            SelectedPed.SetComponentDrawable(compIndex, s.DrawableName, s.TextureName, GameFileCache);

            UpdateModelsUI();
        }

        private void LoadClipDict(string name)
        {
            var ycdhash = JenkHash.GenHash(name.ToLowerInvariant());
            var ycd = GameFileCache.GetYcd(ycdhash);
            while ((ycd != null) && (!ycd.Loaded))
            {
                Thread.Sleep(1);//kinda hacky
                ycd = GameFileCache.GetYcd(ycdhash);
            }

            SelectedPed.Ycd = ycd;

            ClipComboBox.Items.Clear();
            ClipComboBox.Items.Add("");

            if (ycd?.ClipMapEntries == null)
            {
                ClipComboBox.SelectedIndex = 0;
                SelectedPed.AnimClip = null;
                return;
            }

            List<string> items = new List<string>();
            foreach (var cme in ycd.ClipMapEntries)
            {
                if (cme.Clip != null)
                {
                    items.Add(cme.Clip.ShortName);
                }
            }

            items.Sort();
            foreach (var item in items)
            {
                ClipComboBox.Items.Add(item);
            }
        }

        private void SelectClip(string name)
        {
            MetaHash cliphash = JenkHash.GenHash(name);
            ClipMapEntry cme = null;
            SelectedPed.Ycd?.ClipMap?.TryGetValue(cliphash, out cme);
            SelectedPed.AnimClip = cme;

            PlaybackSpeedTrackBar.Value = 60;
            UpdatePlaybackSpeedLabel();
        }
        private void UpdateTimeOfDayLabel()
        {
            int v = TimeOfDayTrackBar.Value;
            float fh = v / 60.0f;
            int ih = (int)fh;
            int im = v - (ih * 60);
            if (ih == 24) ih = 0;
            TimeOfDayLabel.Text = string.Format("{0:00}:{1:00}", ih, im);
        }

        private void UpdateControlInputs(float elapsed)
        {
            if (elapsed > 0.1f) elapsed = 0.1f;

            var s = Settings.Default;

            float moveSpeed = 2.0f;


            Input.Update();

            if (Input.ShiftPressed)
            {
                moveSpeed *= 5.0f;
            }
            if (Input.CtrlPressed)
            {
                moveSpeed *= 0.2f;
            }

            Vector3 movevec = Input.KeyboardMoveVec(false);

            if (Input.xbenable)
            {
                movevec.X += Input.xblx;
                movevec.Z -= Input.xbly;
                moveSpeed *= (1.0f + (Math.Min(Math.Max(Input.xblt, 0.0f), 1.0f) * 15.0f)); //boost with left trigger
                if (Input.ControllerButtonPressed(GamepadButtonFlags.A | GamepadButtonFlags.RightShoulder | GamepadButtonFlags.LeftShoulder))
                {
                    moveSpeed *= 5.0f;
                }
            }
            {
                //normal movement
                movevec *= elapsed * moveSpeed * Math.Min(camera.TargetDistance, 50.0f);
            }


            Vector3 movewvec = camera.ViewInvQuaternion.Multiply(movevec);
            camEntity.Position += movewvec;

            if (Input.xbenable)
            {
                camera.ControllerRotate(Input.xbrx, Input.xbry, elapsed);

                float zoom = 0.0f;
                float zoomspd = s.XInputZoomSpeed;
                float zoomamt = zoomspd * elapsed;
                if (Input.ControllerButtonPressed(GamepadButtonFlags.DPadUp)) zoom += zoomamt;
                if (Input.ControllerButtonPressed(GamepadButtonFlags.DPadDown)) zoom -= zoomamt;

                camera.ControllerZoom(zoom);
            }
        }

        private void PedsForm_Load(object sender, EventArgs e)
        {
            Init();
        }

        private void PedsForm_MouseDown(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = true; break;
                case MouseButtons.Right: MouseRButtonDown = true; break;
            }

            if (!ToolsPanelShowButton.Focused)
            {
                ToolsPanelShowButton.Focus(); //make sure no textboxes etc are focused!
            }

            MouseDownPoint = e.Location;
            MouseLastPoint = MouseDownPoint;

            if (MouseLButtonDown)
            {
            }

            if (MouseRButtonDown)
            {
                //SelectMousedItem();
            }

            MouseX = e.X; //to stop jumps happening on mousedown, sometimes the last MouseMove event was somewhere else... (eg after clicked a menu)
            MouseY = e.Y;
        }

        private void PedsForm_MouseUp(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = false; break;
                case MouseButtons.Right: MouseRButtonDown = false; break;
            }

        }

        private void PedsForm_MouseMove(object sender, MouseEventArgs e)
        {
            int dx = e.X - MouseX;
            int dy = e.Y - MouseY;

            {
                if (MouseLButtonDown)
                {
                    RotateCam(dx, dy);
                }
                if (MouseRButtonDown)
                {
                    if (Renderer.controllightdir)
                    {
                        Renderer.lightdirx += (dx * camera.Sensitivity);
                        Renderer.lightdiry += (dy * camera.Sensitivity);
                    }
                    else if (Renderer.controltimeofday)
                    {
                        float tod = Renderer.timeofday;
                        tod += (dx - dy) / 30.0f;
                        while (tod >= 24.0f) tod -= 24.0f;
                        while (tod < 0.0f) tod += 24.0f;
                        timecycle.SetTime(tod);
                        Renderer.timeofday = tod;

                        float fv = tod * 60.0f;
                        TimeOfDayTrackBar.Value = (int)fv;
                        UpdateTimeOfDayLabel();
                    }
                }

                UpdateMousePosition(e);
            }
        }

        private void PedsForm_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta != 0)
            {
                camera.MouseZoom(e.Delta);
                ClearActivePreset();
            }
        }

        private void PedsForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (ActiveControl is TextBox)
            {
                var tb = ActiveControl as TextBox;
                if (!tb.ReadOnly) return; //don't move the camera when typing!
            }
            if (ActiveControl is ComboBox)
            {
                var cb = ActiveControl as ComboBox;
                if (cb.DropDownStyle != ComboBoxStyle.DropDownList) return; //nontypable combobox
            }

            bool enablemove = true;// (!iseditmode) || (MouseLButtonDown && (GrabbedMarker == null) && (GrabbedWidget == null));

            Input.KeyDown(e, enablemove);

            var k = e.KeyCode;
            var kb = Input.keyBindings;
            bool ctrl = Input.CtrlPressed;
            bool shift = Input.ShiftPressed;


            if (!ctrl)
            {
                if (k == kb.MoveSlowerZoomIn)
                {
                    camera.MouseZoom(1);
                }
                if (k == kb.MoveFasterZoomOut)
                {
                    camera.MouseZoom(-1);
                }
            }
        }

        private void PedsForm_KeyUp(object sender, KeyEventArgs e)
        {
            Input.KeyUp(e);

            if (ActiveControl is TextBox)
            {
                var tb = ActiveControl as TextBox;
                if (!tb.ReadOnly) return; //don't move the camera when typing!
            }
            if (ActiveControl is ComboBox)
            {
                var cb = ActiveControl as ComboBox;
                if (cb.DropDownStyle != ComboBoxStyle.DropDownList) return; //non-typable combobox
            }
        }

        private void PedsForm_Deactivate(object sender, EventArgs e)
        {
            //try not to lock keyboard movement if the form loses focus.
            Input.KeyboardStop();
        }

        private void StatsUpdateTimer_Tick(object sender, EventArgs e)
        {
            StatsLabel.Text = Renderer.GetStatusText();

            if (Renderer.timerunning)
            {
                float fv = Renderer.timeofday * 60.0f;
                //TimeOfDayTrackBar.Value = (int)fv;
                UpdateTimeOfDayLabel();
            }
        }

        private void ToolsPanelShowButton_Click(object sender, EventArgs e)
        {
            ToolsPanel.Visible = true;
        }

        private void ToolsPanelHideButton_Click(object sender, EventArgs e)
        {
            ToolsPanel.Visible = false;
        }

        private void ToolsDragPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                toolsPanelResizing = true;
                toolsPanelResizeStartX = e.X + ToolsPanel.Left + ToolsDragPanel.Left;
                toolsPanelResizeStartLeft = ToolsPanel.Left;
                toolsPanelResizeStartRight = ToolsPanel.Right;
            }
        }

        private void ToolsDragPanel_MouseUp(object sender, MouseEventArgs e)
        {
            toolsPanelResizing = false;
        }

        private void ToolsDragPanel_MouseMove(object sender, MouseEventArgs e)
        {
            if (toolsPanelResizing)
            {
                int rx = e.X + ToolsPanel.Left + ToolsDragPanel.Left;
                int dx = rx - toolsPanelResizeStartX;
                ToolsPanel.Width = toolsPanelResizeStartRight - toolsPanelResizeStartLeft + dx;
            }
        }

        private void ModelsTreeView_AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (e.Node != null)
            {
                UpdatePersistedComponentVisibility(e.Node, e.Action);
                UpdateSelectionDrawFlags(e.Node);
            }
        }

        private bool IsPersistableComponentNode(TreeNode node)
        {
            return (node?.Parent == null) &&
                   !node.Text.StartsWith("Selected (") &&
                   !node.Text.StartsWith("Saved (");
        }

        private void UpdatePersistedComponentVisibility(TreeNode node, TreeViewAction action)
        {
            if (!IsPersistableComponentNode(node)) return;
            if ((action != TreeViewAction.ByMouse) && (action != TreeViewAction.ByKeyboard)) return;

            if (node.Checked)
            {
                _hiddenComponentNodeNames.Remove(node.Text);
            }
            else
            {
                _hiddenComponentNodeNames.Add(node.Text);
            }
        }

        private void ModelsTreeView_NodeMouseDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node != null)
            {
                e.Node.Checked = !e.Node.Checked;
                UpdatePersistedComponentVisibility(e.Node, TreeViewAction.ByMouse);
                //UpdateSelectionDrawFlags(e.Node);
            }
        }

        private void ModelsTreeView_KeyPress(object sender, KeyPressEventArgs e)
        {
            e.Handled = true; //stops annoying ding sound...
        }

        private void ShadowsCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            lock (Renderer.RenderSyncRoot)
            {
                Renderer.shaders.shadows = ShadowsCheckBox.Checked;
            }
        }

        private void ControlLightDirCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.controllightdir = ControlLightDirCheckBox.Checked;
        }

        private void TimeOfDayTrackBar_Scroll(object sender, EventArgs e)
        {
            int v = TimeOfDayTrackBar.Value;
            float fh = v / 60.0f;
            UpdateTimeOfDayLabel();
            lock (Renderer.RenderSyncRoot)
            {
                Renderer.timeofday = fh;
                timecycle.SetTime(Renderer.timeofday);
            }
        }

        private void WireframeCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.shaders.wireframe = WireframeCheckBox.Checked;
        }

        private void RenderModeComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            TextureSamplerComboBox.Enabled = false;
            TextureCoordsComboBox.Enabled = false;
            switch (RenderModeComboBox.Text)
            {
                default:
                case "Default":
                    Renderer.shaders.RenderMode = WorldRenderMode.Default;
                    break;
                case "Single texture":
                    Renderer.shaders.RenderMode = WorldRenderMode.SingleTexture;
                    TextureSamplerComboBox.Enabled = true;
                    TextureCoordsComboBox.Enabled = true;
                    break;
                case "Vertex normals":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexNormals;
                    break;
                case "Vertex tangents":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexTangents;
                    break;
                case "Vertex colour 1":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexColour;
                    Renderer.shaders.RenderVertexColourIndex = 1;
                    break;
                case "Vertex colour 2":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexColour;
                    Renderer.shaders.RenderVertexColourIndex = 2;
                    break;
                case "Vertex colour 3":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexColour;
                    Renderer.shaders.RenderVertexColourIndex = 3;
                    break;
                case "Texture coord 1":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 1;
                    break;
                case "Texture coord 2":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 2;
                    break;
                case "Texture coord 3":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 3;
                    break;
            }
        }

        private void TextureSamplerComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (TextureSamplerComboBox.SelectedItem is ShaderParamNames)
            {
                Renderer.shaders.RenderTextureSampler = (ShaderParamNames)TextureSamplerComboBox.SelectedItem;
            }
        }

        private void TextureCoordsComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            switch (TextureCoordsComboBox.Text)
            {
                default:
                case "Texture coord 1":
                    Renderer.shaders.RenderTextureSamplerCoord = 1;
                    break;
                case "Texture coord 2":
                    Renderer.shaders.RenderTextureSamplerCoord = 2;
                    break;
                case "Texture coord 3":
                    Renderer.shaders.RenderTextureSamplerCoord = 3;
                    break;
            }
        }

        private void SkeletonsCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.renderskeletons = SkeletonsCheckBox.Checked;
        }

        private void StatusBarCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            StatusStrip.Visible = StatusBarCheckBox.Checked;
        }

        private void ErrorConsoleCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            ConsolePanel.Visible = ErrorConsoleCheckBox.Checked;
        }

        private void PedNameComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (!GameFileCache.IsInited) return;

            LoadPed();
        }

        private void ClipDictComboBox_TextChanged(object sender, EventArgs e)
        {
            if (_suppressClipDictEvent) return;

            LoadClipDict(ClipDictComboBox.Text);
        }


        private void ClipComboBox_TextChanged(object sender, EventArgs e)
        {
            SelectClip(ClipComboBox.Text);
        }

        private void EnableRootMotionCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            SelectedPed.EnableRootMotion = EnableRootMotionCheckBox.Checked;
        }

        private void HDRRenderingCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            lock (Renderer.RenderSyncRoot)
            {
                Renderer.shaders.hdr = HDRRenderingCheckBox.Checked;
            }
        }

        private void EnableAnimationCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            ClipComboBox.Enabled = EnableAnimationCheckBox.Checked;
            ClipDictComboBox.Enabled = EnableAnimationCheckBox.Checked;
            CustomAnimComboBox.Enabled = EnableAnimationCheckBox.Checked;
            EnableRootMotionCheckBox.Enabled = EnableAnimationCheckBox.Checked;
            PlaybackSpeedTrackBar.Enabled = EnableAnimationCheckBox.Checked;

            if (EnableAnimationCheckBox.Checked)
            {
                LoadPed(PedNameComboBox.Text); //hacky reload ped to make it work
                LoadAnimsForModel(SelectedPed.Name);
            } 
            else
            {
                ClipDictComboBox.Text = "";
                ClipComboBox.Text = "";
                CustomAnimComboBox.Text = "";
            }
        }

        private void PlaybackSpeedTrackBar_Scroll(object sender, EventArgs e)
        {
            int v = PlaybackSpeedTrackBar.Value;
            float fh = v / 60.0f;
            UpdatePlaybackSpeedLabel();

            lock (Renderer.RenderSyncRoot)
            {
                SelectedPed.AnimClip.PlaybackSpeed = fh;
            }
        }

        private void UpdatePlaybackSpeedLabel()
        {
            int v = PlaybackSpeedTrackBar.Value;
            float fh = v / 60.0f;
            PlaybackSpeedLabel.Text = string.Format("{0:0.00}", fh);
        }

        private void OptionsComponent_UpDown_ValueChanged(object sender, EventArgs e)
        {
            var compId = Convert.ToInt32(((NumericUpDown)sender).Tag);
            var value = Convert.ToInt32(((NumericUpDown)sender).Value);

            SetComponentDrawable(compId, value);
        }

        private void Save_defaultComp_Click(object sender, EventArgs e)
        {
            //ugly as shit but yeah it works

            int index = PedNameComboBox.SelectedIndex;

            var head = Settings.Default.HeadComp.Split(';');
            head[index] = head_updown.Value.ToString();
            Settings.Default.HeadComp = string.Join(";", head);

            var berd = Settings.Default.BerdComp.Split(';');
            berd[index] = berd_updown.Value.ToString();
            Settings.Default.BerdComp = string.Join(";", berd);

            var hair = Settings.Default.HairComp.Split(';');
            hair[index] = hair_updown.Value.ToString();
            Settings.Default.HairComp = string.Join(";", hair);

            var uppr = Settings.Default.UpprComp.Split(';');
            uppr[index] = uppr_updown.Value.ToString();
            Settings.Default.UpprComp = string.Join(";", uppr);

            var lowr = Settings.Default.LowrComp.Split(';');
            lowr[index] = lowr_updown.Value.ToString();
            Settings.Default.LowrComp = string.Join(";", lowr);

            var feet = Settings.Default.FeetComp.Split(';');
            feet[index] = feet_updown.Value.ToString();
            Settings.Default.FeetComp = string.Join(";", feet);



            Settings.Default.Save();
        }

        private void LiveTexturePreview_Click(object sender, EventArgs e)
        {
            if (liveTexturePath != null)
            {
                liveTexturePath = null;
                Renderer.LiveTextureEnabled = false;
            }
            else
            {
                using (var fbd = new FolderBrowserDialog())
                {
                    if (fbd.ShowDialog() == DialogResult.OK)
                    {
                        liveTexturePath = fbd.SelectedPath;
                        Renderer.LiveTextureEnabled = true;
                    }
                }
            }

            liveTxtButton.Text = Renderer.LiveTextureEnabled ? "Disable" : "Enable";
            diffuseRadio.Enabled = !Renderer.LiveTextureEnabled;
            normalRadio.Enabled = !Renderer.LiveTextureEnabled;
            specularRadio.Enabled = !Renderer.LiveTextureEnabled;
        }

        private void liveTexture_CheckedChanged(object sender, EventArgs e)
        {
            RadioButton radioButton = sender as RadioButton;
            if (radioButton.Checked == true)
            {
                switch (radioButton.Text)
                {
                    case "Diffuse":
                        Renderer.LiveTextureSelectedMode = LiveTextureMode.Diffuse;
                        break;
                    case "Normal":
                        Renderer.LiveTextureSelectedMode = LiveTextureMode.Normal;
                        break;
                    case "Specular":
                        Renderer.LiveTextureSelectedMode = LiveTextureMode.Specular;
                        break;
                }
            }
        }

        private void FloorCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            floorUpDown.Enabled = floorCheckbox.Checked;
        }

        private void FloorUpDown_ValueChanged(object sender, EventArgs e)
        {
            var value = Convert.ToInt32(((NumericUpDown)sender).Value);

        }

        private void AutoRotateTimer_Tick(object sender, EventArgs e)
        {
            if (SelectedPed != null)
            {
                autoRotateAngle += AutoRotateSpeed * (float)Math.PI / 180f;
                if (autoRotateAngle > 2 * Math.PI) // Keep the autoRotateAngle within the 0 to 360
                {
                    autoRotateAngle -= 2 * (float)Math.PI;
                }

                Quaternion newRotation = Quaternion.RotationYawPitchRoll(0, 0, autoRotateAngle);
                SelectedPed.Rotation = newRotation;
                SelectedPed.UpdateEntity();
            }
        }

        private void AutoRotatePedCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (AutoRotatePedCheckBox.Checked)
            {
                autoRotateTimer.Start();
            }
            else
            {
                autoRotateTimer.Stop();
            }
        }

        private void OnlySelectedCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (OnlySelectedCheckBox.Checked == renderOnlySelected) { return; }
            renderOnlySelected = OnlySelectedCheckBox.Checked;
            
            UpdateModelsUI();
        }

        private void SetDefaultCameraPosition()
        {
            camera.FollowEntity = camEntity;
            camera.FollowEntity.Position = Vector3.Zero;// prevworldpos;

            // used to be Vector3.ForwardLH, but default animations rotates ped, so changed it to Vector3.ForwardRH 
            camera.FollowEntity.Orientation = Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardRH); 

            camera.TargetDistance = 2.0f;
            camera.CurrentDistance = 2.0f;
            camera.TargetRotation.Y = 0.2f;
            camera.CurrentRotation.Y = 0.2f;
            camera.TargetRotation.X = 1.0f * (float)Math.PI;
            camera.CurrentRotation.X = 1.0f * (float)Math.PI;

            if (SelectedPed != null)
            {
                // restart rotation angle, so ped faces camera
                autoRotateAngle = 0f;
                SelectedPed.Rotation = Quaternion.Identity;
                SelectedPed.UpdateEntity();
            }
        }

        private void LoadCustomAnimationsFromFolder()
        {
            try
            {
                string exeDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string animationsFolder = Path.Combine(exeDirectory, "animations");

                if (!Directory.Exists(animationsFolder))
                    return;

                string[] files = Directory.GetFiles(animationsFolder, "*.ycd", SearchOption.TopDirectoryOnly);

                foreach (string filePath in files)
                {
                    string fileName = Path.GetFileName(filePath);

                    if (CustomAnimations.ContainsKey(fileName))
                        continue;

                    try
                    {
                        byte[] data = File.ReadAllBytes(filePath);

                        RpfResourceFileEntry resentry = RpfFile.CreateResourceFileEntry(ref data, 46);
                        byte[] decompressedData = ResourceBuilder.Decompress(data);

                        YcdFile ycd = new YcdFile();
                        ycd.Load(decompressedData, resentry);

                        if (ycd.ClipDictionary != null && ycd.ClipMapEntries != null && ycd.ClipMapEntries.Length > 0)
                        {
                            ycd.Loaded = true;
                            CustomAnimations[fileName] = ycd;
                            CustomAnimationPaths.Add(filePath);

                            CustomAnimComboBox.Items.Add(fileName);
                        }
                        else
                        {
                            Debug.WriteLine($"Skipping invalid custom animation: {fileName}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Error loading custom animation {fileName}: {ex.Message}");
                    }
                }

                CustomAnimComboBox.Refresh();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadCustomAnimationsFromFolder() failed: {ex.Message}");
            }
        }


        private string CopyAnimationToFolder(string sourceFilePath)
        {
            try
            {
                string exeDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string animationsFolder = Path.Combine(exeDirectory, "animations");

                if (!Directory.Exists(animationsFolder))
                {
                    Directory.CreateDirectory(animationsFolder);
                }

                string fileName = Path.GetFileName(sourceFilePath);
                string destinationPath = Path.Combine(animationsFolder, fileName);

                File.Copy(sourceFilePath, destinationPath, true);

                return destinationPath;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error copying animation file:\n{ex.Message}",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return sourceFilePath;
            }
        }

        private void UpdateCameraInputsText()
        {
            if (CameraPositionTextBox.Focused || CameraRotationTextBox.Focused || CameraDistanceTextBox.Focused)
                return;

            CameraPositionTextBox.Text = Vector3ToText(camEntity.Position);
            CameraRotationTextBox.Text = Vector3ToText(RadiansToDegrees(camera.CurrentRotation));
            CameraDistanceTextBox.Text = $"{camera.CurrentDistance.ToString("F4", CultureInfo.InvariantCulture)}";
        }

        private void UpdateCameraInputs()
        {
            if (_inputsUpdatePending) return;

            if (CameraPositionTextBox.InvokeRequired)
            {
                _inputsUpdatePending = true;

                BeginInvoke((Action)(() =>
                {
                    try
                    {
                        UpdateCameraInputsText();
                    }
                    finally
                    {
                        _inputsUpdatePending = false;
                    }
                }));
            }
            else
            {
                UpdateCameraInputsText();
            }
        }

        private string Vector3ToText(Vector3 v)
        {
            return $"{v.X.ToString("F4", CultureInfo.InvariantCulture)}, {v.Y.ToString("F4", CultureInfo.InvariantCulture)}, {v.Z.ToString("F4", CultureInfo.InvariantCulture)}";
        }

        private bool TryParseVector3FromText(string text, out Vector3 result)
        {
            result = Vector3.Zero;

            if (string.IsNullOrWhiteSpace(text))
                return false;

            var parts = text.Split(',');

            if (parts.Length != 3)
                return false;

            float x, y, z;

            if (!float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return false;
            if (!float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return false;
            if (!float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z)) return false;

            result = new Vector3(x, y, z);
            return true;
        }

        private static Vector3 DegreesToRadians(Vector3 degrees)
        {
            float radiansX = 3.14f * degrees.X / 180f;
            float radiansY = 3.14f * degrees.Y / 180f;
            float radiansZ = 3.14f * degrees.Z / 180f;

            return new Vector3(radiansX, radiansY, radiansZ);
        }

        private static Vector3 RadiansToDegrees(Vector3 radians)
        {
            float degreesX = radians.X * 180f / 3.14f;
            float degreesY = radians.Y * 180f / 3.14f;
            float degreesZ = radians.Z * 180f / 3.14f;

            return new Vector3(degreesX, degreesY, degreesZ);
        }

        private void CameraPositionTextBox_TextChanged(object sender, EventArgs e)
        {
            if (TryParseVector3FromText(CameraPositionTextBox.Text, out Vector3 position))
            {
                camEntity.Position = position;
                if (CameraPositionTextBox.Focused)
                {
                    ClearActivePreset();
                }
            }
        }

        private void CameraRotationTextBox_TextChanged(object sender, EventArgs e)
        {
            if (TryParseVector3FromText(CameraRotationTextBox.Text, out Vector3 rotationDeg))
            {
                var rotationRad = DegreesToRadians(rotationDeg);
                camera.CurrentRotation = rotationRad;
                camera.TargetRotation = rotationRad;
                if (CameraRotationTextBox.Focused)
                {
                    ClearActivePreset();
                }
            }
        }

        private void CameraDistanceTextBox_TextChanged(object sender, EventArgs e)
        {
            if (float.TryParse(CameraDistanceTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float distance))
            {
                camera.CurrentDistance = distance;
                camera.TargetDistance = distance;
                if (CameraDistanceTextBox.Focused)
                {
                    ClearActivePreset();
                }
            }
        }

        private void FillDataGridView()
        {
            CameraPresetsDataGridView.Rows.Clear();

            var presets = CameraPresetCollection.Deserialize(Settings.Default.CameraPresets);
            foreach (var mapValue in presets.Values)
            {
                DataGridViewRow NewPresetRow = new DataGridViewRow();

                NewPresetRow.CreateCells(CameraPresetsDataGridView);
                NewPresetRow.Cells[0].Value = mapValue.Name;
                NewPresetRow.Cells[1].Value = "✕";

                // Highlight active preset with green
                if (mapValue.Name == _activePresetName)
                {
                    NewPresetRow.DefaultCellStyle.BackColor = System.Drawing.Color.LightGreen;
                    NewPresetRow.DefaultCellStyle.ForeColor = System.Drawing.Color.Black;
                    NewPresetRow.DefaultCellStyle.SelectionBackColor = System.Drawing.Color.LightGreen;
                    NewPresetRow.DefaultCellStyle.SelectionForeColor = System.Drawing.Color.Black;
                }
                else
                {
                    NewPresetRow.DefaultCellStyle.SelectionBackColor = CameraPresetsDataGridView.DefaultCellStyle.BackColor;
                    NewPresetRow.DefaultCellStyle.SelectionForeColor = CameraPresetsDataGridView.DefaultCellStyle.ForeColor;
                }

                CameraPresetsDataGridView.Rows.Add(NewPresetRow);
            }
        }

        private void btn_addCameraPreset_Click(object sender, EventArgs e)
        {
            if (CameraSavePresetTextBox.Text.Length == 0)
                return;

            var presetName = CameraSavePresetTextBox.Text;

            var presets = CameraPresetCollection.Deserialize(Settings.Default.CameraPresets);
            var position = CameraPositionTextBox.Text;
            var rotation = CameraRotationTextBox.Text;
            var distance = CameraDistanceTextBox.Text;
            presets.Add(new CameraPreset(presetName, position, rotation, distance));
            Settings.Default.CameraPresets = presets.Serialize();
            Settings.Default.Save();

            CameraSavePresetTextBox.Text = "";
            SetActivePreset(presetName);
        }

        private void CameraPresetsDataGridView_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;

            var presets = CameraPresetCollection.Deserialize(Settings.Default.CameraPresets);
            if (e.RowIndex >= presets.Values.Count) return;

            // Delete preset (X column)
            if (e.ColumnIndex == CameraPresetsDataGridView.Columns["DataGridViewDelete"].Index)
            {
                var preset = presets.GetByIndex(e.RowIndex);
                var presetName = preset.Name;

                presets.RemoveByName(presetName);
                Settings.Default.CameraPresets = presets.Serialize();
                Settings.Default.Save();

                if (_activePresetName == presetName)
                {
                    ClearActivePreset();
                }

                FillDataGridView();
            }
        }

        private void CameraPresetsDataGridView_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            if (e.ColumnIndex != CameraPresetsDataGridView.Columns["DataGridViewName"].Index)
                return;

            var presets = CameraPresetCollection.Deserialize(Settings.Default.CameraPresets);
            if (e.RowIndex >= presets.Values.Count) return;

            var preset = presets.GetByIndex(e.RowIndex);

            ApplyCameraPreset(preset);
            SetActivePreset(preset.Name);
        }

        private void RestartCamera_Click(object sender, EventArgs e)
        {
            SetDefaultCameraPosition();
            ClearActivePreset();
        }

        private void SetActivePreset(string presetName)
        {
            _activePresetName = presetName;
            Settings.Default.LastUsedCameraPreset = presetName;
            Settings.Default.Save();
            FillDataGridView();
        }

        private void ClearActivePreset()
        {
            if (_activePresetName != null)
            {
                _activePresetName = null;
                FillDataGridView();
            }
        }

        private void LoadLastUsedPreset()
        {
            var lastUsedPresetName = Settings.Default.LastUsedCameraPreset;
            if (string.IsNullOrEmpty(lastUsedPresetName))
                return;

            var presets = CameraPresetCollection.Deserialize(Settings.Default.CameraPresets);
            var preset = presets.GetByName(lastUsedPresetName);

            if (preset != null)
            {
                _activePresetName = preset.Name;
                ApplyCameraPreset(preset);
                FillDataGridView();
            }
        }

        private void ApplyCameraPreset(CameraPreset preset)
        {
            if (TryParseVector3FromText(preset.Position, out Vector3 position))
            {
                camEntity.Position = position;
            }

            if (TryParseVector3FromText(preset.Rotation, out Vector3 rotationDeg))
            {
                var rotationRad = DegreesToRadians(rotationDeg);
                camera.CurrentRotation = rotationRad;
                camera.TargetRotation = rotationRad;
            }

            if (float.TryParse(preset.Distance, NumberStyles.Float, CultureInfo.InvariantCulture, out float distance))
            {
                camera.CurrentDistance = distance;
                camera.TargetDistance = distance;
            }

            CameraPositionTextBox.Text = preset.Position;
            CameraRotationTextBox.Text = preset.Rotation;
            CameraDistanceTextBox.Text = preset.Distance;
        }

        private void AddCustomAnimButton_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "YCD Files (*.ycd)|*.ycd|All Files (*.*)|*.*";
                ofd.Title = "Select Animation File";
                ofd.Multiselect = true;

                if (ofd.ShowDialog() != DialogResult.OK)
                    return;

                foreach (string filePath in ofd.FileNames)
                {
                    string fileName = Path.GetFileName(filePath);

                    if (CustomAnimations.ContainsKey(fileName))
                    {
                        UpdateStatus($"Animation already loaded: {fileName}");
                        continue;
                    }

                    try
                    {
                        string copiedPath = CopyAnimationToFolder(filePath);

                        byte[] data = File.ReadAllBytes(copiedPath);
                        RpfResourceFileEntry resentry = RpfFile.CreateResourceFileEntry(ref data, 46);
                        byte[] decompressedData = ResourceBuilder.Decompress(data);

                        YcdFile ycd = new YcdFile();
                        ycd.Load(decompressedData, resentry);

                        if (ycd.ClipDictionary != null && ycd.ClipMapEntries != null && ycd.ClipMapEntries.Length > 0)
                        {
                            ycd.Loaded = true;
                            CustomAnimationPaths.Add(copiedPath);
                            CustomAnimations[fileName] = ycd;

                            CustomAnimComboBox.Items.Add(fileName);
                            CustomAnimComboBox.Refresh();

                            UpdateStatus($"Loaded custom animation: {fileName}  ({ycd.ClipMapEntries.Length} clips)");
                        }
                        else
                        {
                            MessageBox.Show($"Invalid animation file: {fileName}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error loading file {fileName}:\n{ex.Message}",
                            "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }


        private void CustomAnimComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (CustomAnimComboBox.SelectedIndex < 0)
                return;

            string selectedFileName = CustomAnimComboBox.SelectedItem.ToString();

            if (!CustomAnimations.TryGetValue(selectedFileName, out YcdFile ycd))
                return;

            SelectedPed.Ycd = ycd;

            ClipComboBox.Items.Clear();
            ClipComboBox.Items.Add("");

            if (ycd?.ClipMapEntries != null)
            {
                List<string> items = new List<string>();

                foreach (var cme in ycd.ClipMapEntries)
                {
                    if (cme.Clip != null)
                        items.Add(cme.Clip.ShortName);
                }

                items.Sort();
                foreach (var item in items)
                    ClipComboBox.Items.Add(item);
            }

            _suppressClipDictEvent = true;
            try
            {
                ClipDictComboBox.Text = "";
            }
            finally
            {
                _suppressClipDictEvent = false;
            }

            if (ClipComboBox.Items.Count > 1)
            {
                ClipComboBox.SelectedIndex = 1;
                SelectClip(ClipComboBox.Items[1].ToString());
            }
        }

    }
}
