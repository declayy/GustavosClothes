using System.Collections.Generic;
using System.Linq;

namespace GustavosClothes.App.Services.Navigation;

/// <summary>Single Source of Truth für Top-Kategorien + SubTabs. Ersetzt Duplikate in MainWindow._cats, Dashboard Tiles, Archive Meta.</summary>
public sealed record SubTab(string Route, string Label, string Icon);
public sealed record TopCategory(string Key, string Title, SubTab[] Tabs);

public static class CategoryRegistry
{
    public static readonly TopCategory[] All =
    {
        new("kleidung", "KLEIDUNG", new[] { new SubTab("clothing_workbench", "Werkstatt", "IcClothing") }),
        new("tattoo", "TATTOO", new[] { new SubTab("tattoo", "Tattoo-Studio", "IcPen") }),
        // Single-tab categories → the top sub-tab bar is hidden (like KLEIDUNG). Build is reached from
        // inside the studio's editor; returning from the editor uses its own "← Studio" button.
        new("fahrzeuge", "FAHRZEUGE", new[] { new SubTab("cat_vehicles", "Fahrzeug-Studio", "IcCar") }),
        new("flugzeuge", "FLUGZEUGE", new[] { new SubTab("cat_air", "Flugzeug-Studio", "IcPlane") }),
        new("archiv", "ARCHIV", new[] { new SubTab("archive", "Archiv", "IcArchive") }),
        new("waffen", "WAFFENSKINS", new[] { new SubTab("cat_weapons", "Waffen-Studio", "IcWeapon") }),
        new("boote", "BOOTE", new[] { new SubTab("cat_boats", "Boot-Studio", "IcBoat") }),
        new("mlo", "MLOS", new[] { new SubTab("cat_mlo", "MLO-Studio", "IcMlo"), new SubTab("mlo_retex", "Retexture-Editor", "IcBrush") }),
        new("settings", "EINSTELLUNGEN", new[] { new SubTab("settings", "Einstellungen", "IcGear") }),
    };

    public static TopCategory? Find(string key) => All.FirstOrDefault(c => c.Key == key);
    public static TopCategory? FindByRoute(string route) => All.FirstOrDefault(c => c.Tabs.Any(t => t.Route == route));
    public static IReadOnlyList<SubTab> TabsFor(string key) => Find(key)?.Tabs ?? System.Array.Empty<SubTab>();
}
