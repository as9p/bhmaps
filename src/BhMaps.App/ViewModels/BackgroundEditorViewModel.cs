using System.Windows.Media;
using System.Windows.Media.Imaging;
using BhMaps.App.Services;
using BhMaps.Core.Hashing;
using BhMaps.Core.Imaging;
using BhMaps.Core.LevelData;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Scanning;
using BhMaps.Core.Storage;
using BhMaps.Core.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BhMaps.App.ViewModels;

/// <summary>What one Save left in the library: the fitted picture, the slot it was fitted for, the maps that slot
/// belongs to, whether the user asked for it to go into the game as well, the pack it was saved into, which is the
/// pack the shell stamps when it applies it, and whether it was saved for all maps, which makes the apply an apply
/// to every map rather than to one slot. The shell does that part, so the editor never writes into the game
/// folder.</summary>
public sealed record BackgroundSave(
    string PackFile,
    string Slot,
    string MapNames,
    bool ApplyToGame,
    string PackName,
    bool AllMaps);

/// <summary>Spec 7.2: one picture, fitted to one map's background slot. The source is decoded once into a
/// 640x360 working bitmap and every preview is drawn from it on a 16 ms throttle, so a slider drag moves the
/// picture rather than queueing decodes.</summary>
public partial class BackgroundEditorViewModel : ObservableObject
{
    public const int PreviewWidth = 640;
    public const int PreviewHeight = 360;
    public const string NewPackChoice = "New pack...";

    /// <summary>3.6 E3: under the editable pack box while its name is a new pack that can be made.</summary>
    public const string NewPackHint = "Type a name, or open the list to pick a pack.";
    public const string DefaultPackName = PackNames.DefaultStem;
    public const string NoSourceText = "No picture yet. Drop one here or browse.";
    public const string NoMapsText = "No maps yet. Refresh the game data in Settings.";
    public const string PreviewSizeText = "preview 640 x 360";

    /// <summary>Spec 8: what the Values from line says instead, after the file name, when the picture the saved
    /// entry names has gone from the library.</summary>
    public const string PictureGoneText = "missing. Showing the saved file.";

    private const string BackgroundsFolder = "Backgrounds";

    private readonly AppServices _services;
    private readonly IDialogs _dialogs;
    private readonly BackgroundEditorRequest _request;
    private readonly Throttler _preview = new();

    private WorkingSource? _working;
    private string _workingPath = "";

    /// <summary>3.7.3: the file name Add as new chose, which wins over the slot's for the one save it runs.</summary>
    private string? _fileNameOverride;

    /// <summary>What Start fresh opens on: the picture asked for, or the one behind it when that is a saved file.
    /// </summary>
    private string _freshSource;

    public BackgroundEditorViewModel(
        AppServices services,
        IDialogs dialogs,
        IReadOnlyList<MapSlotChoice> maps,
        IReadOnlyList<string> packNames,
        BackgroundEditorRequest request)
    {
        _services = services;
        _dialogs = dialogs;
        _request = request;
        _freshSource = request.SourcePath;
        Maps = maps;
        PackChoices = packNames.ToList();
        // No slot means the source belongs to no map, so All maps is the row that keeps it that way (spec 5).
        SelectedMap = request.Slot is null
            ? maps.FirstOrDefault(m => m.IsAllMaps) ?? maps.FirstOrDefault()
            : maps.FirstOrDefault(m => m.Slot.Equals(request.Slot, StringComparison.OrdinalIgnoreCase))
                ?? maps.FirstOrDefault();
        Error = "";
        SourceDetail = "";
        PanX = 0.5;
        PanY = 0.5;
        Zoom = PanZoom.MinZoom;

        // The tile's own pack, so Save replaces the picture the user was looking at. Opened from anywhere else
        // it is a fresh Custom Pack N (3.6 E2, 3.9.3): custom backgrounds are a pack of their own.
        var requested = packNames.FirstOrDefault(p => p.Equals(request.PackName, StringComparison.OrdinalIgnoreCase));
        PackName = requested ?? PackNames.NextFree(TakenPackNames());
        ValuesFromText = "";

        // Last: the change hook reads everything above it.
        SourcePath = request.SourcePath;

        // Later still: the record's own source has to win over the request's, and its stage over the empty one the
        // hook above leaves behind.
        LoadRecord(request);
    }

    public event Action<bool>? CloseRequested;

    public IReadOnlyList<MapSlotChoice> Maps { get; }

    public IReadOnlyList<string> PackChoices { get; }

    /// <summary>What Save wrote into the library, or null while nothing has been saved.</summary>
    public BackgroundSave? Saved { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(OverwriteHint), nameof(MapLabel), nameof(SaveAndApplyText), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(SaveAndApplyCommand), nameof(SaveOnlyCommand), nameof(AddAsNewCommand))]
    public partial MapSlotChoice? SelectedMap { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(HasSource), nameof(Title), nameof(SourceFileName), nameof(EmptyText), nameof(OverwriteHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveAndApplyCommand), nameof(SaveOnlyCommand), nameof(AddAsNewCommand))]
    public partial string SourcePath { get; set; }

    [ObservableProperty]
    public partial ImageSource? Preview { get; set; }

    [ObservableProperty]
    public partial ImageSource? SourceThumbnail { get; set; }

    /// <summary>"flowermap, 1920 x 1080" under the source's file name, or "" while it is unknown.</summary>
    [ObservableProperty]
    public partial string SourceDetail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsFill), nameof(CanPanX), nameof(CanPanY), nameof(FitFill), nameof(FitFit), nameof(FitCenter), nameof(FitStretch))]
    public partial PictureFit Fit { get; set; }

    /// <summary>Where the picture sits along what hangs over the stage, 0..1. The sliders, the drag and the wheel on
    /// the preview all move it (3.10).</summary>
    [ObservableProperty]
    public partial double PanX { get; set; }

    [ObservableProperty]
    public partial double PanY { get; set; }

    /// <summary>3.10: 1..4 over the Fill's cover fit, shown as 100%..400%. Fill only, as the pan is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText), nameof(CanPanX), nameof(CanPanY))]
    public partial double Zoom { get; set; }

    public string ZoomText => $"{Math.Round(Zoom * 100)}%";

    [ObservableProperty]
    public partial double DarkenPercent { get; set; }

    /// <summary>3.6 E4: hue rotation in degrees, -180..180.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HueText))]
    public partial int Hue { get; set; }

    /// <summary>3.6 E4: -100..100, where 0 leaves the picture as it is.</summary>
    [ObservableProperty]
    public partial double SaturationPercent { get; set; }

    /// <summary>3.6 E4: -100..100, where 0 leaves the picture as it is.</summary>
    [ObservableProperty]
    public partial double ContrastPercent { get; set; }

    /// <summary>3.6 E4: 0..100.</summary>
    [ObservableProperty]
    public partial double BlurPercent { get; set; }

    /// <summary>3.6 E4: the sign is part of the reading, as on the platform editor: "+12" one way, "-30" the
    /// other, and "0" neither.</summary>
    public string HueText => Hue > 0 ? $"+{Hue}" : Hue.ToString();

    /// <summary>3.6 E3: the editable box's text. An existing pack's name saves into it; anything else is a new
    /// pack.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewPack), nameof(PackNameError), nameof(PackNameHint), nameof(CanSave), nameof(OverwriteHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveAndApplyCommand), nameof(SaveOnlyCommand))]
    public partial string PackName { get; set; }

    [ObservableProperty]
    public partial string Error { get; set; }

    /// <summary>"Values from Default, saved 12 Sep 22:03.", or the missing-picture line (spec 8).</summary>
    [ObservableProperty]
    public partial string ValuesFromText { get; set; }

    /// <summary>Whether the Values from line and its Start fresh link are shown (spec 8).</summary>
    [ObservableProperty]
    public partial bool HasValuesFrom { get; set; }

    /// <summary>3.0: the window is named for the map, the way the platform editor is, never for the file.</summary>
    public string Title =>
        SelectedMap is { } map ? $"Edit background, {map.DisplayNames}" : "Edit background";

    public string SourceFileName => SourcePath.Length == 0 ? "" : Path.GetFileName(SourcePath);

    public bool HasSource => File.Exists(SourcePath);

    /// <summary>"All maps" is always there, so the question is whether any map is (spec 5).</summary>
    public bool HasMaps => Maps.Any(m => !m.IsAllMaps);

    /// <summary>The Map row's own note: empty while there are maps to pick from (decision C-D8).</summary>
    public string MapLabel => HasMaps ? "" : NoMapsText;

    /// <summary>What the preview says instead of a picture: nothing chosen yet, or a source that has gone.</summary>
    public string EmptyText => SourcePath.Length == 0
        ? NoSourceText
        : HasSource ? "" : $"{SourceFileName} is no longer in {_request.PackName ?? "the library"}. Choose another source.";

    public bool IsFill => Fit == PictureFit.Fill;

    /// <summary>Whether the picture hangs over the stage along X: always once it is zoomed in, and at 100% only
    /// when the picture is a different shape from the stage (3.10).</summary>
    public bool CanPanX => IsFill && (Zoom > PanZoom.MinZoom || PanOverflow().X > 0);

    public bool CanPanY => IsFill && (Zoom > PanZoom.MinZoom || PanOverflow().Y > 0);

    public bool IsNewPack =>
        !PackChoices.Any(p => p.Equals(EffectivePackName, StringComparison.OrdinalIgnoreCase));

    public string EffectivePackName => PackName.Trim();

    public string PackNameError =>
        IsNewPack && !PackNameValidator.IsValid(EffectivePackName, out var error) ? error : "";

    /// <summary>Under the box while the name is a new pack that can be made; the error line takes its place
    /// otherwise. Null hides the line.</summary>
    public string? PackNameHint => IsNewPack && PackNameError.Length == 0 ? NewPackHint : null;

    public string Slot => SelectedMap?.Slot ?? "";

    /// <summary>Under All maps the save writes every map's slot, so the button says so before it is pressed.</summary>
    public string SaveAndApplyText =>
        SelectedMap is { IsAllMaps: true } ? "Save and apply to all maps" : "Save and apply";

    /// <summary>Spec 7.2, shown only when Save would replace a file that is already in the pack.</summary>
    public string OverwriteHint =>
        PackFileName() is { Length: > 0 } name && !IsNewPack && File.Exists(PackFilePath())
            ? $"Replaces {name} in {EffectivePackName}. Pick another pack to keep the original."
            : "";

    public bool FitFill
    {
        get => Fit == PictureFit.Fill;
        set { if (value) { Fit = PictureFit.Fill; } }
    }

    public bool FitFit
    {
        get => Fit == PictureFit.Fit;
        set { if (value) { Fit = PictureFit.Fit; } }
    }

    public bool FitCenter
    {
        get => Fit == PictureFit.Center;
        set { if (value) { Fit = PictureFit.Center; } }
    }

    public bool FitStretch
    {
        get => Fit == PictureFit.Stretch;
        set { if (value) { Fit = PictureFit.Stretch; } }
    }

    public bool CanSave => CanAddAsNew && PackNameError.Length == 0;

    /// <summary>3.6 E1: the Save rule without the pack name, because Add as new asks for its own.</summary>
    public bool CanAddAsNew => HasSource && SelectedMap is not null && !IsSaving;

    /// <summary>True while a save writes. The window stays open for it, so what it saved still reaches the pages.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanAddAsNew), nameof(CanCloseWindow))]
    [NotifyCanExecuteChangedFor(nameof(SaveAndApplyCommand), nameof(SaveOnlyCommand), nameof(AddAsNewCommand))]
    public partial bool IsSaving { get; set; }

    public bool CanCloseWindow => !IsSaving;

    private FitOptions Options => PictureFits.Options(
        Fit, PanX, PanY, DarkenPercent / 100.0, Hue, SaturationPercent / 100.0, ContrastPercent / 100.0, BlurPercent / 100.0, Zoom);

    public void AcceptDroppedFile(string path) => SourcePath = path;

    /// <summary>The render a drag ends with: the throttle can only have dropped values that are stale by now, so
    /// the newest ones are drawn with nothing queued behind them (spec 7.2).</summary>
    public void RenderFinal()
    {
        _preview.Cancel();
        SchedulePreview();
    }

    partial void OnSourcePathChanged(string value)
    {
        _working = null;
        _workingPath = "";
        LoadSourceInfo(value);
        SchedulePreview();
    }

    partial void OnFitChanged(PictureFit value) => SchedulePreview();

    partial void OnPanXChanged(double value) => SchedulePreview();

    partial void OnPanYChanged(double value) => SchedulePreview();

    partial void OnZoomChanged(double value) => SchedulePreview();

    partial void OnDarkenPercentChanged(double value) => SchedulePreview();

    partial void OnHueChanged(int value) => SchedulePreview();

    partial void OnSaturationPercentChanged(double value) => SchedulePreview();

    partial void OnContrastPercentChanged(double value) => SchedulePreview();

    partial void OnBlurPercentChanged(double value) => SchedulePreview();

    [RelayCommand]
    private void Replace()
    {
        if (_dialogs.PickImageFile("Choose a source image") is { } file)
        {
            SourcePath = file;
        }
    }

    [RelayCommand]
    private void ResetPanX() => PanX = 0.5;

    [RelayCommand]
    private void ResetPanY() => PanY = 0.5;

    [RelayCommand]
    private void ResetZoom() => Zoom = PanZoom.MinZoom;

    /// <summary>3.10: a double-click on the preview puts the picture back in the middle and leaves the zoom.</summary>
    public void CentrePan()
    {
        if (!IsFill)
        {
            return;
        }

        PanX = 0.5;
        PanY = 0.5;
    }

    /// <summary>3.10: dragging the preview moves the picture. The delta arrives in the preview's own 640 by 360
    /// pixels, which is the box the preview is fitted to, and <see cref="PanZoom.Drag"/> turns it into pan units by
    /// the overflow there. A picture with no overflow one way does not move that way.</summary>
    public void DragPan(double dxPreviewPixels, double dyPreviewPixels)
    {
        if (!IsFill || _working is not { } source)
        {
            return;
        }

        var (panX, panY) = PanZoom.Drag(
            source.NaturalWidth,
            source.NaturalHeight,
            PreviewWidth,
            PreviewHeight,
            Zoom,
            PanX,
            PanY,
            dxPreviewPixels,
            dyPreviewPixels);
        PanX = panX;
        PanY = panY;
    }

    /// <summary>3.10: the wheel over the preview zooms 10% a notch about the preview point under the cursor, so the
    /// part of the picture under it stays there, and the pan follows. The zoom holds to 100%..400%.</summary>
    public void WheelZoom(double previewX, double previewY, double notches)
    {
        if (!IsFill || notches == 0 || _working is not { } source)
        {
            return;
        }

        (Zoom, PanX, PanY) = Wheeled(source.NaturalWidth, source.NaturalHeight, Zoom, PanX, PanY, previewX, previewY, notches);
    }

    /// <summary>The zoom and pan after that many wheel notches about a point of the 640 by 360 preview.</summary>
    public static (double Zoom, double PanX, double PanY) Wheeled(
        double sourceWidth,
        double sourceHeight,
        double zoom,
        double panX,
        double panY,
        double previewX,
        double previewY,
        double notches) =>
        PanZoom.ZoomAbout(
            sourceWidth,
            sourceHeight,
            PreviewWidth,
            PreviewHeight,
            zoom,
            panX,
            panY,
            zoom * Math.Pow(PanZoom.WheelStep, notches),
            previewX,
            previewY);

    /// <summary>How far the source hangs over the stage at 100%, which is what the pan sliders can move along
    /// before any zoom. Nothing until the source has decoded.</summary>
    private (double X, double Y) PanOverflow() =>
        _working is { } source
            ? PanZoom.Overflow(source.NaturalWidth, source.NaturalHeight, PreviewWidth, PreviewHeight, PanZoom.MinZoom)
            : (0, 0);

    [RelayCommand]
    private void ResetDarken() => DarkenPercent = 0;

    [RelayCommand]
    private void ResetHue() => Hue = 0;

    [RelayCommand]
    private void ResetSaturation() => SaturationPercent = 0;

    [RelayCommand]
    private void ResetContrast() => ContrastPercent = 0;

    [RelayCommand]
    private void ResetBlur() => BlurPercent = 0;

    /// <summary>Spec 8: the remembered values go and the editor is the one a first save would have opened, on the
    /// picture those values were for. A request that named a picture of its own keeps it, because that picture is
    /// what the user opened.</summary>
    [RelayCommand]
    private void StartFresh()
    {
        SourcePath = _freshSource;
        Fit = PictureFit.Fill;
        PanX = 0.5;
        PanY = 0.5;
        Zoom = PanZoom.MinZoom;
        DarkenPercent = 0;
        Hue = 0;
        SaturationPercent = 0;
        ContrastPercent = 0;
        BlurPercent = 0;
        HasValuesFrom = false;
        ValuesFromText = "";

        // Every value above may already have been the default, in which case no change hook ran and the saved
        // file would still be on the stage.
        SchedulePreview();
    }

    /// <summary>Spec 8: the slot's saved entry opens the editor where the last save left it. The picture it names
    /// is the source again when it is still in the library; when it has gone the fit, the pan and the darken still
    /// load and the stage shows the file that was saved, which Save cannot replace until a source is chosen.
    /// </summary>
    private void LoadRecord(BackgroundEditorRequest request)
    {
        if (request.SourcePack is not { } pack || Slot.Length == 0)
        {
            return;
        }

        // A picture of the pack's own that was saved here (Add as new, All maps) has an entry for itself, and that
        // is the one that says what went into it.
        var record = BackgroundEditRecord.Load(pack.FullPath);
        var relative = AssetPath.Background(Slot);
        if (request.SourcePath.Length > 0
            && Path.GetRelativePath(pack.FullPath, request.SourcePath) is var own
            && record.Entry(own) is not null)
        {
            relative = own;
        }

        if (record.Entry(relative) is not { } entry)
        {
            return;
        }

        // Save goes back to the pack the values came from, when the list still has it, because that is the set the
        // user is carrying on with (spec 5.3).
        if (PackChoices.Any(p => p.Equals(pack.Name, StringComparison.OrdinalIgnoreCase)))
        {
            PackName = pack.Name;
        }

        // A tile or a card opens the finished file, which has the values in it already: they go back on the picture
        // it was made from, or on nothing when that has gone or was itself written over.
        if (IsFinishedFile(request.SourcePath, pack, relative))
        {
            if (!HashIs(request.SourcePath, entry.Hash) || !File.Exists(entry.Picture) || HashIs(entry.Picture, entry.Hash))
            {
                return;
            }

            _freshSource = entry.Picture;
            SourcePath = entry.Picture;
        }

        Fit = FromRecord(entry.Mode);
        PanX = entry.PanX;
        PanY = entry.PanY;

        // 3.10: records written before 3.10 have no zoom, which reads as 100%.
        Zoom = PanZoom.ClampZoom(entry.Zoom ?? PanZoom.MinZoom);
        DarkenPercent = entry.Darken;

        // 3.6 E4: records written before 3.6 have no adjustments, which reads as none.
        Hue = (int)Math.Round(entry.Hue ?? 0);
        SaturationPercent = (entry.Saturation ?? 0) * 100;
        ContrastPercent = (entry.Contrast ?? 0) * 100;
        BlurPercent = (entry.Blur ?? 0) * 100;
        HasValuesFrom = true;
        ValuesFromText = $"Values from {pack.Name}, saved {entry.SavedAt.ToLocalTime():d MMM HH:mm}.";

        if (request.SourcePath.Length > 0)
        {
            // Opened from a picture tile: that picture is the source, whatever the entry remembers.
            return;
        }

        if (File.Exists(entry.Picture))
        {
            SourcePath = entry.Picture;
            return;
        }

        ValuesFromText = $"{Path.GetFileName(entry.Picture)}, {PictureGoneText}";
        ShowSavedFile(Path.Combine(pack.FullPath, relative));
    }

    /// <summary>Whether the path is the file the entry is about, in the pack or in the game.</summary>
    private bool IsFinishedFile(string path, Pack pack, string relative) =>
        path.Length > 0
        && (Same(path, Path.Combine(pack.FullPath, relative)) || Same(path, Path.Combine(_services.GamePath, relative)));

    private static bool Same(string path, string other) =>
        Path.GetFullPath(path).Equals(Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);

    private static bool HashIs(string path, string hash)
    {
        try
        {
            return FileHasher.Hash(path).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The stage for an entry whose picture has gone: the file that save left in the pack, decoded for the
    /// preview. async void like the source row, because nothing above the constructor's frame can catch.</summary>
    private async void ShowSavedFile(string packFile)
    {
        if (!File.Exists(packFile))
        {
            return;
        }

        WorkingSource decoded;
        try
        {
            decoded = await Task.Run(() => BackgroundFitter.LoadWorkingSource(packFile, PreviewWidth, PreviewHeight));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            Error = "Could not read the saved background: " + ex.Message;
            return;
        }

        // A source picked while the decode ran owns the stage; this one is only what there was without it.
        if (SourcePath.Length == 0)
        {
            Preview = decoded.Bitmap;
        }
    }

    /// <summary>The editor's fit and the record's are the same three choices under two names (spec 8).</summary>
    internal static BackgroundMode ToRecord(PictureFit fit) => fit switch
    {
        PictureFit.Fit => BackgroundMode.Contain,
        PictureFit.Center => BackgroundMode.Center,
        PictureFit.Stretch => BackgroundMode.Stretch,
        _ => BackgroundMode.Cover,
    };

    /// <summary>The way back, with an unknown value from a newer version reading as the default.</summary>
    internal static PictureFit FromRecord(BackgroundMode mode) => mode switch
    {
        BackgroundMode.Contain => PictureFit.Fit,
        BackgroundMode.Center => PictureFit.Center,
        BackgroundMode.Stretch => PictureFit.Stretch,
        _ => PictureFit.Fill,
    };

    /// <summary>"Save and apply": the picture goes into the pack and on into the game. The game write itself is
    /// the shell's business, because it needs the boundary, the snapshot and the undo (spec 8, 3.0 E).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAndApplyAsync() => SaveAsync(apply: true);

    /// <summary>"Save only": the same write into the library, with nothing said to the game (3.0 E).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveOnlyAsync() => SaveAsync(apply: false);

    /// <summary>3.7.3: "Add as new" asks for the new picture's name and its pack, then runs Save only under
    /// that name. The popup refuses a name the pack already holds, so no Replace question can come up and the
    /// source is never overwritten.</summary>
    [RelayCommand(CanExecute = nameof(CanAddAsNew))]
    private async Task AddAsNewAsync()
    {
        var startPack = _request.PackName ?? _request.SourcePack?.Name;
        var popup = new AddAsNewViewModel(
            PackChoices,
            startPack,
            Path.GetFileNameWithoutExtension(SourcePath),
            pack => PictureImporter.ExistingNames(_services.LibraryPath, pack),
            TakenPackNames());
        if (!_dialogs.AddAsNew(popup))
        {
            return;
        }

        var packBefore = PackName;
        PackName = popup.EffectivePackName;
        _fileNameOverride = popup.FileName;
        await SaveAsync(apply: false);
        if (Saved is null)
        {
            // The save failed and the editor stays open, so it goes back to what its own boxes say.
            _fileNameOverride = null;
            PackName = packBefore;
        }
    }

    /// <summary>Every pack name a new pack must not reuse: the list's, plus folders on disk the snapshot has not
    /// picked up.</summary>
    private List<string> TakenPackNames()
    {
        var names = PackChoices.ToList();
        var root = PackScanner.PacksRoot(_services.LibraryPath);
        try
        {
            if (Directory.Exists(root))
            {
                names.AddRange(Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable packs folder leaves the list's names, which is what the editor saves against anyway.
        }

        return names;
    }

    private async Task SaveAsync(bool apply)
    {
        var packFile = PackFilePath();
        var slot = Slot;
        var allMaps = SelectedMap is { IsAllMaps: true };
        if (File.Exists(packFile)
            && !_dialogs.Confirm(
                "Replace background?",
                $"{Path.GetFileNameWithoutExtension(packFile)} already exists in {EffectivePackName}. Replace it?",
                "Replace"))
        {
            return;
        }

        var path = SourcePath;
        var fit = Fit;
        var options = Options;
        var darken = DarkenPercent;
        var packRoot = PackScanner.PackRootFor(_services.LibraryPath, EffectivePackName);
        IsSaving = true;
        try
        {
            // The original, not the working bitmap: Save fits at 2048x1151 (spec 7.2).
            var bytes = await Task.Run(() => BackgroundFitter.Fit(path, options));

            // Read before the picture is written, so a record in use stops the save while nothing has changed.
            var record = await Task.Run(() => BackgroundEditRecord.LoadToChange(packRoot));
            _services.Undo.ForgetLibraryFiles(
                _services.LibraryPath, [packFile, BackgroundEditRecord.PathFor(packRoot)]);
            Directory.CreateDirectory(Path.GetDirectoryName(packFile)!);
            await Task.Run(() => FileOps.WriteAllBytes(packFile, bytes));

            // Spec 8: what the pack remembers about this slot, so the next open is where this save left it. The
            // key is the pack-relative path, which is the slot's file for a map and the picture's own name under
            // All maps.
            await Task.Run(() =>
            {
                record.Set(
                    Path.GetRelativePath(packRoot, packFile),
                    new BackgroundSlotEntry
                    {
                        SavedAt = DateTimeOffset.Now,
                        Picture = path,
                        Mode = ToRecord(fit),
                        PanX = options.PanX,
                        PanY = options.PanY,
                        Zoom = options.Zoom,
                        Darken = darken,
                        Hue = options.Hue,
                        Saturation = options.Saturation,
                        Contrast = options.Contrast,
                        Blur = options.Blur,
                        Hash = FileHasher.Hash(packFile),
                    });
                record.Save(packRoot);
            });
            Saved = new BackgroundSave(
                packFile, slot, SelectedMap?.DisplayNames ?? slot, apply, EffectivePackName,
                allMaps || _fileNameOverride is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            _dialogs.Error("Could not save the background", ex.Message);
            return;
        }
        finally
        {
            IsSaving = false;
        }

        CloseRequested?.Invoke(true);
    }

    private string PackFilePath() =>
        Path.Combine(PackScanner.PackRootFor(_services.LibraryPath, EffectivePackName), BackgroundsFolder, PackFileName());

    /// <summary>The name Save writes under: the map's slot, or under All maps the source's own name, which is what
    /// makes the file an any-map picture rather than one map's (spec 5). A source already named like a slot gets
    /// " all maps" so the save cannot become that map's picture by accident.</summary>
    private string PackFileName()
    {
        if (_fileNameOverride is { } chosen)
        {
            return chosen;
        }

        if (SelectedMap is not { IsAllMaps: true })
        {
            return Slot;
        }

        var name = Path.GetFileNameWithoutExtension(SourcePath);
        var isSlotName = Maps.Any(
            m => !m.IsAllMaps
                && Path.GetFileNameWithoutExtension(m.Slot).Equals(name, StringComparison.OrdinalIgnoreCase));
        return isSlotName ? $"{name} all maps.jpg" : $"{name}.jpg";
    }

    /// <summary>The Source row: a thumbnail, and the pack and pixel size under the file name. Both are file work,
    /// so both arrive late and neither blocks the preview.</summary>
    private async void LoadSourceInfo(string path)
    {
        SourceThumbnail = null;
        SourceDetail = "";
        if (!File.Exists(path))
        {
            return;
        }

        var pack = PackOfPath(path);
        WorkingSource? source;

        // async void: nothing above this frame can catch, so a file that goes away between the drop and the read
        // has to land in the Error line rather than on the dispatcher.
        try
        {
            // Loaded the way the preview loads it, so a phone picture lies the same way up in both.
            source = await Task.Run(() => BackgroundFitter.LoadWorkingSource(path, ThumbnailProvider.DecodeWidth, 1));
        }
        catch (Exception ex) when (ex is FileFormatException or NotSupportedException)
        {
            // Not a picture: the preview says so.
            source = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            return;
        }

        if (!string.Equals(path, SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SourceThumbnail = source?.Bitmap;
        SourceDetail = source is { } s ? $"{pack}, {s.NaturalWidth} x {s.NaturalHeight}" : pack;
    }

    /// <summary>The pack a path sits in, when it sits under the library's packs root.</summary>
    private string PackOfPath(string path)
    {
        var root = PackScanner.PacksRoot(_services.LibraryPath);
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return _request.PackName ?? "Not in a pack";
        }

        var rest = full[(Path.GetFullPath(root).Length + 1)..];
        var cut = rest.IndexOf(Path.DirectorySeparatorChar);
        return cut < 0 ? rest : rest[..cut];
    }

    /// <summary>Spec 7.2: 16 ms throttle, newest values win, rendered off the UI thread from a working bitmap that
    /// is decoded once per source. A source that is not there clears the preview at once.</summary>
    private void SchedulePreview()
    {
        var path = SourcePath;
        var options = Options;
        if (!File.Exists(path))
        {
            _preview.Cancel();
            Preview = null;
            return;
        }

        _preview.Run(ct => RenderAsync(path, options, ct));
    }

    private async Task RenderAsync(string path, FitOptions options, CancellationToken ct)
    {
        try
        {
            if (_working is null || !_workingPath.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                var loaded = await Task.Run(() => BackgroundFitter.LoadWorkingSource(path, PreviewWidth, PreviewHeight), ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                _working = loaded;
                _workingPath = path;

                // The pan sliders open on whichever axis this picture hangs over the stage (3.10).
                OnPropertyChanged(nameof(CanPanX));
                OnPropertyChanged(nameof(CanPanY));
            }

            var source = _working;
            var bitmap = await Task.Run(() => BackgroundFitter.Render(source, options, PreviewWidth, PreviewHeight), ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            Preview = bitmap;
            Error = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            if (!ct.IsCancellationRequested)
            {
                Preview = null;
                Error = "Could not read the image: " + ex.Message;
            }
        }
    }
}
