using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tempo.App.Shell;

namespace Tempo.App.Widgets;

/// <summary>Windows' own network, volume and battery icons as one button that opens quick settings.</summary>
internal sealed partial class QuickSettingsWidget(WidgetContext context) : WidgetViewModelBase(context)
{
    public ICollectionView? Icons { get; private set; }

    public override void Start()
    {
        try
        {
            Services.TrayIcons.GetArea();
            Own(Services.TrayIcons.Release);
            Icons = Services.TrayIcons.QuickSettingsIcons;
            OnPropertyChanged(nameof(Icons));
        }
        catch (InvalidOperationException ex)
        {
            // The button still works without live icons; the template shows a standard glyph instead.
            Log.Error("Could not start notification icon listener", ex);
        }
    }

    [RelayCommand]
    private void Open() => ShellActions.OpenQuickSettings();
}
