using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

public static class ClothingWorkbenchState
{
    public static ClothDrawable? CurrentDrawable { get; private set; }
    public static ClothTexture? CurrentTexture { get; private set; }
    public static int WornCount { get; private set; }

    public static event EventHandler? ContextChanged;

    public static void SetSelection(ClothDrawable? drawable, ClothTexture? texture = null)
    {
        CurrentDrawable = drawable;
        CurrentTexture = texture;
        ContextChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetWornCount(int count)
    {
        WornCount = Math.Max(0, count);
        ContextChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Clear()
    {
        CurrentDrawable = null;
        CurrentTexture = null;
        WornCount = 0;
        ContextChanged?.Invoke(null, EventArgs.Empty);
    }
}
