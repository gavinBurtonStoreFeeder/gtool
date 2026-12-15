using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Gavin.Credentials.Dialogs;

public static class ConsentWindow
{
    public static bool Show(ConsentRequest request, CredentialStore store)
    {
        var granted = false;
        var window = Create(request, store, () => granted = true);
        DialogThread.RunUntilClosed(window);
        return granted;
    }

    public static Window Create(ConsentRequest request, CredentialStore store, Action onGranted)
    {
        var window = new Window
        {
            Title = "gavin token request",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        var timeout = new DispatcherTimer { Interval = TokenConsent.DecisionTimeout };
        timeout.Tick += (_, _) => window.Close();
        window.Opened += (_, _) => timeout.Start();
        window.Closed += (_, _) => timeout.Stop();

        var status = WindowParts.Explanation("");

        var deny = new Button { Content = "Deny", IsCancel = true, Padding = new Thickness(18, 6) };
        var shortAllow = new Button { Content = $"Allow - {TokenConsent.ShortGrant.TotalHours:0} hour", Padding = new Thickness(18, 6) };
        var longAllow = new Button { Content = $"Allow - {TokenConsent.LongGrant.TotalHours:0} hours", Padding = new Thickness(18, 6) };

        deny.Click += (_, _) => window.Close();

        async Task Allow(TimeSpan duration)
        {
            timeout.Stop();
            deny.IsEnabled = shortAllow.IsEnabled = longAllow.IsEnabled = false;
            status.Text = "Confirm it is you in the Windows prompt.";

            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            var verified = await WindowsVerification.ConfirmAsync(
                handle,
                $"Allow {request.Service.DisplayName()} tokens for {request.UserNamesListed} for {duration.TotalHours:0} hour{(duration.TotalHours == 1 ? "" : "s")}");

            if (verified)
            {
                store.Grant(request.Service, request.UserNames, request.KeyHash, DateTime.UtcNow.Add(duration));
                onGranted();
            }

            window.Close();
        }

        shortAllow.Click += async (_, _) => await Allow(TokenConsent.ShortGrant);
        longAllow.Click += async (_, _) => await Allow(TokenConsent.LongGrant);

        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16 };
        heading.Inlines!.Add(new Run(request.Requester.ProcessName) { FontWeight = FontWeight.SemiBold });
        heading.Inlines.Add(new Run($" wants a {request.Service.DisplayName()} token for "));
        heading.Inlines.Add(new Run(request.UserNamesListed) { FontWeight = FontWeight.SemiBold });

        var details = new StackPanel { Spacing = 4 };
        details.Children.Add(Detail("Running in", request.Requester.WorkingDirectory));

        if (request.Requester.Chain.Count > 0)
            details.Children.Add(Detail("Launched by", string.Join(" < ", request.Requester.Chain)));

        var page = WindowParts.Page();
        page.Children.Add(heading);
        page.Children.Add(WindowParts.Boxed(details));
        page.Children.Add(WindowParts.Explanation(
            $"Allowing gives this requester one grant key for {request.UserNamesListed} on {request.Service.DisplayName()}. Runs that pass it with grant= are not asked again until the time runs out; "
            + "anything without it, including another agent, is asked again."));
        page.Children.Add(status);
        page.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { deny, shortAllow, longAllow },
        });

        window.Content = page;
        return window;
    }

    private static TextBlock Detail(string label, string value)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        text.Inlines!.Add(new Run($"{label}: ") { Foreground = Brushes.Gray });
        text.Inlines.Add(new Run(value) { FontFamily = new FontFamily("Consolas") });
        return text;
    }
}
