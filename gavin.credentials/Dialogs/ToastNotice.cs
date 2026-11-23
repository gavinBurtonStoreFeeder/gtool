using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Gavin.Credentials.Dialogs;

internal static class ToastNotice
{
    private const string PowerShellAppId = @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe";

    public static void Show(string title, string message)
    {
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(
                "<toast><visual><binding template=\"ToastGeneric\">"
                + $"<text>{System.Security.SecurityElement.Escape(title)}</text>"
                + $"<text>{System.Security.SecurityElement.Escape(message)}</text>"
                + "</binding></visual></toast>");

            ToastNotificationManager.CreateToastNotifier(PowerShellAppId).Show(new ToastNotification(xml));
        }
        catch (Exception)
        {
        }
    }
}
