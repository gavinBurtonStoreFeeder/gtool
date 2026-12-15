using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace Gavin.Credentials.Dialogs;

internal sealed class UserRow : INotifyPropertyChanged
{
    private string _name = "";
    private CredentialService _service;

    public CredentialService Service
    {
        get => _service;
        set
        {
            _service = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Label));
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Label));
        }
    }

    public string Label => $"{(Name.Trim().Length > 0 ? Name.Trim() : "(new user)")}  [{Service.Key()}]";

    public string Email { get; set; } = "";

    public string AccountGuid { get; set; } = "";

    public string InternalUserAccountGuid { get; set; } = "";

    public string? StoredName { get; set; }

    public string NewPassword { get; set; } = "";

    public PasswordChange PasswordChange =>
        NewPassword.Length > 0 ? new PasswordChange.Set(NewPassword)
        : StoredName is not null ? new PasswordChange.Keep(StoredName)
        : new PasswordChange.NotGiven();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed partial class UsersWindow
{
    public const double HeaderMaxHeight = 160;
    public const double EditorMinHeight = 160;
    public const double GrantsMaxHeight = 90;
    public const double WindowMinWidth = 620;
    public const double WindowMinHeight = 560;

    private readonly CredentialStore _store;
    private readonly ObservableCollection<UserRow> _rows = [];
    private readonly HashSet<string> _loadedKeys = new(StringComparer.OrdinalIgnoreCase);

    private readonly ListBox _list;
    private readonly ComboBox _serviceBox = new() { ItemsSource = new[] { CredentialService.Service, CredentialService.Rest }, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _nameBox = new();
    private readonly TextBox _emailBox = new();
    private readonly TextBox _passwordBox = new() { PasswordChar = '*' };
    private readonly TextBox _accountBox = new();
    private readonly TextBox _internalBox = new();
    private readonly StackPanel _restFields;
    private readonly StackPanel _form;
    private readonly StackPanel _grants = new() { Spacing = 4 };

    private readonly TextBlock _problems = new()
    {
        Foreground = Brushes.IndianRed,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };

    private readonly TextBlock _status = new()
    {
        Foreground = Brushes.SeaGreen,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };

    private readonly Window _window;
    private bool _loadingForm;
    private bool _saved;
    private bool _sendRequested;

    private UsersWindow(CredentialStore store, UsersRequest? request = null)
    {
        _store = store;

        foreach (var user in store.AllUsers())
        {
            _rows.Add(new UserRow
            {
                StoredName = user.Name,
                Service = user.Service,
                Name = user.Name,
                Email = user.Email,
                AccountGuid = user.AccountGuid ?? "",
                InternalUserAccountGuid = user.InternalUserAccountGuid ?? "",
            });
            _loadedKeys.Add(Key(user.Service, user.Name));
        }

        _list = new ListBox
        {
            ItemsSource = _rows,
            ItemTemplate = new FuncDataTemplate<UserRow>((_, _) => new TextBlock { [!TextBlock.TextProperty] = new Binding(nameof(UserRow.Label)) }),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
        ScrollViewer.SetAllowAutoHide(_list, false);
        _list.SelectionChanged += (_, _) => ShowSelected();

        var addButton = new Button { Content = "Add" };
        addButton.Click += (_, _) => AddRow();

        var removeButton = new Button { Content = "Remove" };
        removeButton.Click += (_, _) =>
        {
            if (_list.SelectedItem is UserRow row)
                _rows.Remove(row);
        };

        _restFields = new StackPanel { Spacing = 8, IsVisible = false };
        _restFields.Children.Add(WindowParts.Labelled("Account GUID, sent as client_id", _accountBox));
        _restFields.Children.Add(WindowParts.Labelled("Internal user account GUID, only for staff impersonating an account", _internalBox));

        _form = new StackPanel { Spacing = 8, IsEnabled = false };
        _form.Children.Add(WindowParts.Labelled("Service", _serviceBox));
        _form.Children.Add(WindowParts.Labelled("Name, typed after user=", _nameBox));
        _form.Children.Add(WindowParts.Labelled("Email", _emailBox));
        _form.Children.Add(WindowParts.Labelled("Password", _passwordBox));
        _form.Children.Add(_restFields);

        WireFormToSelection();

        var listColumn = new DockPanel { Width = 220, Margin = new Thickness(0, 0, 14, 0) };
        var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { addButton, removeButton } };
        DockPanel.SetDock(listButtons, Dock.Bottom);
        listColumn.Children.Add(listButtons);
        listColumn.Children.Add(_list);

        var editor = new DockPanel { MinHeight = EditorMinHeight, Margin = new Thickness(0, 10, 0, 10) };
        DockPanel.SetDock(listColumn, Dock.Left);
        editor.Children.Add(listColumn);
        editor.Children.Add(new ScrollViewer { Content = _form });

        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(WindowParts.Heading("Users gavin can request sfclassic tokens for"));
        page.Children.Add(WindowParts.Explanation(
            $"Passwords are encrypted for your Windows account and stored in {store.DisplayPath}, which is created when you first save. "
            + "A saved password is never shown again; type a new one to replace it, or leave the box empty to keep it. "
            + "Requesting a token asks you to approve it, and confirm with Windows Hello or your Windows password."));
        if (request is not null)
        {
            page.Children.Add(new TextBlock
            {
                Text = request.ToastMessage + $" (service: {request.Service.Key()}). Save and send saves it, then carries on with the request, which still needs your approval.",
                Foreground = Brushes.DarkOrange,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        page.Children.Add(_problems);
        page.Children.Add(_status);

        var grantsSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                WindowParts.Heading("Live grants"),
                new ScrollViewer { MaxHeight = GrantsMaxHeight, Content = _grants },
            },
        };

        RefreshGrants();

        var saveButton = new Button { Content = "Save", Padding = new Thickness(24, 6), IsDefault = true };
        var cancelButton = new Button { Content = "Close", Padding = new Thickness(18, 6), IsCancel = true };

        _window = new Window
        {
            Title = "gavin token users",
            Width = 760,
            Height = 680,
            MinWidth = WindowMinWidth,
            MinHeight = WindowMinHeight,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        saveButton.Click += (_, _) =>
        {
            if (!Validate())
                return;

            Save();
        };
        cancelButton.Click += (_, _) => _window.Close();

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelButton, saveButton },
        };

        if (request is not null)
        {
            var sendButton = new Button { Content = "Save and send", Padding = new Thickness(24, 6) };

            sendButton.Click += (_, _) =>
            {
                if (!Validate())
                    return;

                Save();
                _sendRequested = true;
                _window.Close();
            };

            buttonRow.Children.Add(sendButton);

            var row = new UserRow { Service = request.Service, Name = request.UserName };
            _rows.Add(row);
            _list.SelectedItem = row;
        }

        var header = new ScrollViewer { MaxHeight = HeaderMaxHeight, Content = page };

        var root = new Grid { Margin = new Thickness(14), RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        Grid.SetRow(header, 0);
        Grid.SetRow(editor, 1);
        Grid.SetRow(grantsSection, 2);
        Grid.SetRow(buttonRow, 3);
        root.Children.Add(header);
        root.Children.Add(editor);
        root.Children.Add(grantsSection);
        root.Children.Add(buttonRow);
        _window.Content = root;
    }

    public static UsersOutcome Show(CredentialStore store, UsersRequest? request = null)
    {
        var users = new UsersWindow(store, request);
        DialogThread.RunUntilClosed(users._window);

        if (users._sendRequested)
            return UsersOutcome.SavedAndSend;

        return users._saved ? UsersOutcome.Saved : UsersOutcome.Closed;
    }

    public static Window Create(CredentialStore store, UsersRequest? request = null) => new UsersWindow(store, request)._window;

    private static string Key(CredentialService service, string name) => $"{service.Key()}:{name.Trim()}";

    private void AddRow()
    {
        var row = new UserRow { Service = CredentialService.Service };
        _rows.Add(row);
        _list.SelectedItem = row;
        _nameBox.Focus();
    }

    private bool Validate()
    {
        var problems = CredentialValidation.Users(Users());
        _status.IsVisible = false;

        if (problems.Count == 0)
        {
            _problems.IsVisible = false;
            return true;
        }

        _problems.Text = "Not saved, fix these first:" + Environment.NewLine
            + string.Join(Environment.NewLine, problems.Select(problem => "  " + Describe(problem)));
        _problems.IsVisible = true;

        if (FirstRowIndex(problems) is { } index)
            _list.SelectedIndex = index;

        return false;
    }

    private void Save()
    {
        _store.ReplaceUsers(Users());

        var kept = _rows.Select(row => Key(row.Service, row.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var removed in _loadedKeys.Where(key => !kept.Contains(key)))
        {
            var split = removed.IndexOf(':');
            var service = removed[..split] == CredentialService.Rest.Key() ? CredentialService.Rest : CredentialService.Service;
            _store.Revoke(service, removed[(split + 1)..]);
        }

        _loadedKeys.Clear();

        foreach (var row in _rows)
        {
            row.Name = row.Name.Trim();
            row.StoredName = row.Name;
            row.NewPassword = "";
            _loadedKeys.Add(Key(row.Service, row.Name));
        }

        _saved = true;
        _status.Text = $"Saved {_rows.Count} user(s) at {DateTime.Now:HH:mm:ss}.";
        _status.IsVisible = true;
        ShowSelected();
        RefreshGrants();
    }

    private void WireFormToSelection()
    {
        void Bind(TextBox box, Action<UserRow, string> write) =>
            box.TextChanged += (_, _) =>
            {
                if (!_loadingForm && _list.SelectedItem is UserRow row)
                    write(row, box.Text ?? "");
            };

        Bind(_nameBox, (row, value) => row.Name = value);
        Bind(_emailBox, (row, value) => row.Email = value);
        Bind(_passwordBox, (row, value) => row.NewPassword = value);
        Bind(_accountBox, (row, value) => row.AccountGuid = value);
        Bind(_internalBox, (row, value) => row.InternalUserAccountGuid = value);

        _serviceBox.SelectionChanged += (_, _) =>
        {
            if (_loadingForm || _list.SelectedItem is not UserRow row || _serviceBox.SelectedItem is not CredentialService service)
                return;

            row.Service = service;
            _restFields.IsVisible = service == CredentialService.Rest;
        };
    }

    private void ShowSelected()
    {
        _loadingForm = true;
        var row = _list.SelectedItem as UserRow;

        _form.IsEnabled = row is not null;
        _serviceBox.SelectedItem = row?.Service ?? CredentialService.Service;
        _serviceBox.IsEnabled = row is not null && row.StoredName is null;
        _restFields.IsVisible = row?.Service == CredentialService.Rest;
        _nameBox.Text = row?.Name ?? "";
        _emailBox.Text = row?.Email ?? "";
        _accountBox.Text = row?.AccountGuid ?? "";
        _internalBox.Text = row?.InternalUserAccountGuid ?? "";
        _passwordBox.Text = row?.NewPassword ?? "";
        _passwordBox.Watermark = row?.StoredName is null ? "Required" : "Saved, type to replace";

        _loadingForm = false;
    }

    private List<UserEdit> Users() =>
        [.. _rows.Select(row => new UserEdit(
            row.Service,
            row.Name.Trim(),
            row.Email.Trim(),
            row.Service == CredentialService.Rest ? row.AccountGuid.Trim() : null,
            row.Service == CredentialService.Rest ? row.InternalUserAccountGuid.Trim() : null,
            row.PasswordChange))];

    private void RefreshGrants()
    {
        _grants.Children.Clear();
        var grants = _store.ActiveGrants(DateTime.UtcNow);

        if (grants.Count == 0)
        {
            _grants.Children.Add(WindowParts.Explanation("None. The next token request for any of these users asks you first."));
            return;
        }

        foreach (var grant in grants)
        {
            var revoke = new Button { Content = "Revoke", Padding = new Thickness(10, 2) };
            revoke.Click += (_, _) =>
            {
                _store.Revoke(grant.Service, grant.UserName);
                RefreshGrants();
            };

            _grants.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = $"{grant.UserName} [{grant.Service.Key()}] until {grant.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}", VerticalAlignment = VerticalAlignment.Center },
                    revoke,
                },
            });
        }
    }

    private string Describe(FieldProblem problem)
    {
        var match = RowPath().Match(problem.Field);

        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var index) || index >= _rows.Count)
            return problem.Message;

        return $"{_rows[index].Label}, {match.Groups[2].Value}: {problem.Message}";
    }

    private static int? FirstRowIndex(IReadOnlyList<FieldProblem> problems) =>
        problems
            .Select(problem => RowPath().Match(problem.Field))
            .Where(match => match.Success)
            .Select(match => int.Parse(match.Groups[1].Value))
            .Cast<int?>()
            .FirstOrDefault();

    [GeneratedRegex(@"^users\[(\d+)\]\.(\w+)$")]
    private static partial Regex RowPath();
}
