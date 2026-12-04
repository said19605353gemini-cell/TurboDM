using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace TurboDM.Linux.Views;

public enum MsgDialogResult { Ok, Yes, No, Cancel }

public partial class MessageDialog : Window
{
    private MsgDialogResult _result = MsgDialogResult.Cancel;

    public MessageDialog()
    {
        InitializeComponent();
    }

    public static async Task ShowInfoAsync(Window owner, string message, string title = "TurboDM")
    {
        var dlg = new MessageDialog { Title = title };
        dlg.MessageText.Text = message;
        var ok = new Button { Content = "Tamam", Width = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => { dlg._result = MsgDialogResult.Ok; dlg.Close(); };
        dlg.ButtonsPanel.Children.Add(ok);
        await dlg.ShowDialog(owner);
    }

    public static async Task<MsgDialogResult> ShowYesNoCancelAsync(Window owner, string message, string title = "TurboDM",
        string yesText = "Evet", string noText = "Hayır", bool showCancel = true)
    {
        var dlg = new MessageDialog { Title = title };
        dlg.MessageText.Text = message;

        var yes = new Button { Content = yesText };
        yes.Click += (_, _) => { dlg._result = MsgDialogResult.Yes; dlg.Close(); };
        dlg.ButtonsPanel.Children.Add(yes);

        var no = new Button { Content = noText };
        no.Click += (_, _) => { dlg._result = MsgDialogResult.No; dlg.Close(); };
        dlg.ButtonsPanel.Children.Add(no);

        if (showCancel)
        {
            var cancel = new Button { Content = "İptal" };
            cancel.Click += (_, _) => { dlg._result = MsgDialogResult.Cancel; dlg.Close(); };
            dlg.ButtonsPanel.Children.Add(cancel);
        }

        await dlg.ShowDialog(owner);
        return dlg._result;
    }
}
