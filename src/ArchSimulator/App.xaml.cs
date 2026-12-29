namespace ArchSimulator;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new MainPage())
        {
            Title = "ArchSimulator",
            Width = 1440,
            Height = 900,
        };
    }
}
