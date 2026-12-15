using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using Gavin.Credentials;
using Gavin.Credentials.Dialogs;
using Gavin.Plugins.SfClassicTokens.Tests;

[assembly: AvaloniaTestApplication(typeof(HeadlessTestApp))]

namespace Gavin.Plugins.SfClassicTokens.Tests;

public sealed class HeadlessTestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class UsersWindowLayoutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gavin-window-tests-" + Guid.NewGuid().ToString("N"));
    private readonly CredentialStore _store;

    public UsersWindowLayoutTests()
    {
        _store = new CredentialStore(Path.Combine(_folder, CredentialStore.FileName), new CountingProtector());
        _store.ReplaceUsers(
        [
            .. Enumerable.Range(1, 40).Select(i =>
                new UserEdit(CredentialService.Service, $"user-{i:00}", $"user{i}@example.com", null, null, new PasswordChange.Set("pw"))),
        ]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithFortyUsersEveryButtonStaysInsideTheWindowAndTheListScrolls(bool withRequest)
    {
        var window = Open(withRequest ? new UsersRequest(CredentialService.Service, "nobody", "test.exe") : null);

        AssertButtonsInside(window, withRequest);
        var list = window.GetLogicalDescendants().OfType<ListBox>().Single();
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroller.Extent.Height.Should().BeGreaterThan(scroller.Viewport.Height);
        Bottom(list, window).Should().BeLessThanOrEqualTo(window.ClientSize.Height);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AtTheMinimumSizeWithManyGrantsEveryButtonStaysInsideTheWindow(bool withRequest)
    {
        foreach (var i in Enumerable.Range(1, 20))
            _store.Grant(CredentialService.Service, $"user-{i:00}", GrantKeys.Hash(GrantKeys.New()), DateTime.UtcNow.AddHours(1));

        var window = Open(withRequest ? new UsersRequest(CredentialService.Service, "nobody", "test.exe") : null);
        window.MinWidth.Should().BeGreaterThan(0);
        window.MinHeight.Should().BeGreaterThan(0);

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Layout(window);

        AssertButtonsInside(window, withRequest);
        window.Close();
    }

    [AvaloniaFact]
    public void ResizingTheWindowResizesTheListAndNotTheButtonRow()
    {
        var window = Open(null);
        var list = window.GetLogicalDescendants().OfType<ListBox>().Single();
        var save = Button(window, "Save");
        var listHeight = list.Bounds.Height;
        var saveHeight = save.Bounds.Height;

        window.Height += 200;
        Layout(window);

        list.Bounds.Height.Should().BeApproximately(listHeight + 200, 1);
        save.Bounds.Height.Should().Be(saveHeight);
        AssertButtonsInside(window, withRequest: false);
        window.Close();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"Could not delete test folder {_folder}: {exception.Message}");
        }
    }

    private Window Open(UsersRequest? request)
    {
        var window = UsersWindow.Create(_store, request);
        window.Show();
        Layout(window);
        return window;
    }

    private static void Layout(Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertButtonsInside(Window window, bool withRequest)
    {
        string[] names = withRequest ? ["Add", "Remove", "Save", "Close", "Save and send"] : ["Add", "Remove", "Save", "Close"];

        foreach (var name in names)
        {
            var button = Button(window, name);
            button.IsEffectivelyVisible.Should().BeTrue($"{name} is visible");
            var topLeft = button.TranslatePoint(new Point(0, 0), window)!.Value;
            topLeft.Y.Should().BeGreaterThanOrEqualTo(0, $"{name} starts inside the window");
            Bottom(button, window).Should().BeLessThanOrEqualTo(window.ClientSize.Height, $"{name} ends inside the window");
            (topLeft.X + button.Bounds.Width).Should().BeLessThanOrEqualTo(window.ClientSize.Width, $"{name} ends inside the window's width");
        }
    }

    private static double Bottom(Control control, Window window) =>
        control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;

    private static Button Button(Window window, string content) =>
        window.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, content));
}
