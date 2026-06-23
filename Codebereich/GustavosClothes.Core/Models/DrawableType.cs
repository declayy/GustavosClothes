namespace GustavosClothes.Core.Models;

public enum DrawableType
{
    // Components
    Head = 0,
    Mask = 1,
    Hair = 2,
    Torso = 3,
    Leg = 4,
    Bag = 5,
    Shoes = 6,
    Accessory = 7,
    Undershirt = 8,
    BodyArmor = 9,
    Decal = 10,
    Top = 11,

    // Props
    PropHead = 100,
    PropEyes = 101,
    PropEar = 102,
    PropMouth = 103,
    PropLeftHand = 104,
    PropRightHand = 105,
    PropLeftWrist = 106,
    PropRightWrist = 107,
    PropHip = 108,
    PropLeftFoot = 109,
    PropRightFoot = 110,
}

public static class DrawableTypeExtensions
{
    public static bool IsComponent(this DrawableType type) => (int)type < 100;
    public static bool IsProp(this DrawableType type) => (int)type >= 100;

    /// <summary>Human-friendly German label for the UI (e.g. Torso → "Arme", Top → "Oberteil").</summary>
    public static string Label(this DrawableType type) => type switch
    {
        DrawableType.Head           => "Kopf",
        DrawableType.Mask           => "Maske",
        DrawableType.Hair           => "Haar",
        DrawableType.Torso          => "Arme",
        DrawableType.Leg            => "Hose",
        DrawableType.Bag            => "Tasche / Rucksack",
        DrawableType.Shoes          => "Schuhe",
        DrawableType.Accessory      => "Kette",
        DrawableType.Undershirt     => "Unterhemd",
        DrawableType.BodyArmor      => "Weste",
        DrawableType.Decal          => "Aufnäher / Decal",
        DrawableType.Top            => "Oberteil",
        DrawableType.PropHead       => "Helm / Hut",
        DrawableType.PropEyes       => "Brille",
        DrawableType.PropEar        => "Ohrringe",
        DrawableType.PropMouth      => "Mund",
        DrawableType.PropLeftHand   => "Hand links",
        DrawableType.PropRightHand  => "Hand rechts",
        DrawableType.PropLeftWrist  => "Armband links",
        DrawableType.PropRightWrist => "Uhr / Armband rechts",
        DrawableType.PropHip        => "Hüfte",
        DrawableType.PropLeftFoot   => "Fuß links",
        DrawableType.PropRightFoot  => "Fuß rechts",
        _ => type.ToString()
    };

    public static int GetTypeId(this DrawableType type)
        => IsProp(type) ? (int)type - 100 : (int)type;

    public static string GetPrefix(this DrawableType type, ClothSex sex)
    {
        string sexChar = sex == ClothSex.Male ? "mp_m" : "mp_f";
        return IsComponent(type)
            ? $"{sexChar}_freemode_01_{GetComponentSuffix(type)}"
            : $"{sexChar}_freemode_01_p_{GetPropSuffix(type)}";
    }

    /// <summary>The GTA component/prop token used in file names + archive sub-folders
    /// (e.g. Top → "jbib", PropHead → "p_head"). Matches GtaDrawableLoader's suffix list.</summary>
    public static string GtaToken(this DrawableType type)
        => IsComponent(type) ? GetComponentSuffix(type) : $"p_{GetPropSuffix(type)}";

    /// <summary>The GTA component token (jbib, uppr, accs, …) — the SINGLE source of truth shared by
    /// archive naming (<see cref="GtaToken"/>), the build file naming and the ShopPedApparel meta, so
    /// the mapping can't drift across copies. Components only (props use <see cref="GetPropSuffix"/>).</summary>
    public static string GetComponentSuffix(this DrawableType type) => type switch
    {
        DrawableType.Head => "head",
        DrawableType.Mask => "berd",
        DrawableType.Hair => "hair",
        DrawableType.Torso => "uppr",
        DrawableType.Leg => "lowr",
        DrawableType.Bag => "hand",
        DrawableType.Shoes => "feet",
        DrawableType.Accessory => "teef",
        DrawableType.Undershirt => "accs",
        DrawableType.BodyArmor => "task",
        DrawableType.Decal => "decl",
        DrawableType.Top => "jbib",
        _ => "uppr"
    };

    /// <summary>The GTA prop anchor token (head, eyes, lwrist, …) without the "p_" prefix.</summary>
    public static string GetPropSuffix(this DrawableType type) => type switch
    {
        DrawableType.PropHead => "head",
        DrawableType.PropEyes => "eyes",
        DrawableType.PropEar => "ears",
        DrawableType.PropMouth => "mouth",
        DrawableType.PropLeftHand => "lhand",
        DrawableType.PropRightHand => "rhand",
        DrawableType.PropLeftWrist => "lwrist",
        DrawableType.PropRightWrist => "rwrist",
        DrawableType.PropHip => "hip",
        DrawableType.PropLeftFoot => "lfoot",
        DrawableType.PropRightFoot => "rfoot",
        _ => "head"
    };
}
