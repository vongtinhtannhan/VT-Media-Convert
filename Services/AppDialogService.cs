using System.Windows;

namespace VTMediaConvert.Services;

/// <summary>
/// Testable dialog abstraction. Replaces ~15 direct MessageBox.Show calls inside ViewModels
/// (MVVM violation + blocks unit tests). All calls marshal to the UI thread.
/// </summary>
public interface IDialogService
{
    void Info(string message, string title = "VT Media Convert");
    void Warning(string message, string title = "Thông báo");
    void Error(string message, string title = "Lỗi");
    bool Confirm(string message, string title = "Xác nhận");
}

public sealed class WpfDialogService : IDialogService
{
    private static void Invoke(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    public void Info(string message, string title = "VT Media Convert") =>
        Invoke(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information));

    public void Warning(string message, string title = "Thông báo") =>
        Invoke(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning));

    public void Error(string message, string title = "Lỗi") =>
        Invoke(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error));

    public bool Confirm(string message, string title = "Xác nhận")
    {
        bool result = false;
        Invoke(() => result = MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        return result;
    }
}
