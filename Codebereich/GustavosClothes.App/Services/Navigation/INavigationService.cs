namespace GustavosClothes.App.Services.Navigation;

public interface INavigationService
{
    void EnterDashboard();
    void EnterCategory(string key);
    void GoTo(string route);
    void NavigateTo(string route);
    string ActiveCategory { get; }
    string ActiveRoute { get; }
}
