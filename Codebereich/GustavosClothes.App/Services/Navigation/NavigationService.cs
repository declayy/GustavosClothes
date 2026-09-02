using System;
using GustavosClothes.App.Views;

namespace GustavosClothes.App.Services.Navigation;

public sealed class NavigationService : INavigationService
{
    private readonly Func<MainWindow?> _window;

    public NavigationService(Func<MainWindow?> window) => _window = window;

    public string ActiveCategory => _window()?.GetActiveCategory() ?? "";
    public string ActiveRoute => _window()?.GetActiveRoute() ?? "";

    public void EnterDashboard() => _window()?.EnterDashboard();
    public void EnterCategory(string key) => _window()?.EnterCategory(key);
    public void GoTo(string route) => _window()?.GoTo(route);
    public void NavigateTo(string route) => _window()?.NavigateToPublic(route);
}
