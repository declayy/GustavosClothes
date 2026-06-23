namespace GustavosClothes.Builder;

public class BuildResult
{
    public bool Success { get; init; }
    public List<string> Log { get; init; } = new();
    public List<string> OutputFiles { get; init; } = new();
    public string? ErrorMessage { get; init; }

    public static BuildResult Failure(string error, IEnumerable<string>? log = null)
        => new() { Success = false, ErrorMessage = error, Log = log?.ToList() ?? new() };
}
