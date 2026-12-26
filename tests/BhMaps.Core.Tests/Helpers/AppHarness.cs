using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Threading;
using BhMaps.App.Services;
using BhMaps.App.ViewModels;

namespace BhMaps.Core.Tests.Helpers;

/// <summary>The app's shell over a throwaway game, library and app data folder, with no window: a view model test
/// runs the same code a click does. Everything runs on one STA thread with a dispatcher, the way the app does.</summary>
public sealed class AppHarness : IDisposable
{
    private const uint Key = 826351010;

    private readonly HttpClient _http = new();
    private readonly TempDir _tmp;

    private AppHarness(TempDir tmp)
    {
        _tmp = tmp;
        GameRoot = Path.Combine(tmp.Path, "game");
        Game = Path.Combine(GameRoot, "mapArt");
        Library = Path.Combine(tmp.Path, "library");
        AppData = Path.Combine(tmp.Path, "appdata");
        Directory.CreateDirectory(Library);
        Directory.CreateDirectory(AppData);
        WriteGameData(GameRoot);
        Services = new AppServices(AppData, null, null, _http);
        Services.UpdateSettings(Services.Settings with { GamePath = Game, LibraryPath = Library, WelcomeDone = true });
        Shell = new MainViewModel(Services, Dialogs);
    }

    public string Root => _tmp.Path;

    public string GameRoot { get; }

    public string Game { get; }

    public string Library { get; }

    public string AppData { get; }

    public AppServices Services { get; }

    public FakeDialogs Dialogs { get; } = new();

    public MainViewModel Shell { get; }

    public string InGame(params string[] parts) => Path.Combine([Game, .. parts]);

    public string InPack(string pack, params string[] parts) => Path.Combine([Library, "packs", pack, .. parts]);

    /// <summary>Runs the test with the game's level data read and the first scan done.</summary>
    public static void Run(Action<AppHarness> arrange, Func<AppHarness, Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    using var tmp = new TempDir();
                    using var app = new AppHarness(tmp);
                    arrange(app);
                    await app.Shell.RefreshGameDataIfStaleAsync();
                    await test(app);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("The app test did not finish.");
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Dispose()
    {
        Shell.Shutdown();

        // As when the app exits: the dispatcher stops first, so a preview still loading never comes back to
        // services that are gone.
        Dispatcher.CurrentDispatcher.InvokeShutdown();
        Services.Dispose();
        _http.Dispose();
    }

    /// <summary>Two maps, Grove and Wharf, each with a slot of its own.</summary>
    private static void WriteGameData(string root)
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "BrawlhallaAir.swf"), SwfWriter.Uncompressed([Key]));
        Swz(root, "Dynamic.swz", Level("Grove"), Level("Wharf"));
        Swz(root, "Init.swz", LevelXml.Types(("Grove", "Twilight Grove", false, false), ("Wharf", "The Wharf", false, false))
            .Replace("<LevelName>Grove</LevelName>", "<LevelName>Grove</LevelName><ThumbnailPNGFile>Grove.jpg</ThumbnailPNGFile>")
            .Replace("<LevelName>Wharf</LevelName>", "<LevelName>Wharf</LevelName><ThumbnailPNGFile>Wharf.jpg</ThumbnailPNGFile>"));
        Swz(root, "Game.swz", LevelXml.Sets(("Ranked1v1", "Grove,Wharf")));
    }

    private static string Level(string name) => LevelXml.Level(
        name, name, LevelXml.Camera(0, 0, 100, 50) + $"<Background AssetName=\"BG_{name}.jpg\" />");

    private static void Swz(string root, string name, params string[] entries) =>
        File.WriteAllBytes(Path.Combine(root, name), SwzWriter.Write(Key, [.. entries.Select(Encoding.UTF8.GetBytes)]));
}
