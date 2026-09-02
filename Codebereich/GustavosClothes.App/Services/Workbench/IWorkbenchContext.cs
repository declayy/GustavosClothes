using System;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Services.Workbench;

public interface IWorkbenchContext
{
    ClothDrawable? CurrentDrawable { get; }
    ClothTexture? CurrentTexture { get; }
    int WornCount { get; }
    event EventHandler? ContextChanged;
    void SetSelection(ClothDrawable? drawable, ClothTexture? texture);
    void SetWornCount(int count);
    void Clear();
}
