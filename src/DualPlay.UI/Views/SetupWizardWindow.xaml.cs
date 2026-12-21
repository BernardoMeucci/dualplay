using System.Windows;
using DualPlay.UI.ViewModels;

namespace DualPlay.UI.Views;

public partial class SetupWizardWindow : Window
{
    public SetupWizardWindow()
    {
        InitializeComponent();
        DataContext = new SetupWizardViewModel();
    }
}
