using System;

namespace CampusGuard.Web.Services;

public enum ToastSeverity { Success, Info, Warning, Error }

public class ToastMessage
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public ToastSeverity Severity { get; set; } = ToastSeverity.Info;
    public DateTime Timestamp { get; } = DateTime.UtcNow;
}

public class ToastService
{
    public event Action<ToastMessage>? OnShow;

    public void Success(string title, string message) => Show(title, message, ToastSeverity.Success);
    public void Info(string title, string message) => Show(title, message, ToastSeverity.Info);
    public void Warning(string title, string message) => Show(title, message, ToastSeverity.Warning);
    public void Error(string title, string message) => Show(title, message, ToastSeverity.Error);

    private void Show(string title, string message, ToastSeverity severity)
    {
        OnShow?.Invoke(new ToastMessage
        {
            Title = title,
            Message = message,
            Severity = severity
        });
    }
}
