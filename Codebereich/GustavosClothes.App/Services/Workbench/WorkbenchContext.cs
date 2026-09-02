using System;
using GustavosClothes.Core.Models;
using GustavosClothes.App.Views.Pages;

namespace GustavosClothes.App.Services.Workbench;

/// <summary>Scoped Workbench-Kontext — ersetzt static ClothingWorkbenchState für DI. Delegiert intern an bestehenden Static für Kompatibilität.</summary>
public sealed class WorkbenchContext : IWorkbenchContext
{
    public ClothDrawable? CurrentDrawable => ClothingWorkbenchState.CurrentDrawable;
    public ClothTexture? CurrentTexture => ClothingWorkbenchState.CurrentTexture;
    public int WornCount => ClothingWorkbenchState.WornCount;
    public event EventHandler? ContextChanged
    {
        add => ClothingWorkbenchState.ContextChanged += value;
        remove => ClothingWorkbenchState.ContextChanged -= value;
    }
    public void SetSelection(ClothDrawable? d, ClothTexture? t) => ClothingWorkbenchState.SetSelection(d, t);
    public void SetWornCount(int c) => ClothingWorkbenchState.SetWornCount(c);
    public void Clear() => ClothingWorkbenchState.Clear();
}
