using GustavosClothes.Engine.Tattoos;

public static class TattooPlacementTests
{
    public static void Run(ref int failures)
    {
        Check("Arme teilen eine gemeinsame UV-Platzierung", () =>
        {
            var left = TattooPlacementEngine.Resolve(TattooBodyZone.LeftArm);
            var right = TattooPlacementEngine.Resolve(TattooBodyZone.RightArm);

            Assert(left.SharedUvGroup == right.SharedUvGroup, "shared UV group differs");
            Assert(left.MirrorMode == TattooMirrorMode.SharedArms, "arms are not marked as shared");
            Assert(left.Placement == right.Placement, "arm placement differs");
        }, ref failures);

        Check("Armseiten bleiben als getrennte GTA-Zonen exportierbar", () =>
        {
            var left = TattooPlacementEngine.Resolve(TattooBodyZone.LeftArm);
            var right = TattooPlacementEngine.Resolve(TattooBodyZone.RightArm);

            Assert(left.GtaZone == "ZONE_LEFT_ARM", "left GTA zone wrong");
            Assert(right.GtaZone == "ZONE_RIGHT_ARM", "right GTA zone wrong");
            Assert(left.Facing != right.Facing, "left/right facing must remain distinct");
        }, ref failures);

        Check("Platzierung bewahrt gültige GTA-UV-Werte und begrenzt nur ungültige Werte", () =>
        {
            var source = new TattooPlacement(1.25, -0.15, 0.28, 0.35, 17);
            var normalized = TattooPlacementEngine.Normalize(source);

            Assert(Math.Abs(normalized.U - 1.25) < 0.0001, "valid U was clamped");
            Assert(Math.Abs(normalized.V + 0.15) < 0.0001, "valid V was clamped");
            Assert(normalized.ScaleX > 0 && normalized.ScaleY > 0, "scale became invalid");
            Assert(normalized.RotationDegrees is >= -180 and <= 180, "rotation not normalized");
        }, ref failures);

        Check("Shared-Arm-Vorschau erzeugt den gespiegelten Gegenpunkt", () =>
        {
            var profile = TattooPlacementEngine.Resolve(TattooBodyZone.RightArm);
            var preview = TattooPlacementEngine.GetPreviewPlacements(profile.Placement, profile.MirrorMode);

            Assert(preview.Count == 2, "shared arms need two preview placements");
            Assert(Math.Abs(preview[0].U + preview[1].U - 1) < 0.0001, "mirror U is not symmetric");
            Assert(Math.Abs(preview[0].V - preview[1].V) < 0.0001, "mirror V changed");
            Assert(Math.Abs(preview[0].RotationDegrees + preview[1].RotationDegrees) < 0.0001, "mirror rotation is not inverted");
        }, ref failures);

        Check("Live-Vorschau legt ein transparentes Tattoo auf die Ped-Basis", () =>
        {
            var baseRgba = Solid(16, 16, 20, 30, 40, 255);
            var artwork = Solid(2, 2, 220, 40, 60, 255);
            var result = TattooPreviewComposer.CompositeRgba(baseRgba, 16, 16, artwork, 2, 2,
                new TattooPlacement(0.5, 0.5, 0.25, 0.25, 0), TattooMirrorMode.None);

            Assert(result[(8 * 16 + 8) * 4] == 220, "artwork did not reach the placement center");
            Assert(result[0] == 20 && result[1] == 30 && result[2] == 40, "transparent outside pixels changed the base");
        }, ref failures);

        Check("Shared-Arm-Vorschau spiegelt Artwork auf beide UV-Inseln", () =>
        {
            var baseRgba = Solid(20, 10, 20, 30, 40, 255);
            var artwork = Solid(1, 1, 220, 40, 60, 255);
            var result = TattooPreviewComposer.CompositeRgba(baseRgba, 20, 10, artwork, 1, 1,
                new TattooPlacement(0.25, 0.5, 0.10, 0.20, 12), TattooMirrorMode.SharedArms);

            Assert(ContainsColor(result, 20, 10, 220, 40, 60), "mirrored arm artwork missing");
            Assert(CountColor(result, 20, 10, 220, 40, 60) >= 2, "only one arm island received the artwork");
        }, ref failures);

        Check("Gespiegelte Arm-Insel spiegelt auch die Artwork-Richtung", () =>
        {
            var baseRgba = Solid(20, 10, 20, 30, 40, 255);
            var artwork = new byte[] { 240, 20, 20, 255, 20, 20, 240, 255 };
            var result = TattooPreviewComposer.CompositeRgba(baseRgba, 20, 10, artwork, 2, 1,
                new TattooPlacement(0.25, 0.5, 0.20, 0.20, 0), TattooMirrorMode.SharedArms);

            Assert(IsColor(result, 20, 3, 5, 240, 20, 20), $"original island direction is wrong: {Describe(result, 20, 3, 5)}");
            Assert(IsColor(result, 20, 13, 5, 20, 20, 240), $"mirrored island was not flipped: {Describe(result, 20, 13, 5)}");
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

    private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        var result = new byte[width * height * 4];
        for (int i = 0; i < result.Length; i += 4)
        {
            result[i] = r; result[i + 1] = g; result[i + 2] = b; result[i + 3] = a;
        }
        return result;
    }

    private static bool ContainsColor(byte[] pixels, int width, int height, byte r, byte g, byte b)
        => CountColor(pixels, width, height, r, g, b) > 0;

    private static int CountColor(byte[] pixels, int width, int height, byte r, byte g, byte b)
    {
        int count = 0;
        for (int i = 0; i < width * height * 4; i += 4)
            if (pixels[i] == r && pixels[i + 1] == g && pixels[i + 2] == b) count++;
        return count;
    }

    private static bool IsColor(byte[] pixels, int width, int x, int y, byte r, byte g, byte b)
    {
        int i = (y * width + x) * 4;
        return pixels[i] == r && pixels[i + 1] == g && pixels[i + 2] == b;
    }

    private static string Describe(byte[] pixels, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return $"({pixels[i]},{pixels[i + 1]},{pixels[i + 2]},{pixels[i + 3]})";
    }
}
