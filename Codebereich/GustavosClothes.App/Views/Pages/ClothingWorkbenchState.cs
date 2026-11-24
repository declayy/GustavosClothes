using GustavosClothes.App.Services.Workbench;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Kompatibilitäts-Fassade. Der ECHTE State-Owner ist <see cref="WorkbenchContext"/>;
/// hier geht alles an dessen prozessweiter geteilter Instanz (<c>WorkbenchContext.Shared</c>).
/// Bestandsseiten dürfen weiterhin dieses Static nutzen — sie sehen exakt denselben State.
/// </summary>
public static class ClothingWorkbenchState
{
    private static WorkbenchContext Impl => WorkbenchContext.Shared;

    public static ClothDrawable? CurrentDrawable => Impl.CurrentDrawable;
    public static ClothTexture? CurrentTexture => Impl.CurrentTexture;
    public static int WornCount => Impl.WornCount;

    public static event EventHandler? ContextChanged
    {
        add => Impl.ContextChanged += value;
        remove => Impl.ContextChanged -= value;
    }

    public static void SetSelection(ClothDrawable? drawable, ClothTexture? texture = null)
        => Impl.SetSelection(drawable, texture);

    public static void SetWornCount(int count) => Impl.SetWornCount(count);

    public static void Clear() => Impl.Clear();
}