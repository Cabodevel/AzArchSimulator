using ArchSimulator.Shared;

namespace ArchSimulator;

public partial class MainPage : ContentPage
{
    private readonly HostEvents _events;

    public MainPage(HostEvents events)
    {
        _events = events;
        InitializeComponent();
    }

    protected override bool OnBackButtonPressed()
    {
        Dispatcher.Dispatch(async () =>
        {
            if (await _events.GoBackAsync())
                return;
#if ANDROID
            // Sin destruirla: al volver, todo sigue como estaba.
            Platform.CurrentActivity?.MoveTaskToBack(true);
#endif
        });
        return true;
    }
}
