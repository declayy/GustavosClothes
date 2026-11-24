using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Services.Workbench;

/// <summary>
/// Workbench-Kontext — der EINZIGE State-Owner für „welches Teil/Textur ist in der Anprobe aktiv“.
/// Kompatibilitäts-Fassade: <c>ClothingWorkbenchState</c> delegiert an die geteilte Instanz
/// (<see cref="Shared"/>), so dass es im Prozess genau einen State gibt und DI-konsumierende
/// Komponenten dieselben Daten sehen wie die Bestandsseiten.
/// </summary>
public sealed class WorkbenchContext : IWorkbenchContext
{
    /// <summary>Prozessweiter Singleton — Backing-Speicher der statischen Fassade.</summary>
    public static WorkbenchContext Shared { get; } = new();

    private ClothDrawable? _drawable;
    private ClothTexture? _texture;
    private int _wornCount;
    private event EventHandler? _changed;

    public ClothDrawable? CurrentDrawable => _drawable;
    public ClothTexture? CurrentTexture => _texture;
    public int WornCount => _wornCount;

    public event EventHandler? ContextChanged
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public void SetSelection(ClothDrawable? drawable, ClothTexture? texture = null)
    {
        _drawable = drawable;
        _texture = texture;
        _changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetWornCount(int count)
    {
        _wornCount = Math.Max(0, count);
        _changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _drawable = null;
        _texture = null;
        _wornCount = 0;
        _changed?.Invoke(this, EventArgs.Empty);
    }
}