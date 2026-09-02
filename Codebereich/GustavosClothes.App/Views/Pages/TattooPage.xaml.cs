using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodeWalker.GameFiles;
using GustavosClothes.App.Helpers;
using GustavosClothes.Engine.Tattoos;
using GustavosAssetEditor.Studios.ProEditor;
using GustavosAssetEditor.Studios.TextureEditor;
using GustavosAssetEditor.Studios.ResourceKit;
using ImageMagick;
using RadioButton = System.Windows.Controls.RadioButton;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Tattoo Studio — the 3D ped stays visible on the left while the tattoo is designed in the pro
/// editor on the right. Pick a body zone, draw on its real UV footprint, and (with "Live am Ped")
/// see it on the model after every stroke. The 3D form is the ONE shared renderer, pinned over
/// <c>PreviewHost</c> via <see cref="RenderOverlay"/>; drawing is applied live through the
/// renderer's per-drawable live texture path.
/// </summary>
public partial class TattooPage : Page, IRefreshablePage
{
    private DispatcherTimer? _syncTimer;
    private CancellationTokenSource? _previewCts;
    private string _zone = "torso";
    private string? _liveDir;
    private int _baseWidth;
    private int _baseHeight;
    private TattooUvMeshData? _uvMesh;
    private int _activeComponent = -1;
    // Per-COMPONENT: the decoded skin diffuse + extracted UV mesh, read once per ped component.
    private readonly Dictionary<int, ComponentData> _componentCache = new();
    // Per-ZONE: each body zone owns its OWN paint document, so a torso tattoo never shows in the arm
    // view and left/right legs stay independent. All zones of a component share that component's
    // diffuse+mesh (from _componentCache). Keyed by the zone tag ("torso", "arm_l", "leg_r", …).
    private readonly Dictionary<string, TattooComponentWorkspace> _workspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _editedZones = new(StringComparer.OrdinalIgnoreCase);
    // Per-zone decal placement (uvPos/scale/rotation) — GTA tattoos are decals positioned on the zone.
    private readonly Dictionary<string, TattooPlacement> _placements = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressPlacement;

    private sealed record ComponentData(
        TattooUvMeshData Mesh,
        int Width,
        int Height,
        BitmapSource Diffuse,
        byte[] Rgba);

    private sealed record TattooComponentWorkspace(
        int Component,
        RasterDocument Document,
        TattooUvMeshData Mesh,
        int Width,
        int Height);

    public TattooPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnShown() { if (!Editor.HasContent) NewSkinDoc(); }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Editor.HasContent) NewSkinDoc();
        Editor.EditCommitted -= Editor_EditCommitted;
        Editor.EditCommitted += Editor_EditCommitted;

        RenderOverlay.Claim(this);          // this page drives the shared 3D window
        StartSyncLoop();
        _previewCts?.Cancel();
        _previewCts = new CancellationTokenSource();
        await InitializePedPreviewAsync(_previewCts.Token);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _previewCts?.Cancel();
        _previewCts = null;
        _syncTimer?.Stop();
        try
        {
            var form = PreviewPage.GcSharedForm;
            if (form is { IsDisposed: false })
                form.BeginInvoke(new Action(() => { try { form.SetTattooArmSeparation(false); form.ClearLiveTexturePath(); form.Hide(); } catch { } }));
        }
        catch { }
        RenderOverlay.Release(this);
    }

    /// <summary>
    /// Wait for BOTH the GTA cache and the DirectX form to be ready before loading the ped. Creating
    /// the WinForms window is not enough: LoadPed called before formopen/Renderer readiness silently
    /// leaves SelectedPed empty. This condition-based startup also handles entering Tattoo while the
    /// background GTA scan is still running.
    /// </summary>
    private async Task InitializePedPreviewAsync(CancellationToken token)
    {
        PlaceholderPanel.Visibility = Visibility.Visible;
        PlaceholderText.Text = "GTA-V-Dateien und 3D-Ped werden vorbereitet …";
        PreviewHost.Visibility = Visibility.Visible;

        try
        {
            await GameCacheService.InitializeAsync();
            token.ThrowIfCancellationRequested();
            if (!GameCacheService.IsReady)
            {
                PlaceholderText.Text = "GTA-V-Dateien konnten nicht geladen werden. Prüfe den GTA-V-Pfad in den Einstellungen.";
                return;
            }

            var form = PreviewPage.EnsureSharedForm();
            if (form == null)
            {
                PlaceholderText.Text = "3D-Renderer konnte nicht gestartet werden.";
                return;
            }

            // The renderer initializes on its own WinForms thread. Poll real readiness, not elapsed
            // time; slow machines and warm caches therefore follow the same deterministic path.
            for (int i = 0; i < 150; i++)
            {
                token.ThrowIfCancellationRequested();
                if (form.IsDisposed) return;
                if (form.Renderer != null && form.formopen && !form.isLoading) break;
                await Task.Delay(100, token);
            }
            if (form.Renderer == null || !form.formopen || form.isLoading)
            {
                PlaceholderText.Text = "Der 3D-Renderer wurde nicht rechtzeitig bereit. Bitte erneut öffnen.";
                return;
            }

            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            form.BeginInvoke(new Action(() =>
            {
                try
                {
                    form.GcClearModel();
                    form.PedModel = "mp_m_freemode_01";
                    lock (form.Renderer.RenderSyncRoot)
                    {
                        form.LoadPed("mp_m_freemode_01");
                        form.SetComponentPublic(2, 15);   // default hair
                    }
                    loaded.TrySetResult(form.GcPedLoaded);
                }
                catch (Exception ex) { loaded.TrySetException(ex); }
            }));

            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15), token))
            {
                PlaceholderText.Text = "Der Freemode-Ped konnte nicht geladen werden.";
                return;
            }

            // Component drawables can finish one content-thread cycle after GcPedLoaded turns true.
            for (int i = 0; i < 50 && PedDrawables(form).Count == 0; i++)
                await Task.Delay(100, token);

            if (PedDrawables(form).Count == 0)
            {
                PlaceholderText.Text = "Ped geladen, aber Körper-Komponenten fehlen.";
                return;
            }

            PlaceholderPanel.Visibility = Visibility.Collapsed;
            if (!LoadZone())
                StatusText.Text = "3D-Ped bereit — Körperzone wählen und Tattoo entwerfen.";
            // Split the UPPR arm UVs so the two arms preview independently, then apply the doubled base
            // skin so the ped renders correctly under the new mapping (+ tattoos if Live is on).
            var sepDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try { form.BeginInvoke(new Action(() => { try { form.SetTattooArmSeparation(true); } catch { } finally { sepDone.TrySetResult(true); } })); }
            catch { sepDone.TrySetResult(false); }
            try { await sepDone.Task.WaitAsync(TimeSpan.FromSeconds(3), token); } catch { }
            EnsureComponentCached(4);   // preload legs so the LOWR double-wide texture applies immediately
            Sync_Tick(null, EventArgs.Empty);
            FocusCameraOnZone();   // initial framing on the torso
            ApplyToPed(false);     // doubled base skin (+ tattoos if Live is on)
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            PlaceholderText.Text = "3D-Ped konnte nicht gestartet werden: " + ex.Message;
        }
    }

    // ── 3D overlay plumbing ─────────────────────────────────────────────────────
    private void StartSyncLoop()
    {
        _syncTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _syncTimer.Tick -= Sync_Tick;
        _syncTimer.Tick += Sync_Tick;
        _syncTimer.Start();
    }
    private void Sync_Tick(object? sender, EventArgs e)
    {
        if (!RenderOverlay.OwnedBy(this)) return;
        RenderOverlay.Sync(PreviewPage.GcSharedForm, PreviewHost, Window.GetWindow(this));
    }
    private void RenderRegion_Changed(object sender, SizeChangedEventArgs e) => Sync_Tick(null, EventArgs.Empty);

    // ── canvas / skin tone / zones ──────────────────────────────────────────────
    private void NewSkinDoc()
    {
        _workspaces.Clear();
        _componentCache.Clear();
        _editedZones.Clear();
        _activeComponent = -1;
        _uvMesh = null;
        Editor.SelectionLocked = false;
        Editor.IsEnabled = false;
        Editor.NewArtworkDocument(512);
    }

    private bool _zoneBusy;
    private void Zone_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string z) return;
        // A zone switch is a synchronous UI-thread operation; guard against overlapping RadioButton
        // events (rapid clicks / Checked+Unchecked churn) piling a second switch onto an in-flight one.
        if (_zoneBusy) return;   // ignore overlapping RadioButton churn
        _zoneBusy = true;
        try
        {
            _zone = z;
            if (!IsLoaded)
            {
                StatusText.Text = $"Körperzone {rb.Content} gewählt — wird beim Ped-Laden vorbereitet.";
                return;
            }
            if (!LoadZone())
                StatusText.Text = $"Körperzone {rb.Content}: Textur/Mesh wird geprüft …";
            LoadPlacementUi();                 // show this zone's decal placement
            if (PlacementExpander != null) PlacementExpander.Visibility = Visibility.Visible;
            if (LiveCheck?.IsChecked == true) ApplyToPed(false);
            FocusCameraOnZone();   // frame the 3D preview on the selected body part
        }
        catch (Exception ex)
        {
            // A throw from an event handler would escape to the dispatcher and freeze the studio.
            StatusText.Text = "Zonenwechsel fehlgeschlagen: " + ex.Message;
        }
        finally { _zoneBusy = false; }
    }

    // Decode + cache a ped component's diffuse and UV mesh (idempotent). Returns null if unavailable.
    private ComponentData? EnsureComponentCached(int component)
    {
        if (_componentCache.TryGetValue(component, out var cached)) return cached;
        var form = PreviewPage.GcSharedForm;
        if (form is not { IsDisposed: false }) return null;
        try
        {
            var ped = form.GetType().GetField("SelectedPed", _rf)?.GetValue(form);
            var textures = ped?.GetType().GetProperty("Textures")?.GetValue(ped) as Array;
            var texture = textures != null && component < textures.Length
                ? textures.GetValue(component) as Texture : null;
            int w = 0, h = 0;
            var rgba = texture == null ? null : NativeTexture.DecodeToRgba(texture, out w, out h);
            if (rgba == null) return null;
            var mesh = TattooUvMeshExtractor.Extract(ped, component);
            if (mesh.Triangles.Count == 0) return null;
            var cd = new ComponentData(mesh, w, h, BitmapFromRgba(rgba, w, h), rgba);
            _componentCache[component] = cd;
            return cd;
        }
        catch { return null; }
    }

    /// <summary>
    /// Loads the selected zone into the editor. The ped component's diffuse + UV mesh are cached once
    /// per component; each ZONE then gets its OWN paint document (created fresh the first time) with the
    /// component skin as a masked reference — so a torso tattoo never shows in the arm view and the two
    /// legs stay independent.
    /// </summary>
    private bool LoadZone()
    {
        var form = PreviewPage.GcSharedForm;
        if (form is not { IsDisposed: false }) return false;
        int component = ZoneComponent();

        var cd = EnsureComponentCached(component);
        if (cd == null) { StatusText.Text = "Für diese Zone ist keine Ped-Textur/UV geladen."; return false; }

        _activeComponent = component;
        _uvMesh = cd.Mesh;
        _baseWidth = cd.Width;
        _baseHeight = cd.Height;

        if (_workspaces.TryGetValue(_zone, out var ws))
        {
            Editor.AttachDocument(ws.Document);
        }
        else
        {
            Editor.LoadReferenceImage(cd.Diffuse);   // fresh document, component skin as reference
            var doc = Editor.Document;
            if (doc == null) return false;
            _workspaces[_zone] = new TattooComponentWorkspace(component, doc, cd.Mesh, cd.Width, cd.Height);
        }
        return ApplyZoneMask();
    }

    private bool ApplyZoneMask()
    {
        if (_uvMesh == null || _activeComponent < 0 || _baseWidth <= 0 || _baseHeight <= 0) return false;
        if (!_componentCache.TryGetValue(_activeComponent, out var cd)) return false;
        // Torso/arms/head = mesh UV band; legs = colour-detected bare skin (see BuildZoneMask).
        var mask = BuildZoneMask(_activeComponent, ZoneModel(_zone), cd);
        if (!mask.Any(v => v != 0))
        {
            if (_workspaces.TryGetValue(_zone, out var invalid)) invalid.Document.ClearReferenceMask();
            Editor.SelectionLocked = false;
            Editor.ClearSelection();
            Editor.IsEnabled = false;
            StatusText.Text = $"Für {_zone} wurden keine UV-Flächen gefunden.";
            return false;
        }
        // Pad the mask a few pixels past the UV-island boundary so a painted fill bleeds across the
        // centre/mirror seam instead of leaving a hairline of bare skin (bilinear filtering samples
        // across that seam on the ped otherwise).
        mask = DilateMask(mask, _baseWidth, _baseHeight, 3);

        if (_workspaces.TryGetValue(_zone, out var workspace))
            workspace.Document.SetReferenceMask(mask);   // show only this zone's skin under the artwork

        Editor.IsEnabled = true;
        Editor.SetSelectionMask(mask, _baseWidth, _baseHeight);
        Editor.SelectionLocked = true;
        StatusText.Text = $"Ped-UV gesperrt: {_zone} · {UvBandDescription(_activeComponent, ZoneModel(_zone))} · Haut bleibt Referenz.";
        return true;
    }

    private static string UvBandDescription(int component, TattooBodyZone zone) =>
        component == 3 && zone == TattooBodyZone.Torso ? "unteres UV-Band (Brust/Rumpf)" :
        component == 3 && zone is (TattooBodyZone.LeftArm or TattooBodyZone.RightArm) ? "oberes UV-Band (Arme)" :
        component == 4 && zone is (TattooBodyZone.LeftLeg or TattooBodyZone.RightLeg) ? "Bein-Haut (ohne Hose)" :
        "echte Mesh-Fläche";

    // Grows the non-zero footprint by <paramref name="radius"/> pixels (4-neighbour), so the editable
    // region and its painted fill cover UV-island seams. Grown pixels get full coverage (255).
    private static byte[] DilateMask(byte[] mask, int width, int height, int radius)
    {
        if (radius <= 0 || width <= 0 || height <= 0) return mask;
        var src = mask;
        for (int r = 0; r < radius; r++)
        {
            var dst = (byte[])src.Clone();
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int idx = y * width + x;
                if (src[idx] != 0) continue;
                bool near =
                    (x > 0 && src[idx - 1] != 0) ||
                    (x < width - 1 && src[idx + 1] != 0) ||
                    (y > 0 && src[idx - width] != 0) ||
                    (y < height - 1 && src[idx + width] != 0);
                if (near) dst[idx] = 255;
            }
            src = dst;
        }
        return src;
    }

    /// <summary>
    /// Builds the editable mask for a zone. Torso/arms/head use the mesh UV bands. LEGS are special:
    /// the shorts drawable interleaves bare skin and pants in the same UV, so no band separates them —
    /// the bare skin is detected by COLOUR (warm/peachy) instead, which is literally "wo Haut ist".
    /// </summary>
    private byte[] BuildZoneMask(int component, TattooBodyZone zone, ComponentData cd)
    {
        // Legs (LOWR): colour-detected bare skin (skin & pants interleave in the UV).
        if (component == 4)
            return BuildSkinColorMask(cd.Rgba, cd.Width, cd.Height);
        // Arms (UPPR upper band): the mesh footprint ends in a diagonal before the atlas edge, so the
        // arm skin looks "cut off". Detect the skin by colour (reaches the real edge) but keep it inside
        // the upper UV band so it stays separate from the torso (lower band).
        if (component == 3 && zone is TattooBodyZone.LeftArm or TattooBodyZone.RightArm)
        {
            var arm = BuildSkinColorMask(cd.Rgba, cd.Width, cd.Height);
            ApplyUvBand(arm, cd.Width, cd.Height, new TattooUvRegion(0f, 0f, 1f, 0.5f));
            return arm;
        }
        // Torso/head: mesh UV band (unchanged — the torso the user already signed off on).
        return TattooUvMaskBuilder.Build(cd.Width, cd.Height, cd.Mesh.Triangles,
            zone, LinkedGroupFor(zone), flipV: false, samplesPerAxis: 2,
            uvRegion: TattooUvZoneRules.For(component, zone));
    }

    // Zeroes every mask pixel whose normalized UV falls outside the band.
    private static void ApplyUvBand(byte[] mask, int width, int height, TattooUvRegion region)
    {
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            for (int x = 0; x < width; x++)
                if (!region.Contains((x + 0.5f) / width, v)) mask[y * width + x] = 0;
        }
    }

    // A pixel counts as skin when it is warm and red-dominant (r ≥ g ≥ b with a clear red-blue spread).
    // Grey pants/shoes (r≈g≈b) and dark seams fail the test, so only the bare leg skin is selected.
    private static byte[] BuildSkinColorMask(byte[] rgba, int width, int height)
    {
        var mask = new byte[checked(width * height)];
        for (int i = 0, p = 0; i < mask.Length; i++, p += 4)
        {
            int r = rgba[p], g = rgba[p + 1], b = rgba[p + 2], a = rgba[p + 3];
            if (a < 16 || r < 90) continue;
            int rb = r - b, rg = r - g;
            if (r >= g && g >= b && rb >= 12 && rb <= 170 && rg <= 95)
                mask[i] = 255;
        }
        return mask;
    }

    // ── live preview on the ped ─────────────────────────────────────────────────
    private void Live_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        // Always re-apply: with arm-separation active the ped needs the doubled skin regardless of the
        // toggle (its split UVs would look distorted otherwise); Live only controls whether tattoos show.
        ApplyToPed(false);
    }
    private void Editor_EditCommitted(object? sender, EventArgs e)
    {
        if (_uvMesh != null && Editor.HasEdits)
            _editedZones.Add(_zone);
        if (LiveCheck?.IsChecked == true) ApplyToPed(false);
    }

    private static object? SelectedPed(CodeWalker.CustomPedsForm form)
        => form.GetType().GetField("SelectedPed", _rf)?.GetValue(form);

    private static TattooBodyZone ZoneModel(string zone) => zone switch
    {
        "arm_l" => TattooBodyZone.LeftArm,
        "arm_r" => TattooBodyZone.RightArm,
        "leg_l" => TattooBodyZone.LeftLeg,
        "leg_r" => TattooBodyZone.RightLeg,
        "head" => TattooBodyZone.Head,
        _ => TattooBodyZone.Torso,
    };

    // Left/right limbs share the same skin UV, so selecting one shows the shared footprint of both.
    // (Harmless for torso/arms, which are band-selected and ignore the group.)
    private static string? LinkedGroupFor(TattooBodyZone zone) => zone switch
    {
        TattooBodyZone.LeftArm or TattooBodyZone.RightArm => "UPPR_SHARED_ARM_UV",
        TattooBodyZone.LeftLeg or TattooBodyZone.RightLeg => "LOWR_SHARED_LEG_UV",
        _ => null,
    };

    // ── decal placement (uvPos / scale / rotation), per zone ─────────────────────
    private TattooPlacement CurrentPlacement() =>
        _placements.TryGetValue(_zone, out var p) ? p : new TattooPlacement(0.5, 0.5, 1.0, 1.0, 0);

    private void Placement_Changed(object sender, System.Windows.RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPlacement || !IsLoaded || UvXSlider == null) return;
        _placements[_zone] = new TattooPlacement(
            UvXSlider.Value, UvYSlider.Value, ScaleSlider.Value, ScaleSlider.Value, RotSlider.Value);
        // Live re-project the decal with the new placement (no-op until the decal preview lands).
        if (LiveCheck?.IsChecked == true) ApplyToPed(false);
    }

    // Sync the placement sliders to the selected zone's stored values (without firing the handler).
    private void LoadPlacementUi()
    {
        if (UvXSlider == null) return;
        _suppressPlacement = true;
        var p = CurrentPlacement();
        UvXSlider.Value = p.U;
        UvYSlider.Value = p.V;
        ScaleSlider.Value = p.ScaleX;
        RotSlider.Value = p.RotationDegrees;
        _suppressPlacement = false;
    }

    // ── camera framing per zone ──────────────────────────────────────────────────
    private float _camBaseDist;
    private bool _camBaseSet;

    /// <summary>
    /// Aims the 3D camera at the selected body part and zooms in, so the preview focuses on just that
    /// part. <c>camera.FollowEntity</c> is a camera pivot that starts at the ped's origin, so moving it
    /// is safe — it never moves the ped. The zoom distance is scaled from the ped's OWN default framing
    /// (read once), so there is no absolute-unit guessing. All via reflection on the prebuilt DLL.
    /// </summary>
    private void FocusCameraOnZone()
    {
        var form = PreviewPage.GcSharedForm;
        if (form is not { IsDisposed: false }) return;
        form.BeginInvoke(new Action(() =>
        {
            try
            {
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var cam = form.GetType().GetField("camera", F)?.GetValue(form);
                if (cam == null) return;
                var camT = cam.GetType();
                var follow = camT.GetField("FollowEntity", F)?.GetValue(cam);
                if (follow == null) return;

                float curDist = Convert.ToSingle(camT.GetField("CurrentDistance", F)?.GetValue(cam) ?? 0f);
                if (!_camBaseSet && curDist > 0.05f) { _camBaseDist = curDist; _camBaseSet = true; }
                if (!_camBaseSet) return;   // no baseline framing captured yet

                // Body-part centre (ped model space: X lateral, Y front/back, Z up; ped at origin) and a
                // zoom factor relative to the full-ped distance. Tunable if the framing looks off.
                // Full-ped framing distance is ~2.1, so a small factor is needed to isolate a part.
                var (cx, cy, cz, factor) = _zone switch
                {
                    "arm_r" => (-0.38f, 0f, 0.05f, 0.30f),
                    "arm_l" => (0.38f, 0f, 0.05f, 0.30f),
                    "leg_r" => (-0.10f, 0f, -0.60f, 0.34f),
                    "leg_l" => (0.10f, 0f, -0.60f, 0.34f),
                    "head" => (0f, 0f, 0.52f, 0.17f),
                    _ => (0f, 0f, 0.15f, 0.36f),   // torso
                };

                // Zoom FIRST (robust, always applies) …
                float d = _camBaseDist * factor;
                camT.GetField("TargetDistance", F)?.SetValue(cam, d);
                camT.GetField("CurrentDistance", F)?.SetValue(cam, d);

                // … then pan the orbit centre to the body part. Vector3 is a struct, so mutate the boxed
                // copy's X/Y/Z fields and write it back (avoids a fragile constructor lookup).
                var posFi = follow.GetType().GetField("Position", F);
                if (posFi != null && posFi.GetValue(follow) is { } pv)
                {
                    var vt = pv.GetType();
                    vt.GetField("X", F)?.SetValue(pv, cx);
                    vt.GetField("Y", F)?.SetValue(pv, cy);
                    vt.GetField("Z", F)?.SetValue(pv, cz);
                    posFi.SetValue(follow, pv);
                }
                camT.GetField("UpdateProj", F)?.SetValue(cam, true);
            }
            catch { }
        }));
    }

    private static BitmapSource BitmapFromRgba(byte[] rgba, int width, int height)
    {
        var bgra = new byte[checked(rgba.Length)];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i];
            bgra[i + 3] = rgba[i + 3];
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, bgra, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private TattooPlacementProfile CurrentProfile() => TattooPlacementEngine.Resolve(ZoneModel(_zone));

    private void LoadArtwork_Click(object sender, RoutedEventArgs e)
    {
        if (_uvMesh == null || !Editor.SelectionLocked)
        {
            StatusText.Text = "Das Ped und seine UV-Zone müssen zuerst vollständig geladen sein.";
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Tattoo-Artwork|*.png;*.webp;*.jpg;*.jpeg;*.bmp|Alle Bilddateien|*.png;*.webp;*.jpg;*.jpeg;*.bmp",
            Title = "Transparentes Tattoo-Artwork laden"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = File.OpenRead(dlg.FileName))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            bitmap.Freeze();
            if (!Editor.ImportArtworkImage(bitmap))
            {
                StatusText.Text = "Artwork konnte nicht in die gewählte UV-Zone eingesetzt werden.";
                return;
            }
            StatusText.Text = $"Artwork als UV-ausgerichtete Ebene geladen: {Path.GetFileName(dlg.FileName)} · {_zone}.";
            if (LiveCheck?.IsChecked == true) ApplyToPed(false);
        }
        catch (Exception ex) { StatusText.Text = "Artwork konnte nicht geladen werden: " + ex.Message; }
    }

    // GTA ped component index for the selected body zone. The bare skin of the torso/arms/chest/back
    // is drawn by the UPPR component (3); the legs by LOWR (4); the neck by HEAD (0).
    private static int ComponentFor(string zone) => TattooPlacementEngine.Resolve(ZoneModel(zone)).PreviewComponent;
    private int ZoneComponent() => ComponentFor(_zone);

    private string DecorationZone() => CurrentProfile().GtaZone;
    private string DecorationFacing() => CurrentProfile().Facing;

    // Read the loaded name of the ped's drawable for a component (the renderer keys the live texture
    // on this name). SelectedPed is private on the form, so reflect it — read-only, no DLL fork.
    private static readonly System.Reflection.BindingFlags _rf =
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    private static readonly string[] ZoneOrder = { "torso", "arm_r", "arm_l", "leg_r", "leg_l", "head" };
    // All loaded ped drawable names (the renderer keys live textures on Drawable.Name). Returns the
    // (componentIndex, name) pairs that actually have geometry — the skin body may be under any of them.
    private static List<(int comp, string name)> PedDrawables(CodeWalker.CustomPedsForm form)
    {
        var result = new List<(int, string)>();
        try
        {
            var ped = SelectedPed(form);
            if (ped == null) return result;
            var draws = ped.GetType().GetProperty("Drawables")?.GetValue(ped) as Array;
            var names = ped.GetType().GetProperty("DrawableNames")?.GetValue(ped) as string[];
            int n = draws?.Length ?? (names?.Length ?? 0);
            for (int i = 0; i < n; i++)
            {
                string? nm = null;
                var d = draws?.GetValue(i);
                if (d?.GetType().GetProperty("Name")?.GetValue(d) is string dn && !string.IsNullOrEmpty(dn)) nm = dn;
                else if (names != null && i < names.Length && !string.IsNullOrEmpty(names[i])) nm = names[i];
                if (!string.IsNullOrEmpty(nm)) result.Add((i, nm!));
            }
        }
        catch { }
        return result;
    }

    /// <summary>Projects transparent artwork onto the selected ped component for a truthful live preview.</summary>
    private void ApplyToPed(bool announce)
    {
        var form = PreviewPage.GcSharedForm;
        if (form is not { IsDisposed: false }) { if (announce) StatusText.Text = "3D-Ped noch nicht bereit."; return; }

        var comps = PedDrawables(form);
        int zc = ZoneComponent();
        var name = comps.FirstOrDefault(c => c.comp == zc).name
                   ?? (string.IsNullOrEmpty(ClothingWorkbenchState.CurrentDrawable?.FilePath)
                        ? null : Path.GetFileNameWithoutExtension(ClothingWorkbenchState.CurrentDrawable!.FilePath));
        if (string.IsNullOrEmpty(name))
        {
            if (announce)
                StatusText.Text = comps.Count == 0
                    ? "Kein Ped geladen."
                    : "Geladene Teile: " + string.Join(", ", comps.Select(c => $"{c.comp}:{c.name}"));
            return;
        }
        if (!_componentCache.ContainsKey(zc))
        {
            if (announce) StatusText.Text = "Ped-Textur für diese Zone ist noch nicht geladen.";
            return;
        }
        try
        {
            _liveDir ??= Path.Combine(Path.GetTempPath(), "gc_tattoo_live_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_liveDir);

            // Write the active component's texture (keyed by its drawable name).
            WriteComponentDds(zc, name!);

            // While separation is active BOTH split components (uppr=arms + lowr=legs) must keep their
            // double-wide textures applied regardless of the active zone — otherwise the other limb pair
            // loses its split. Refresh whichever isn't the active component.
            if (form.GcArmSeparationActive)
            {
                foreach (int c in new[] { 3, 4 })
                {
                    if (c == zc || !_componentCache.ContainsKey(c)) continue;
                    var cn = comps.FirstOrDefault(x => x.comp == c).name;
                    if (!string.IsNullOrEmpty(cn)) WriteComponentDds(c, cn!);
                }
            }

            var dir = _liveDir;
            // null targetName → every <drawableName>.dds in the folder is applied to its drawable, so the
            // uppr (doubled) and lowr (leg) live textures coexist.
            form.BeginInvoke(new Action(() =>
            {
                try { form.ClearLiveTexturePath(); form.SetLiveTexturePath(dir, null); } catch { }
            }));
            if (announce) StatusText.Text = $"Tattoo live aktualisiert · {_zone}.";
        }
        catch (Exception ex) { if (announce) StatusText.Text = "Anwenden fehlgeschlagen: " + ex.Message; }
    }

    private void WriteComponentDds(int component, string drawableName)
    {
        using var flat = BuildComponentLiveImage(component);
        flat.Format = MagickFormat.Dds;
        flat.Settings.SetDefine(MagickFormat.Dds, "compression", "dxt5");
        flat.Write(Path.Combine(_liveDir!, drawableName + ".dds"));
    }

    /// <summary>
    /// The live component texture = the real skin diffuse with the torso tattoo (component 3) plus the
    /// CURRENTLY SELECTED limb's tattoo composited on top. The two arms (and the two legs) share the same
    /// UV texels, so compositing both would overlap them; showing only the active limb — together with
    /// the per-zone camera framing — lets each arm/leg be designed and previewed independently.
    /// </summary>
    private MagickImage BuildComponentLiveImage(int component)
    {
        // With arm separation active, the UPPR is a DOUBLE-WIDE texture whose left half feeds the torso
        // + right arm and whose right half feeds the (UV-shifted) left arm — so the two arms are truly
        // independent on the ped (see CustomPedsForm.SetTattooArmSeparation).
        // Only the ARMS are UV-split (double-wide). The LEGS are intentionally NOT split (their mesh is
        // left intact to avoid a seam/tear — see CustomPedsForm.SetTattooArmSeparation), so component 4
        // falls through to the normal path: the leg tattoo composites onto the plain skin and previews on
        // both legs; the built resource still isolates it per-leg via the GTA ZONE.
        if (PreviewPage.GcSharedForm?.GcArmSeparationActive == true && component == 3)
            return BuildUpprDoubledImage();

        var cd = _componentCache[component];
        var baseImg = new MagickImage(cd.Rgba,
            new PixelReadSettings((uint)cd.Width, (uint)cd.Height, StorageType.Char, PixelMapping.RGBA));
        if (LiveCheck?.IsChecked == true)
        {
            foreach (var zoneKey in ZonesToShowLive(component))
            {
                if (!_workspaces.TryGetValue(zoneKey, out var ws) || ws.Component != component) continue;
                var art = BuildZoneArtwork(ws, zoneKey);
                if (art == null) continue;
                using (art) baseImg.Composite(art, CompositeOperator.Over);
            }
        }
        return baseImg;
    }

    // Double-wide (2W×H) UPPR texture: left half = skin + torso + RIGHT-arm tattoo; right half = skin
    // copy + LEFT-arm tattoo. The mesh's arm UVs were split so each arm samples its own half.
    private MagickImage BuildUpprDoubledImage()
    {
        var cd = _componentCache[3];
        int w = cd.Width, h = cd.Height;
        var doubled = new MagickImage(MagickColors.Transparent, (uint)(w * 2), (uint)h);
        using (var skin = new MagickImage(cd.Rgba,
            new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA)))
        {
            doubled.Composite(skin, 0, 0, CompositeOperator.Over);   // left half
            doubled.Composite(skin, w, 0, CompositeOperator.Over);   // right half (skin copy)
        }
        // Focus mode: only the CURRENTLY selected zone's tattoo shows on the model (torso/arm_r → left
        // half, arm_l → right half). Each zone's paint is kept in its own doc, so switching just changes
        // what's displayed — the other zones' work is preserved and still exported.
        if (LiveCheck?.IsChecked == true && ComponentFor(_zone) == 3)
            CompositeZoneAt(doubled, _zone, _zone == "arm_l" ? w : 0, 0);
        return doubled;
    }

    // Double-HEIGHT (W×2H) LOWR texture: top half = leg skin + RIGHT-leg tattoo; bottom half = skin copy +
    // LEFT-leg tattoo. Unlike the arms (split horizontally on U), the legs are split on the V axis so the
    // atlas boundary runs crossways to the leg's natural cylinder seam (see GcCutComponentBySide) — the
    // top-half zone (leg_r) sits at y=0, the bottom-half zone (leg_l, +X leg) at y=h.
    private MagickImage BuildLowrDoubledImage()
    {
        var cd = _componentCache[4];
        int w = cd.Width, h = cd.Height;
        var doubled = new MagickImage(MagickColors.Transparent, (uint)w, (uint)(h * 2));
        using (var skin = new MagickImage(cd.Rgba,
            new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA)))
        {
            doubled.Composite(skin, 0, 0, CompositeOperator.Over);   // top half
            doubled.Composite(skin, 0, h, CompositeOperator.Over);   // bottom half (skin copy)
        }
        // Focus mode: only the currently selected leg's tattoo shows on the model.
        if (LiveCheck?.IsChecked == true && ComponentFor(_zone) == 4)
            CompositeZoneAt(doubled, _zone, 0, _zone == "leg_l" ? h : 0);
        return doubled;
    }

    private void CompositeZoneAt(MagickImage target, string zone, int xOffset, int yOffset)
    {
        if (!_workspaces.TryGetValue(zone, out var ws)) return;
        var art = BuildZoneArtwork(ws, zone);
        if (art == null) return;
        using (art) target.Composite(art, xOffset, yOffset, CompositeOperator.Over);
    }

    // The torso is always shown on the UPPR component; plus the active zone if it belongs to this
    // component (deduped when the active zone IS the torso). This keeps mirror-shared limbs separate.
    private IEnumerable<string> ZonesToShowLive(int component)
    {
        if (component == 3) yield return "torso";
        if (ZoneComponent() == component && !string.Equals(_zone, "torso", StringComparison.OrdinalIgnoreCase))
            yield return _zone;
    }

    private MagickImage? BuildZoneArtwork(TattooComponentWorkspace workspace, string zone)
    {
        var bodyZone = ZoneModel(zone);
        var mask = _componentCache.TryGetValue(workspace.Component, out var cd)
            ? BuildZoneMask(workspace.Component, bodyZone, cd)
            : TattooUvMaskBuilder.Build(workspace.Width, workspace.Height, workspace.Mesh.Triangles,
                bodyZone, LinkedGroupFor(bodyZone), flipV: false, samplesPerAxis: 2,
                uvRegion: TattooUvZoneRules.For(workspace.Component, bodyZone));
        var artwork = workspace.Document.FlattenEditableBgra();
        var clipped = TattooArtworkComposer.ClipToMask(artwork, workspace.Width, workspace.Height, mask);
        if (!clipped.Where((_, i) => i % 4 == 3).Any(alpha => alpha != 0)) return null;

        var rgba = new byte[clipped.Length];
        for (int i = 0; i < clipped.Length; i += 4)
        {
            rgba[i] = clipped[i + 2];
            rgba[i + 1] = clipped[i + 1];
            rgba[i + 2] = clipped[i];
            rgba[i + 3] = clipped[i + 3];
        }
        return new MagickImage(rgba,
            new PixelReadSettings((uint)workspace.Width, (uint)workspace.Height,
                StorageType.Char, PixelMapping.RGBA));
    }

    private bool HasExportableWork => _editedZones.Count > 0 || Editor.HasEdits;

    // ── export ──────────────────────────────────────────────────────────────────
    private void BuildResource_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.HasEdits && _uvMesh != null) _editedZones.Add(_zone);
        if (!HasExportableWork) { StatusText.Text = "Zuerst in mindestens einer Körperzone malen oder Artwork laden."; return; }
        using var folder = new System.Windows.Forms.FolderBrowserDialog
        { Description = "Zielordner für die fertige FiveM-Resource", UseDescriptionForTitle = true };
        if (folder.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var images = new List<MagickImage>();
        try
        {
            string collection = CollectionBox.Text.Trim();
            string overlay = OverlayBox.Text.Trim();
            var gender = GenderCombo.SelectedIndex switch { 1 => TattooGender.Male, 2 => TattooGender.Female, _ => TattooGender.DontCare };
            var inputs = new List<TattooResourceInput>();
            var edited = ZoneOrder.Where(z => _editedZones.Contains(z)).ToArray();
            foreach (var zone in edited)
            {
                if (!_workspaces.TryGetValue(zone, out var workspace)) continue;
                var artworkImage = BuildZoneArtwork(workspace, zone);
                if (artworkImage == null) continue;
                artworkImage.BackgroundColor = MagickColors.Transparent;
                images.Add(artworkImage);
                var profile = TattooPlacementEngine.Resolve(ZoneModel(zone));
                string zoneOverlay = edited.Length > 1 ? $"{overlay}_{zone}" : overlay;
                var placement = TattooPlacementEngine.Normalize(
                    _placements.TryGetValue(zone, out var pl) ? pl : new TattooPlacement(0.5, 0.5, 1.0, 1.0, 0));
                inputs.Add(new TattooResourceInput(
                    new TattooResourceOptions(collection, collection, zoneOverlay, profile.GtaZone, gender,
                        placement.U, placement.V, placement.ScaleX, placement.ScaleY, placement.RotationDegrees, profile.Facing),
                    artworkImage));
            }

            if (inputs.Count == 0)
            {
                StatusText.Text = "Die bearbeiteten Zonen enthalten kein exportierbares Artwork.";
                return;
            }

            var result = TattooResourceBuilder.BuildMany(folder.SelectedPath, inputs);
            StatusText.Text = $"Resource gebaut: {result.Items.Count} Zonen · {Path.GetFileName(result.ResourcePath)} · alle bearbeiteten UV-Bereiche enthalten.";
            ToastService.Success("FiveM-Tattoo-Resource fertig.");
        }
        catch (Exception ex) { StatusText.Text = "Resource-Build fehlgeschlagen: " + ex.Message; }
        finally
        {
            foreach (var image in images) image.Dispose();
        }
    }

    private void ExportYtd_Click(object sender, RoutedEventArgs e)
    {
        if (!HasExportableWork)
        {
            StatusText.Text = "Zuerst im gewählten Ped-Bereich malen oder ein Artwork als Ebene laden.";
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "GTA Textur-Dictionary (*.ytd)|*.ytd",
            FileName = $"{OverlayBox.Text.Trim()}.ytd",
            Title = "Tattoo-Overlay aus der echten Ped-UV exportieren"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            if (!_workspaces.TryGetValue(_zone, out var workspace) ||
                BuildZoneArtwork(workspace, _zone) is not { } flat)
            {
                StatusText.Text = "In dieser Zone ist kein exportierbares Artwork vorhanden.";
                return;
            }
            using (flat)
            {
            bool ok = TextureEditorBuildBridge.ExportImageToYtd(flat, dlg.FileName, Path.GetFileNameWithoutExtension(dlg.FileName));
            StatusText.Text = ok
                ? $".ytd gespeichert: {Path.GetFileName(dlg.FileName)} · transparentes UV-Overlay"
                : "Export fehlgeschlagen.";
            if (ok) ToastService.Success(".ytd exportiert.");
            }
        }
        catch (Exception ex) { StatusText.Text = "Export fehlgeschlagen: " + ex.Message; }
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (!HasExportableWork)
        {
            StatusText.Text = "Zuerst im gewählten Ped-Bereich malen oder ein Artwork als Ebene laden.";
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG (*.png)|*.png",
            FileName = $"tattoo_{_zone}.png",
            Title = "Transparentes Tattoo-Overlay aus der echten Ped-UV speichern"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            if (!_workspaces.TryGetValue(_zone, out var workspace) ||
                BuildZoneArtwork(workspace, _zone) is not { } flat)
            {
                StatusText.Text = "In dieser Zone ist kein exportierbares Artwork vorhanden.";
                return;
            }
            using (flat) flat.Write(dlg.FileName);
            StatusText.Text = "Transparentes UV-Tattoo-PNG gespeichert.";
        }
        catch (Exception ex) { StatusText.Text = "Export fehlgeschlagen: " + ex.Message; }
    }
}
