using GustavosClothes.App.Settings;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App;

// Thin compatibility shim — real state lives in AppState
public static class ProjectState
{
    public static ClothProject? Current
    {
        get => AppState.CurrentProject;
        set => AppState.CurrentProject = value;
    }
}
