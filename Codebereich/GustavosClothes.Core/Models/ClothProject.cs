using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace GustavosClothes.Core.Models;

public class ClothProject : INotifyPropertyChanged
{
    private string _name = "Neues Projekt";
    private string _author = string.Empty;
    private string? _filePath;

    public ClothProject()
    {
        // Any change to the project's content marks it as having unsaved changes.
        MaleDrawables.CollectionChanged   += (_, _) => IsDirty = true;
        FemaleDrawables.CollectionChanged += (_, _) => IsDirty = true;
    }

    public string Name
    {
        get => _name;
        set { _name = value; IsDirty = true; OnPropertyChanged(); }
    }

    public string Author
    {
        get => _author;
        set { _author = value; IsDirty = true; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public string? FilePath
    {
        get => _filePath;
        set { _filePath = value; OnPropertyChanged(); }
    }

    /// <summary>True when the project has changes that have not been written to disk.</summary>
    [JsonIgnore]
    public bool IsDirty { get; set; }

    public ObservableCollection<ClothDrawable> MaleDrawables { get; } = new();
    public ObservableCollection<ClothDrawable> FemaleDrawables { get; } = new();

    // Derived view — must NOT be serialized. Otherwise it is written to the .gcproj and on load
    // Newtonsoft tries to populate this non-writable Concat sequence, which can fail the whole load.
    [JsonIgnore]
    public IEnumerable<ClothDrawable> AllDrawables
        => MaleDrawables.Concat(FemaleDrawables);

    public void AddDrawables(IEnumerable<string> ydbPaths, ClothSex sex)
    {
        var collection = sex == ClothSex.Male ? MaleDrawables : FemaleDrawables;
        var existing = collection.Select(d => d.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var path in ydbPaths.Where(p => !existing.Contains(p)))
        {
            var drawable = new ClothDrawable
            {
                FilePath = path,
                Name = Path.GetFileNameWithoutExtension(path),
                Sex = sex,
                Index = collection.Count,
                HasSkin = ClothDrawable.DetectHasSkin(path),
            };
            drawable.SearchForTextures();
            drawable.SearchForFirstPersonModel();
            drawable.SearchForClothPhysics();
            collection.Add(drawable);
        }
    }

    /// <summary>Removes drawables whose .ydd file no longer exists (e.g. after an archive rebuild).
    /// Returns how many were removed so the UI can inform the user.</summary>
    public int PruneMissingDrawables()
    {
        int removed = 0;
        foreach (var col in new[] { MaleDrawables, FemaleDrawables })
        {
            for (int i = col.Count - 1; i >= 0; i--)
            {
                if (string.IsNullOrEmpty(col[i].FilePath) || !File.Exists(col[i].FilePath))
                {
                    col.RemoveAt(i);
                    removed++;
                }
            }
        }
        if (removed > 0) IsDirty = true;
        return removed;
    }

    public static ClothProject Load(string path)
    {
        var json = File.ReadAllText(path);
        // Be tolerant: skip any single property that can't be read (e.g. legacy/derived fields
        // from older saves) instead of failing the entire load.
        var settings = new JsonSerializerSettings
        {
            Error = (_, e) => e.ErrorContext.Handled = true,
            MissingMemberHandling = MissingMemberHandling.Ignore,
        };
        var project = JsonConvert.DeserializeObject<ClothProject>(json, settings)
            ?? throw new InvalidDataException("Invalid project file.");
        project.FilePath = path;
        project.IsDirty = false;
        return project;
    }

    public void Save(string path)
    {
        var json = JsonConvert.SerializeObject(this, Formatting.Indented);
        File.WriteAllText(path, json);
        FilePath = path;
        IsDirty = false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
