using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace GustavosClothes.Core.Models;

public class ClothTexture : INotifyPropertyChanged
{
    private string _filePath = string.Empty;
    private int _index;

    public string FilePath
    {
        get => _filePath;
        set { _filePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(FileName)); }
    }

    [JsonIgnore]
    public string FileName => Path.GetFileName(FilePath);
    public int Index
    {
        get => _index;
        set { _index = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
