using System.Numerics;
using GustavosClothes.Engine.Tattoos;

public static class TattooUvMaskTests
{
    public static void Run(ref int failures)
    {
        Check("UV-Maske rastert nur die echte Dreiecksfläche", () =>
        {
            var triangles = new[]
            {
                new TattooUvTriangle(
                    new Vector2(0.20f, 0.20f),
                    new Vector2(0.60f, 0.20f),
                    new Vector2(0.20f, 0.60f),
                    TattooBodyZone.Torso)
            };

            var mask = TattooUvMaskBuilder.Build(10, 10, triangles, TattooBodyZone.Torso);

            Assert(mask[3 * 10 + 3] != 0, "triangle interior is not selected");
            Assert(mask[8 * 10 + 8] == 0, "pixels outside triangle were selected");
            Assert(mask[3 * 10 + 8] == 0, "pixels outside triangle edge were selected");
        }, ref failures);

        Check("UV-Maske ignoriert andere Körperzonen", () =>
        {
            var triangles = new[]
            {
                new TattooUvTriangle(new Vector2(0.05f, 0.05f), new Vector2(0.35f, 0.05f), new Vector2(0.05f, 0.35f), TattooBodyZone.Torso),
                new TattooUvTriangle(new Vector2(0.65f, 0.65f), new Vector2(0.95f, 0.65f), new Vector2(0.65f, 0.95f), TattooBodyZone.LeftLeg),
            };

            var mask = TattooUvMaskBuilder.Build(20, 20, triangles, TattooBodyZone.Torso);

            Assert(mask[3 * 20 + 3] != 0, "selected zone missing");
            Assert(mask[17 * 20 + 17] == 0, "foreign zone leaked into selection");
        }, ref failures);

        Check("Gemeinsame Arm-UV bleibt bei linker und rechter Auswahl verknüpft", () =>
        {
            const string group = "UPPR_SHARED_ARM_UV";
            var triangles = new[]
            {
                new TattooUvTriangle(new Vector2(0.05f, 0.10f), new Vector2(0.30f, 0.10f), new Vector2(0.05f, 0.35f), TattooBodyZone.LeftArm, group),
                new TattooUvTriangle(new Vector2(0.70f, 0.10f), new Vector2(0.95f, 0.10f), new Vector2(0.70f, 0.35f), TattooBodyZone.RightArm, group),
                new TattooUvTriangle(new Vector2(0.40f, 0.40f), new Vector2(0.60f, 0.40f), new Vector2(0.40f, 0.60f), TattooBodyZone.Torso),
            };

            var right = TattooUvMaskBuilder.Build(20, 20, triangles, TattooBodyZone.RightArm, group);
            var left = TattooUvMaskBuilder.Build(20, 20, triangles, TattooBodyZone.LeftArm, group);

            Assert(right[3 * 20 + 3] != 0 && right[3 * 20 + 15] != 0, "right-arm selection did not include both linked UV islands");
            Assert(left[3 * 20 + 3] != 0 && left[3 * 20 + 15] != 0, "left-arm selection did not include both linked UV islands");
            Assert(right[9 * 20 + 9] == 0 && left[9 * 20 + 9] == 0, "torso leaked into linked arm selection");
        }, ref failures);

        Check("UV-Seam wird an den Texturrand verteilt statt als Vollstreifen gerastert", () =>
        {
            var triangles = new[]
            {
                new TattooUvTriangle(
                    new Vector2(0.98f, 0.40f),
                    new Vector2(0.02f, 0.40f),
                    new Vector2(0.98f, 0.60f),
                    TattooBodyZone.Head)
            };

            var mask = TattooUvMaskBuilder.Build(40, 20, triangles, TattooBodyZone.Head);

            Assert(mask[10 * 40 + 0] != 0 || mask[10 * 40 + 39] != 0, "seam triangle did not reach a texture edge");
            Assert(mask[10 * 40 + 20] == 0, "seam triangle filled the middle of the texture");
        }, ref failures);

        Check("Leere oder ungültige Dreiecksdaten sperren nicht versehentlich die ganze Textur", () =>
        {
            var empty = TattooUvMaskBuilder.Build(8, 8, Array.Empty<TattooUvTriangle>(), TattooBodyZone.Torso);
            Assert(empty.All(v => v == 0), "empty input produced an unrestricted mask");

            var invalid = new[]
            {
                new TattooUvTriangle(new Vector2(float.NaN, 0), new Vector2(0, 0), new Vector2(1, 1), TattooBodyZone.Torso)
            };
            var invalidMask = TattooUvMaskBuilder.Build(8, 8, invalid, TattooBodyZone.Torso);
            Assert(invalidMask.All(v => v == 0), "invalid triangle produced a selection");
        }, ref failures);

        Check("UPPR-UV trennt obere Arme von der unteren Brustfläche", () =>
        {
            var triangles = new[]
            {
                new TattooUvTriangle(new Vector2(0.10f, 0.08f), new Vector2(0.40f, 0.08f), new Vector2(0.10f, 0.42f), TattooBodyZone.LeftArm, "UPPR_SHARED_ARM_UV"),
                new TattooUvTriangle(new Vector2(0.60f, 0.08f), new Vector2(0.90f, 0.08f), new Vector2(0.60f, 0.42f), TattooBodyZone.RightArm, "UPPR_SHARED_ARM_UV"),
                new TattooUvTriangle(new Vector2(0.25f, 0.58f), new Vector2(0.75f, 0.58f), new Vector2(0.25f, 0.92f), TattooBodyZone.Torso),
            };

            var arms = TattooUvMaskBuilder.Build(40, 40, triangles, TattooBodyZone.LeftArm,
                "UPPR_SHARED_ARM_UV", uvRegion: TattooUvZoneRules.For(3, TattooBodyZone.LeftArm));
            var torso = TattooUvMaskBuilder.Build(40, 40, triangles, TattooBodyZone.Torso,
                uvRegion: TattooUvZoneRules.For(3, TattooBodyZone.Torso));

            Assert(arms[8 * 40 + 8] != 0 && arms[32 * 40 + 32] == 0, "arm mask still includes the lower chest band");
            Assert(torso[30 * 40 + 14] != 0 && torso[8 * 40 + 8] == 0, "torso mask still includes the upper arm band");
        }, ref failures);

        Check("LOWR-Zonen zeigen nur die Bein-Haut, nicht die Hose", () =>
        {
            // Legs are position-classified in the importer: bare skin is tagged as a leg zone (with the
            // shared leg group), the shorts/hip are tagged elsewhere (Head here) and excluded. The mask
            // is then pure zone/group selection (uvRegion is null for legs), which drops the pants exactly.
            const string group = "LOWR_SHARED_LEG_UV";
            var triangles = new[]
            {
                new TattooUvTriangle(new Vector2(0.10f, 0.30f), new Vector2(0.45f, 0.30f), new Vector2(0.10f, 0.70f), TattooBodyZone.LeftLeg, group), // skin
                new TattooUvTriangle(new Vector2(0.55f, 0.30f), new Vector2(0.90f, 0.30f), new Vector2(0.55f, 0.70f), TattooBodyZone.Head),             // pants → excluded
            };

            var legs = TattooUvMaskBuilder.Build(40, 40, triangles, TattooBodyZone.LeftLeg,
                group, uvRegion: TattooUvZoneRules.For(4, TattooBodyZone.LeftLeg));

            Assert(legs[18 * 40 + 8] != 0, "leg skin is missing");
            Assert(legs[18 * 40 + 28] == 0, "pants leaked into the leg selection");
        }, ref failures);

        Check("Tattoo-Overlay exportiert nur transparente Artwork-Pixel", () =>
        {
            var bgra = new byte[]
            {
                10, 20, 30, 255,
                40, 50, 60, 255,
            };
            var result = TattooArtworkComposer.ClipToMask(bgra, 2, 1, new byte[] { 255, 0 });
            Assert(result[3] == 255, "selected artwork lost its alpha");
            Assert(result[7] == 0, "unselected artwork remained in the transparent export");
        }, ref failures);

        Check("UV-Referenz zeigt nur die aktive Körperzone", () =>
        {
            var bgra = new byte[]
            {
                10, 20, 30, 255,
                40, 50, 60, 255,
            };
            var result = TattooReferenceComposer.ApplyMask(bgra, 2, 1, new byte[] { 255, 0 });
            Assert(result[3] == 255, "active UV reference pixel disappeared");
            Assert(result[4] == 0 && result[5] == 0 && result[6] == 0 && result[7] == 0,
                "foreign UV reference pixel is still visible");
        }, ref failures);
    }

    private static void Check(string name, Action body, ref int failures)
    {
        try
        {
            body();
            Console.WriteLine($"  OK    {name}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL  {name}: {ex.Message}");
            failures++;
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
