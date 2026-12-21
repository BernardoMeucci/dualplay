using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DualPlay.UI.ViewModels;

namespace DualPlay.UI.Controls;

public partial class DeviceCard : System.Windows.Controls.UserControl
{
    public event EventHandler<DeviceItemViewModel>? AssignRequested;

    public DeviceCard()
    {
        InitializeComponent();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && DataContext is DeviceItemViewModel vm)
        {
            DragDrop.DoDragDrop(this, vm, System.Windows.DragDropEffects.Move);
        }
    }

    private void OnAssignClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is DeviceItemViewModel vm)
        {
            AssignRequested?.Invoke(this, vm);
        }
    }
}
