using ArchSimulator.Shared;

namespace ArchSimulator;

public partial class App : Application
{
    private readonly HostEvents _events;

    public App(HostEvents events)
    {
        _events = events;
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage(_events))
        {
            Title = "ArchSimulator",
            Width = 1440,
            Height = 900,
        };
        // Al perder el primer plano y no al detenerse: Android tarda un segundo más en avisar de lo segundo.
        window.Deactivated += async (_, _) => await _events.PauseAsync();
        return window;
    }
}
