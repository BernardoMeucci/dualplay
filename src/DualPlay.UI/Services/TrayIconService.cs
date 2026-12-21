using System.Drawing;
using WinForms = System.Windows.Forms;

namespace DualPlay.UI.Services;

/// <summary>
/// Gerencia o ícone na área de notificação (System Tray) com ação rápida de emergência.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;

    public event EventHandler? OpenRequested;
    public event EventHandler? EmergencyStopRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Abrir DualPlay", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Encerrar Sessão na TV (Emergência)", null, (_, _) => EmergencyStopRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "DualPlay — Multiseat Plug-and-Play",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateStatusText(bool isSessionActive)
    {
        _notifyIcon.Text = isSessionActive
            ? "DualPlay — Sessão ativa na TV (Ctrl+Alt+Backspace)"
            : "DualPlay — Pronto";
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
