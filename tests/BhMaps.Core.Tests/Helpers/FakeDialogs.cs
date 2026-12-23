using BhMaps.App.Services;
using BhMaps.App.ViewModels;
using BhMaps.Core.Model;

namespace BhMaps.Core.Tests.Helpers;

/// <summary>Answers every dialog without a window and remembers what was asked.</summary>
public sealed class FakeDialogs : IDialogs
{
    /// <summary>What Confirm answers, given its title. Yes unless a test says otherwise.</summary>
    public Func<string, bool> ConfirmAnswer { get; set; } = _ => true;

    public string? Folder { get; set; }

    public string? Text { get; set; }

    public List<string> Confirms { get; } = [];

    public List<string> Errors { get; } = [];

    public List<string> Infos { get; } = [];

    public List<FileFailure> Failures { get; } = [];

    public bool Confirm(string title, string message, string primary, bool destructive = false)
    {
        Confirms.Add(title);
        return ConfirmAnswer(title);
    }

    public void Error(string title, string message) => Errors.Add($"{title}: {message}");

    public void Info(string title, string message) => Infos.Add($"{title}: {message}");

    public void ShowFailures(string title, IReadOnlyList<FileFailure> failures) => Failures.AddRange(failures);

    public string? PickFolder(string title) => Folder;

    public IReadOnlyList<string>? PickFolders(string title) => Folder is null ? null : [Folder];

    public string? PickImageFile(string title) => null;

    public IReadOnlyList<string>? PickImageFiles(string title) => null;

    public string? PromptText(string title, string message, string initial) => Text;

    public bool AddAsNew(AddAsNewViewModel vm) => false;
}
