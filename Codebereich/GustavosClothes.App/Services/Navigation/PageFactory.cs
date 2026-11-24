using System.Windows.Controls;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Views.Pages;

namespace GustavosClothes.App.Services.Navigation;

/// <summary>
/// Zentrale Fabrik für alle App-Seiten (Adresse → neue Seiteninstanz). Vorher war die Erzeugung ein
/// ~50-zeiliger Switch im Navigations-Listener; durch die Fabrik ist sie austauschbar/testbar und
/// der Navigations-Code bleibt schlank. Seiten werden von <c>MainWindow</c> gecacht.
/// </summary>
public static class PageFactory
{
    public static Page? Create(string tag) => tag switch
    {
        "categories" => new CategoryHubPage(),
        "archive"          => new ArchivePage("files"),   // single archive page; category via in-page dropdown
        "archive_clothing" => new ArchivePage("clothing"),
        "archive_vehicle"  => new ArchivePage("vehicle"),
        "archive_aircraft" => new ArchivePage("aircraft"),
        "archive_boat"     => new ArchivePage("boat"),
        "archive_weapon"   => new ArchivePage("weapon"),
        "archive_mlo"      => new ArchivePage("mlo"),
        "archive_files"    => new ArchivePage("files"),
        "archive_tattoos"  => new ArchivePage("tattoos"),
        // Studio-first flow (new UI): the category lands on the 3D + image-archive studio;
        // the texture editor is reached from a card's context menu / button (its edit_* route).
        "cat_vehicles" => new AssetStudioPage(AssetCategory.Vehicle, "edit_vehicles", "IcCar",
            "FAHRZEUG-STUDIO", "Fahrzeug wählen · in 3D ansehen · Rechtsklick: bearbeiten", "FAHRZEUGE"),
        "cat_air" => new AssetStudioPage(AssetCategory.Aircraft, "edit_air", "IcPlane",
            "FLUGZEUG-STUDIO", "Flugzeug wählen · in 3D ansehen · Rechtsklick: bearbeiten", "FLUGZEUGE"),
        "cat_boats" => new AssetStudioPage(AssetCategory.Boat, "edit_boats", "IcBoat",
            "BOOT-STUDIO", "Boot wählen · in 3D ansehen · Rechtsklick: bearbeiten", "BOOTE"),
        "cat_weapons" => new AssetStudioPage(AssetCategory.Weapon, "edit_weapons", "IcWeapon",
            "WAFFEN-STUDIO", "Waffe wählen · in 3D ansehen · Rechtsklick: bearbeiten", "WAFFEN"),

        "edit_vehicles" => new SkinEditorPage(AssetCategory.Vehicle,
            GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcCar",
            "FAHRZEUG-LIVERY-EDITOR", "Fahrzeug aus GTA · Textur laden · malen · Livery-Resource",
            "1 · FAHRZEUG (GTA-ARCHIV)", "gae_vehiclelivery"),
        "edit_air" => new SkinEditorPage(AssetCategory.Aircraft,
            GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcPlane",
            "FLUGZEUG-LIVERY-EDITOR", "Flugzeug aus GTA · Textur laden · malen · Livery-Resource",
            "1 · FLUGZEUG (GTA-ARCHIV)", "gae_aircraftlivery"),
        "edit_boats" => new SkinEditorPage(AssetCategory.Boat,
            GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcBoat",
            "BOOT-CAMO-EDITOR", "Boot aus GTA · Textur laden · malen · Camo-Resource",
            "1 · BOOT (GTA-ARCHIV)", "gae_boatcamo"),
        "edit_weapons" => new SkinEditorPage(AssetCategory.Weapon,
            GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Weapon, "IcWeapon",
            "WAFFENSKIN-EDITOR", "Waffe aus GTA · Textur laden · malen · Skin-Resource",
            "1 · WAFFE (GTA-ARCHIV)", "gae_weaponskin"),
        "cat_mlo" => new MloStudioPage(),
        "mlo_retex" => new SkinEditorPage(AssetCategory.Mlo,
            GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Generic, "IcMlo",
            "MLO / PROP-RETEXTURE", "Objekt aus GTA · Textur laden · malen · Retexture-Resource",
            "1 · OBJEKT (GTA-ARCHIV)", "gae_mlo_retex"),
        "dashboard" => new DashboardPage(),
        "clothing_workbench" => new ClothingWorkbenchPage(),
        "drawables" => new DrawablesPage(),
        "preview"   => new PreviewPage(),
        "embroidery"=> new EmbroideryPage(),
        "tattoo"    => new TattooPage(),
        "texeditor" => new TextureEditorPage(),
        "build"     => new BuildPage(),
        "settings"  => new SettingsPage(),
        _ => null
    };
}