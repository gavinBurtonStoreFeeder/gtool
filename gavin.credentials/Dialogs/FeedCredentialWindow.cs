using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Gavin.Credentials.Dialogs;

public sealed class FeedCredentialWindow
{
    private readonly CredentialStore _store;
    private readonly string _feed;
    private readonly Window _window;
    private readonly TextBox _userNameBox = new() { MaxLength = CredentialValidation.GitHubUserNameMaxLength };
    private readonly TextBox _tokenBox = new() { PasswordChar = '*' };
    private readonly TextBlock _status = WindowParts.Explanation("");
    private bool _saved;

    private FeedCredentialWindow(CredentialStore store, string feed)
    {
        _store = store;
        _feed = feed;

        var stored = store.FeedCredential(feed);
        _userNameBox.Text = stored?.UserName ?? "";
        _tokenBox.Watermark = stored is null ? "Personal access token with read:packages" : "Leave blank to keep the stored token";

        var save = new Button { Content = "Save", Padding = new Thickness(24, 6), IsDefault = true };
        var close = new Button { Content = "Close", Padding = new Thickness(18, 6), IsCancel = true };

        _window = new Window
        {
            Title = "gavin NuGet feed credential",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        save.Click += (_, _) => Save();
        close.Click += (_, _) => _window.Close();

        var page = WindowParts.Page();
        page.Children.Add(WindowParts.Heading(feed));
        page.Children.Add(WindowParts.Explanation(
            "Used by 'gavin docker-build', which passes these to docker as build arguments after a Windows Hello approval. "
            + "The token is encrypted for your Windows account and is never shown again."));
        page.Children.Add(WindowParts.Labelled("GitHub username", _userNameBox));
        page.Children.Add(WindowParts.Labelled("Personal access token", _tokenBox));
        page.Children.Add(_status);
        page.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { close, save },
        });

        _window.Content = page;
    }

    public static bool Show(CredentialStore store, string feed)
    {
        var dialog = new FeedCredentialWindow(store, feed);
        DialogThread.RunUntilClosed(dialog._window);
        return dialog._saved;
    }

    private void Save()
    {
        var edit = new FeedCredentialEdit(_feed, _userNameBox.Text ?? "", new PasswordChange.Set(_tokenBox.Text ?? ""));
        var problems = CredentialValidation.FeedCredential(edit, _store.FeedCredential(_feed) is not null);

        if (problems.Count > 0)
        {
            _status.Text = string.Join(Environment.NewLine, problems.Select(problem => problem.Message));
            return;
        }

        _store.SaveFeedCredential(edit);
        _tokenBox.Text = "";
        _tokenBox.Watermark = "Leave blank to keep the stored token";
        _saved = true;
        _status.Text = $"Saved at {DateTime.Now:HH:mm:ss}.";
    }
}
