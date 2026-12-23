using BhMaps.App.ViewModels;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>The welcome window comes back whenever the saved game folder stops working, so its capture step can meet
/// a library whose Default pack is the only vanilla copy there is.</summary>
public class WelcomeCaptureTests
{
    private static void Arrange(AppHarness app)
    {
        new FakeGameTree(app.Game).File("Grove", "a.png", "modded");
        new FakeGameTree(app.InPack("Default")).File("Grove", "a.png", "vanilla");
    }

    [Fact]
    public void Finish_LeavesADefaultPackThatIsAlreadyThereAlone() =>
        AppHarness.Run(Arrange, async app =>
        {
            var welcome = new WelcomeViewModel(app.Services, app.Dialogs);

            await welcome.FinishCommand.ExecuteAsync(null);

            Assert.Equal("vanilla", File.ReadAllText(app.InPack("Default", "Grove", "a.png")));
        });

    [Fact]
    public void Finish_CapturesIntoALibraryWithNoDefaultPack() =>
        AppHarness.Run(Arrange, async app =>
        {
            app.Dialogs.Folder = Path.Combine(app.Root, "new library");
            var welcome = new WelcomeViewModel(app.Services, app.Dialogs);
            welcome.ChangeLibraryCommand.Execute(null);

            await welcome.FinishCommand.ExecuteAsync(null);

            Assert.True(File.Exists(Path.Combine(app.Root, "new library", "packs", "Default", "Grove", "a.png")));
        });
}
