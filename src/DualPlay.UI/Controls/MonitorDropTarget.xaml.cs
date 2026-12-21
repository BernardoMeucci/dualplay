using System.Windows;
using DualPlay.UI.ViewModels;

namespace DualPlay.UI.Controls;

public partial class MonitorDropTarget : System.Windows.Controls.UserControl
{
    public event EventHandler<DeviceItemViewModel>? DeviceDropped;
    public event EventHandler<DeviceItemViewModel>? DeviceRemoved;

    public MonitorDropTarget()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(DeviceItemViewModel))
            ? System.Windows.DragDropEffects.Move
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(typeof(DeviceItemViewModel)) is DeviceItemViewModel vm)
        {
            DeviceDropped?.Invoke(this, vm);
        }
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: DeviceItemViewModel vm })
        {
            DeviceRemoved?.Invoke(this, vm);
        }
    }
}
