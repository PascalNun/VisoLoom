using Eto.Drawing;
using Eto.Forms;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed record PanelInput(Guid Id, byte[] Png, PixelSize Size, string Description);

// One bounded preview surface for the reviewed input and this document's recent results.
internal sealed class PanelImages : Panel
{
    private const string InputKey = "input";
    private enum ImageMode { Result, Source, Compare }
    private string? selectedKey;
    private string? lastResultKey;
    private ImageMode mode;
    private readonly StackLayout thumbnails = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly List<ToggleButton> tiles = [];
    private readonly List<RenderButtonSurface> tileSurfaces = [];
    private readonly Button newer = new() { Text = "‹", Width = 25, ToolTip = "Newer renders" };
    private readonly Button older = new() { Text = "›", Width = 25, ToolTip = "Older renders" };
    private readonly WrappingLabel renderCount = VisoLoomPanel.CreateLabel("Recent renders", bold: true);
    private readonly RenderButtonSurface[] toolbarSurfaces;
    private readonly RenderButtonSurface saveSurface;
    private readonly RenderButtonSurface inputSurface;
    private readonly RenderButtonSurface newerSurface;
    private readonly RenderButtonSurface olderSurface;
    private readonly Control filmstrip;
    private int firstTile;
    private int visibleTiles;
    private Guid?[] shownTiles = [];
    private readonly Button inputButton = new() { Text = "Prepared input", Height = RenderControlStyle.FieldHeight, ToolTip = "Show the exact image prepared for the next render" };
    private readonly ToggleButton source = new() { Text = "Source", Height = RenderControlStyle.FieldHeight, ToolTip = "Show the Rhino image that belongs to the selected render" };
    private readonly ToggleButton result = new() { Text = "Result", Height = RenderControlStyle.FieldHeight, ToolTip = "Show the generated image" };
    private readonly WrappingLabel caption = SettingsLayout.Secondary("");
    private readonly WrappingLabel note = VisoLoomPanel.CreateLabel("");
    private readonly WrappingLabel provenance = VisoLoomPanel.CreateLabel("");
    private readonly Expander details = new() { Header = "Image details", Visible = false, Expanded = false };
    private readonly StackLayout imageFooter;
    private readonly Button open = new() { Text = "Open…", Width = 45, ToolTip = "Inspect the full-resolution image" };
    private readonly ToggleButton compare = new() { Text = "Compare", Height = RenderControlStyle.FieldHeight, ToolTip = "Compare with the original Rhino capture" };
    private readonly Drawable image = new() { Width = 1, Height = 140, BackgroundColor = SystemColors.ControlBackground, Visible = false };
    private readonly Slider divider = new() { MinValue = 0, MaxValue = 100, Value = 50, Width = 1, Visible = false,
        ToolTip = "Move the divider between source and result" };
    private readonly Button save = new() { Text = "Export…", Height = RenderControlStyle.FieldHeight };
    private readonly StackLayout actions;
    private readonly Button imageActions = new() { Text = "More…", Width = 45, ToolTip = "Image actions and project history" };
    private readonly ContextMenu imageMenu = new();
    private readonly Button? setupToggle;
    private readonly RenderComparisonStore comparisons;
    private readonly Func<RhinoDoc?>? document;
    private RenderComparisonStore? selectedComparisonStore;
    private bool canCompare;
    private bool canOpen;
    private readonly Panel frameSurface;
    private readonly Panel recentRule = SettingsLayout.Rule();
    private readonly LinkedList<Guid> galleryCache = new();
    private GalleryEntry[] galleryEntries = [];

    private sealed record GalleryEntry(Guid Id, DateTimeOffset Time, string View, bool IsCaptureTest)
    {
        public string Title => $"{(IsCaptureTest ? "Capture test · " : "")}{(string.IsNullOrWhiteSpace(View) ? "Rhino view" : View)} · {Time.ToLocalTime():g}";
    }
    private readonly TableLayout dividerRow;
    private readonly Dictionary<Guid, Bitmap?> thumbnailImages = [];
    private Guid[] thumbnailIds = [];
    private Dictionary<Guid, CompletedRender> memoryRenders = [];
    private Dictionary<Guid, ProjectRenderRow> storedRenders = [];
    private int panelWidth;
    private bool primaryReviewsInput;
    private PanelInput? input;
    private IReadOnlyList<CompletedRender> recent = [];
    private List<ProjectRenderRow> fileRows = [];
    private Guid? latestResult;
    private string? displayed;
    private Guid? failedInput;
    private Bitmap? bitmap;
    private Bitmap? comparisonSource;
    private ComparisonRecord? savedComparison;
    private string? restoringComparisonDigest;
    private bool disposed;

    public PanelImages(Button? setupToggle = null, RenderComparisonStore? comparisons = null, Func<RhinoDoc?>? document = null)
    {
        var layout = new DynamicLayout { Spacing = new Size(0, 5) };
        this.setupToggle = setupToggle;
        this.comparisons = comparisons ?? RenderComparisonStore.Default;
        this.document = document;
        toolbarSurfaces = new Button[] { source, result, compare, open, imageActions }
            .Select(button => new RenderButtonSurface(button)).ToArray();
        var modes = SettingsLayout.Actions(toolbarSurfaces[..3]);
        var inspection = SettingsLayout.Actions(toolbarSurfaces[3..]);
        actions = SettingsLayout.Row(modes, inspection);
        actions.Visible = false;
        imageActions.Click += (_, _) => ShowImageActions();
        layout.AddRow(actions);
        frameSurface = new Panel
        {
            Padding = 1, BackgroundColor = SettingsLayout.DividerColor,
            Content = image
        };
        frameSurface.Load += (_, _) => RenderControlStyle.RoundSurface(frameSurface);
        layout.AddRow(frameSurface);
        dividerRow = new TableLayout
        {
            Visible = false, Spacing = new Size(6, 0),
            Rows = { new TableRow(new Label { Text = "Source" }, new TableCell(divider, true), new Label { Text = "Result" }) }
        };
        layout.AddRow(dividerRow);
        saveSurface = new(save);
        inputSurface = new(inputButton);
        newerSurface = new(newer, inset: 0);
        olderSurface = new(older, inset: 0);
        imageFooter = SettingsLayout.Row(caption, saveSurface);
        layout.AddRow(imageFooter);
        layout.AddRow(note);
        layout.AddRow(recentRule);
        layout.AddRow(renderCount);
        filmstrip = SettingsLayout.Actions(newerSurface, thumbnails, olderSurface);
        layout.AddRow(filmstrip);
        details.Content = SettingsLayout.Inset(provenance);
        layout.AddRow(details);
        layout.AddRow(SettingsLayout.Actions(inputSurface));
        newer.Click += (_, _) => ScrollThumbnails(-1);
        older.Click += (_, _) => ScrollThumbnails(1);
        thumbnails.MouseWheel += (_, e) =>
        {
            if (e.Delta.Width == 0) return;
            ScrollThumbnails(e.Delta.Width < 0 ? 1 : -1);
            e.Handled = true;
        };
        Content = layout;
        Visible = false;
        inputButton.Click += (_, _) => SelectInput();
        frameSurface.SizeChanged += (_, _) => FitPreview();
        SizeChanged += (_, _) => FitPreview();
        open.Click += (_, _) => Open();
        source.Click += (_, _) => ShowSource();
        result.Click += (_, _) => ShowResult();
        compare.Click += (_, _) => SetMode(mode == ImageMode.Compare ? ImageMode.Result : ImageMode.Compare);
        divider.ValueChanged += (_, _) => image.Invalidate();
        image.Paint += (_, e) => PaintPreview(e.Graphics);
        save.Click += (_, _) => Export();
    }

    public Control Toolbar => actions;
    public event EventHandler? SelectionChanged;
    public event EventHandler? ImagePresented;
    public int ChoiceCount => thumbnailIds.Length + (input is null ? 0 : 1);
    public bool IsShowingInput => selectedKey == InputKey && bitmap is not null;
    public bool InputFailed => input is not null && input.Id == failedInput;
    public void SelectInput()
    {
        if (input is not null)
        {
            SetSelection(InputKey, notify: true);
            ImagePresented?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetPrimaryReviewsInput(bool value)
    {
        primaryReviewsInput = value;
        UpdatePreparedInputVisibility();
    }

    public void RefreshAppearance(bool dark)
    {
        caption.TextColor = RenderControlStyle.Secondary(dark);
        renderCount.TextColor = RenderControlStyle.Text(dark);
        frameSurface.BackgroundColor = recentRule.BackgroundColor = RenderControlStyle.Divider(dark);
        foreach (var surface in toolbarSurfaces.Concat(tileSurfaces)) surface.Refresh();
        saveSurface.Refresh();
        inputSurface.Refresh();
        newerSurface.Refresh();
        olderSurface.Refresh();
    }

    public void SetPanelWidth(int width)
    {
        panelWidth = width;
        UpdateToolbar();
        var headingOrientation = width < 300 ? Orientation.Vertical : Orientation.Horizontal;
        if (imageFooter.Orientation != headingOrientation) imageFooter.Orientation = headingOrientation;
        UpdateNavigation();
    }

    public void Update(PanelInput? prepared, IReadOnlyList<CompletedRender> renders, IReadOnlyList<ProjectRenderRow> projectRenders)
    {
        bool newInput = prepared is not null && prepared.Id != input?.Id;
        var newest = renders.FirstOrDefault()?.Output.Metadata.ResultId;
        bool newResult = newest != latestResult;
        input = prepared;
        recent = renders;
        var inMemory = renders.Select(item => item.Output.Metadata.ResultId).ToHashSet();
        fileRows = projectRenders.Where(row => !inMemory.Contains(row.ResultId)).ToList();
        storedRenders = projectRenders.ToDictionary(row => row.ResultId);
        latestResult = newest;
        if (newResult) firstTile = 0;
        UpdateThumbnails();

        string? key = newResult && newest is { } id ? id.ToString("N") : newInput ? InputKey : selectedKey;
        if ((key != InputKey || input is null) && !HasResult(key))
            key = FirstResultKey() ?? (input is null ? null : InputKey);
        actions.Visible = Visible = ChoiceCount > 0;
        SetSelection(key, notify: false);
        if (newInput || newResult)
            ImagePresented?.Invoke(this, EventArgs.Empty);
    }

    private string? FirstResultKey() => thumbnailIds.Length == 0 ? null : thumbnailIds[0].ToString("N");

    private bool HasResult(string? key) => Guid.TryParseExact(key, "N", out var id) && Array.IndexOf(thumbnailIds, id) >= 0;

    private void SelectResult(string key, bool reveal = true)
    {
        SetSelection(key, notify: true);
        if (reveal) ImagePresented?.Invoke(this, EventArgs.Empty);
    }

    private void SetSelection(string? key, bool notify)
    {
        if (selectedKey != key)
        {
            selectedKey = key;
            if (HasResult(key))
                lastResultKey = key;
            mode = ImageMode.Result;
        }
        if (notify)
            mode = ImageMode.Result;
        ShowSelected();
        if (notify)
            SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowResult()
    {
        if (selectedKey != InputKey)
            SetMode(ImageMode.Result);
        else if ((HasResult(lastResultKey) ? lastResultKey : FirstResultKey()) is { } key)
            SelectResult(key);
    }

    private void ShowSource()
    {
        if (SelectedRender is not null || savedComparison is not null)
            SetMode(ImageMode.Source);
        else if (selectedKey == InputKey)
            UpdateImageMode();
        else if (!HasResult(selectedKey))
            SelectInput();
    }

    private void SetMode(ImageMode next)
    {
        if (next != ImageMode.Result && !LoadComparisonSource())
        {
            UpdateImageMode();
            return;
        }
        mode = next;
        UpdateImageMode();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        ImagePresented?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateThumbnails()
    {
        var entries = recent.Select(render =>
        {
            var metadata = render.Output.Metadata;
            return new GalleryEntry(metadata.ResultId, metadata.CompletedAt, render.Capture.ViewName, metadata.IsUnchangedReference);
        }).Concat(fileRows.Select(row => new GalleryEntry(row.ResultId, row.CompletedAt, row.ViewName, row.IsCaptureTest)))
            .OrderByDescending(entry => entry.Time).ToArray();
        if (galleryEntries.SequenceEqual(entries)) return;

        foreach (var tile in tiles) tile.Image = null;
        Array.Clear(shownTiles);
        ReleaseGalleryThumbnails();
        galleryEntries = entries;
        thumbnailIds = entries.Select(entry => entry.Id).ToArray();
        memoryRenders = recent.ToDictionary(render => render.Output.Metadata.ResultId);
    }

    private void ScrollThumbnails(int step)
    {
        firstTile = Math.Clamp(firstTile + step, 0, Math.Max(0, galleryEntries.Length - visibleTiles));
        UpdateNavigation();
    }

    private ToggleButton AddTile(int index)
    {
        var tile = new ToggleButton { Width = 70, Height = 50, MinimumSize = Size.Empty, Cursor = Cursors.Pointer };
        tile.Click += (_, _) => ChooseTile(index);
        tile.KeyDown += (_, e) =>
        {
            if (e.Key is not (Keys.Left or Keys.Right)) return;
            int previous = firstTile + index;
            int next = Math.Clamp(previous + (e.Key == Keys.Right ? 1 : -1), 0, galleryEntries.Length - 1);
            if (next < firstTile) ScrollThumbnails(-1);
            if (next >= firstTile + visibleTiles) ScrollThumbnails(1);
            SelectResult(galleryEntries[next].Id.ToString("N"), reveal: false);
            tiles[next - firstTile].Focus();
            e.Handled = true;
        };
        var surface = new RenderButtonSurface(tile, inset: 0, height: 50);
        tileSurfaces.Add(surface);
        thumbnails.Items.Add(surface);
        return tile;
    }

    private void ChooseTile(int index)
    {
        if (index < visibleTiles && index + firstTile < galleryEntries.Length)
            SelectResult(galleryEntries[index + firstTile].Id.ToString("N"), reveal: false);
    }

    private Bitmap? Thumbnail(Guid id)
    {
        if (thumbnailImages.TryGetValue(id, out var cached)) return cached;
        // Native grids request cells on demand. Keep only a small set of
        // resized thumbnails across scrolling, in addition to the shortcuts.
        const int cacheLimit = 48;
        if (galleryCache.Count >= cacheLimit)
        {
            var oldest = galleryCache.First;
            while (oldest is not null && Array.IndexOf(shownTiles, oldest.Value) >= 0) oldest = oldest.Next;
            if (oldest is not null)
            {
                thumbnailImages.Remove(oldest.Value, out var image);
                galleryCache.Remove(oldest);
                image?.Dispose();
            }
        }
        var thumb = ReadThumbnail(id);
        thumbnailImages.Add(id, thumb);
        galleryCache.AddLast(id);
        return thumb;
    }

    private Bitmap? ReadThumbnail(Guid id) => memoryRenders.TryGetValue(id, out var render)
        ? MakeThumbnail(render.Output)
        : storedRenders.TryGetValue(id, out var stored) ? MakeThumbnail(stored) : null;

    private void ReleaseGalleryThumbnails()
    {
        foreach (Guid id in galleryCache)
            if (thumbnailImages.Remove(id, out var image)) image?.Dispose();
        galleryCache.Clear();
    }

    // A project row's thumbnail comes from its own file on disk; a missing or
    // unreadable file leaves the row listed with an honest note instead.
    private static Bitmap? MakeThumbnail(ProjectRenderRow row)
    {
        try
        {
            if (ReadProjectFile(row) is not { } png) return null;
            using var stream = new MemoryStream(png, writable: false);
            using var decoded = new Bitmap(stream);
            double scale = Math.Min(60d / decoded.Width, 38d / decoded.Height);
            return new Bitmap(decoded, Math.Max(1, (int)Math.Round(decoded.Width * scale)),
                Math.Max(1, (int)Math.Round(decoded.Height * scale)), ImageInterpolation.High);
        }
        catch (Exception) { return null; }
    }

    private static Bitmap? MakeThumbnail(ProviderResult output)
    {
        try
        {
            var frame = output.Metadata.Plan.Final;
            ResolutionPlanner.ValidateSize(frame, ResolutionPlanner.ExportPixelLimit);
            if (PngHeader.ReadExport(output.PngBytes) != frame) return null;
            using var stream = new MemoryStream(output.PngBytes, writable: false);
            using var decoded = new Bitmap(stream);
            if (decoded.Width != frame.Width || decoded.Height != frame.Height) return null;
            double scale = Math.Min(60d / frame.Width, 38d / frame.Height);
            return new Bitmap(decoded, Math.Max(1, (int)Math.Round(frame.Width * scale)),
                Math.Max(1, (int)Math.Round(frame.Height * scale)), ImageInterpolation.High);
        }
        catch (Exception) { return null; } // The list remains available if Rhino cannot make a thumbnail.
    }

    private void UpdateNavigation()
    {
        int width = panelWidth > 0 ? panelWidth : 320;
        int available = Math.Max(1, (width - 29) / 77);
        bool arrows = galleryEntries.Length > available;
        visibleTiles = Math.Min(galleryEntries.Length, arrows ? Math.Max(1, (width - 95) / 77) : available);
        firstTile = Math.Clamp(firstTile, 0, Math.Max(0, galleryEntries.Length - visibleTiles));
        recentRule.Visible = renderCount.Visible = filmstrip.Visible = galleryEntries.Length > 0;
        renderCount.ToolTip = $"{galleryEntries.Length:N0} renders in this project";
        newer.Visible = older.Visible = arrows;
        newer.Enabled = firstTile > 0;
        older.Enabled = firstTile + visibleTiles < galleryEntries.Length;
        newerSurface.Refresh();
        olderSurface.Refresh();
        UpdatePreparedInputVisibility();

        while (tiles.Count < visibleTiles) tiles.Add(AddTile(tiles.Count));
        if (shownTiles.Length != tiles.Count) Array.Resize(ref shownTiles, tiles.Count);
        for (int i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            tile.Visible = i < visibleTiles;
            if (!tile.Visible)
            {
                tile.Image = null;
                shownTiles[i] = null;
                tileSurfaces[i].Refresh();
                continue;
            }
            var entry = galleryEntries[firstTile + i];
            if (shownTiles[i] != entry.Id)
            {
                tile.Image = null;
                shownTiles[i] = entry.Id;
                tile.Image = Thumbnail(entry.Id);
                tile.Text = tile.Image is null ? "Missing" : "";
                tile.ToolTip = entry.Title;
            }
            bool selected = entry.Id.ToString("N") == selectedKey;
            if (tile.Checked != selected) tile.Checked = selected;
            tileSurfaces[i].Refresh();
        }
    }

    private void UpdatePreparedInputVisibility()
    {
        inputButton.Visible = !primaryReviewsInput && input is not null && selectedKey != InputKey && thumbnailIds.Length > 0;
        inputSurface.Refresh();
    }

    private void UpdateToolbar()
    {
        var orientation = panelWidth is > 0 and < 350 ? Orientation.Vertical : Orientation.Horizontal;
        if (actions.Orientation != orientation) actions.Orientation = orientation;
        compare.Visible = selectedKey != InputKey && (panelWidth == 0 || panelWidth >= 240);
        open.Visible = canOpen && (panelWidth == 0 || panelWidth >= 215);
        imageActions.Visible = ChoiceCount > 0;
        foreach (var surface in toolbarSurfaces) surface.Refresh();
    }

    private void ShowImageActions()
    {
        BuildImageActions();
        imageMenu.Show(imageActions, new PointF(0, 0));
    }

    private void BuildImageActions()
    {
        var previous = imageMenu.Items.ToArray();
        imageMenu.Items.Clear();
        foreach (var item in previous) item.Dispose();
        if (!compare.Visible && canCompare)
            imageMenu.Items.Add(new ButtonMenuItem((_, _) => SetMode(mode == ImageMode.Compare ? ImageMode.Result : ImageMode.Compare))
            { Text = mode == ImageMode.Compare ? "End comparison" : "Compare" });
        if (!open.Visible && canOpen)
            imageMenu.Items.Add(new ButtonMenuItem((_, _) => Open()) { Text = "Open full resolution…" });
        if (document?.Invoke() is RhinoDoc doc)
        {
            if (SelectedRender is not null || SelectedFileRow is not null)
            {
                if (SelectedRender is not null || savedComparison is not null)
                    imageMenu.Items.Add(new ButtonMenuItem((_, _) => Export(folder: true)) { Text = "Export PNG folder…" });
                imageMenu.Items.Add(new ButtonMenuItem((_, _) => SeparateLayers()) { Text = "Separate image into layers…" });
            }
            if (galleryEntries.Length > 0)
                imageMenu.Items.Add(new ButtonMenuItem((_, _) => OpenRenderFolder(doc)) { Text = "Open render folder" });
            imageMenu.Items.Add(new ButtonMenuItem((_, _) => ProjectRenderManagement.Show(this, doc)) { Text = "Manage renders…" });
        }
        if (setupToggle is not null)
            imageMenu.Items.Add(new ButtonMenuItem((_, _) => setupToggle.PerformClick()) { Text = setupToggle.Text });
    }

    private void SeparateLayers()
    {
        var image = SelectedRender?.Output.PngBytes ?? ReadProjectFile(SelectedFileRow);
        if (image is null)
        {
            SetNote("The selected render could not be read.");
            return;
        }
        using var dialog = new SeparateLayersDialog(image);
        dialog.ShowModal(this);
        if (dialog.Folder is { } path)
            SetNote($"Layers saved in {Path.GetFileName(path)}.", path);
    }

    private void OpenRenderFolder(RhinoDoc doc)
    {
        var row = SelectedFileRow ?? (SelectedRender is { } render ? storedRenders.GetValueOrDefault(render.Output.Metadata.ResultId) : null);
        row ??= galleryEntries.FirstOrDefault() is { } entry ? storedRenders.GetValueOrDefault(entry.Id) : null;
        var problem = ProjectRenderManagement.OpenFolder(ProjectRenderManagement.FolderFor(row, doc));
        if (problem.Length != 0) SetNote(problem);
    }

    private CompletedRender? SelectedRender => recent.FirstOrDefault(item => item.Output.Metadata.ResultId.ToString("N") == selectedKey);

    private ProjectRenderRow? SelectedFileRow =>
        SelectedRender is null ? fileRows.FirstOrDefault(row => row.ResultId.ToString("N") == selectedKey) : null;

    private void ShowSelected()
    {
        UpdateNavigation();
        string? key = selectedKey;
        if (key == InputKey && input is not null) key += input.Id.ToString("N");
        else if (key is not null && Guid.TryParseExact(key, "N", out var resultId) && storedRenders.TryGetValue(resultId, out var storedRow))
            key += "|" + storedRow.ImagePath;
        if (displayed == key)
        {
            UpdateImageMode();
            return;
        }
        displayed = key;
        var render = SelectedRender;
        var fileRow = SelectedFileRow;
        var prepared = selectedKey == InputKey ? input : null;
        // A project row keeps its pixels on disk: they are read when selected,
        // never carried in the Rhino file.
        byte[]? png = prepared?.Png ?? render?.Output.PngBytes ?? ReadProjectFile(fileRow);
        PixelSize? frame = prepared?.Size ?? render?.Output.Metadata.Plan.Final ?? fileRow?.Frame;
        string fullDescription = prepared?.Description
            ?? (render is not null ? $"{render.Capture.DisplayStyle}\n{render.Output.Metadata.ProviderId} · {render.Output.Metadata.ModelId}"
                : fileRow is { } row ? $"{row.DisplayStyle}\n{row.Model}" : "");
        if (prepared is not null)
            caption.Text = $"Prepared input · {FormatSize(prepared.Size)}";
        else if (fileRow is { } file)
            caption.Text = $"{(file.IsCaptureTest ? "Capture test" : "Result")} · {file.ViewName} · {FormatSize(file.Frame)}";
        else if (render is null)
            caption.Text = "";
        string? path = render?.Saving.SavedPath ?? fileRow?.ImagePath;
        provenance.Text = path is not null && fullDescription.Length > 0 ? fullDescription + "\n" + path : fullDescription;
        details.Visible = provenance.Text.Length > 0;
        // A file row names its file's own state; a missing file is information,
        // not a broken row.
        string summary = render is not null ? render.Saving.Summary : fileRow is { } row2
            ? (png is not null ? row2.Temporary ? "Temporary render · kept for 30 days." : "" : File.Exists(row2.ImagePath)
                ? "The saved file could not be read." : "The file could not be found. It may have been moved or deleted.")
            : "";
        if (summary is "Saved automatically." or "Saved to your chosen folder.") summary = "";
        SetNote(summary, path);
        bitmap?.Dispose();
        bitmap = null;
        comparisonSource?.Dispose();
        comparisonSource = null;
        savedComparison = null;
        selectedComparisonStore = null;
        restoringComparisonDigest = null;
        if (fileRow is not null && png is not null)
        {
            var digest = ContentDigest.Sha256(png);
            var bundle = RenderComparisonStore.ForBundle(fileRow.ImagePath, fileRow.ResultId);
            selectedComparisonStore = bundle ?? comparisons;
            var stored = selectedComparisonStore.Find(fileRow.ResultId);
            if (stored?.Frame == fileRow.Frame && stored.OutputSha256 == digest)
                savedComparison = stored;
            else if (bundle is null && stored is null)
            {
                restoringComparisonDigest = digest;
                _ = RestoreComparisonAsync(fileRow, digest);
            }
        }
        if (png is not null && frame is { } size)
        {
            try
            {
                using var stream = new MemoryStream(png, writable: false);
                var decoded = new Bitmap(stream);
                if (decoded.Width != size.Width || decoded.Height != size.Height)
                {
                    decoded.Dispose();
                    throw new ArgumentException("Unexpected image dimensions.");
                }
                double scale = Math.Min(1, 640d / Math.Max(size.Width, size.Height));
                if (scale < 1)
                {
                    using (decoded)
                        bitmap = new Bitmap(decoded, Math.Max(1, (int)Math.Round(size.Width * scale)),
                            Math.Max(1, (int)Math.Round(size.Height * scale)), ImageInterpolation.High);
                }
                else
                    bitmap = decoded;
                FitPreview();
            }
            catch (Exception)
            {
                if (prepared is not null) failedInput = prepared.Id;
                SetNote("Rhino could not display this preview.");
            }
        }
        UpdateImageMode();
    }

    private async Task RestoreComparisonAsync(ProjectRenderRow row, string digest)
    {
        var record = await Task.Run(() => LocalHistory.FindComparison(row.ResultId, comparisons)).ConfigureAwait(false);
        Application.Instance.AsyncInvoke(() =>
        {
            if (disposed || SelectedFileRow?.ResultId != row.ResultId || restoringComparisonDigest != digest)
                return;
            restoringComparisonDigest = null;
            if (record?.Frame == row.Frame && record.OutputSha256 == digest)
                savedComparison = record;
            UpdateImageMode();
        });
    }

    private bool LoadComparisonSource()
    {
        if (comparisonSource is not null)
            return true;
        if (bitmap is null)
            return false;
        try
        {
            byte[] png;
            var processor = new RhinoImageProcessor();
            if (SelectedRender is { } item)
                png = processor.CreateComparisonPreview(item.Capture.Png, item.Capture.Manifest.Frame, item.Output.Metadata.Plan.Final);
            else if (savedComparison is { } comparison && selectedComparisonStore?.ReadSource(comparison) is { } source)
                png = processor.CreateComparisonPreview(source, comparison.Capture, comparison.Frame);
            else
            {
                savedComparison = null;
                SetNote("Source unavailable for this render.");
                return false;
            }
            using var stream = new MemoryStream(png, writable: false);
            comparisonSource = new Bitmap(stream);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or InvalidOperationException or
            NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            SetNote("Rhino could not align this source image for comparison.");
            return false;
        }
    }

    private void UpdateImageMode()
    {
        bool reviewing = selectedKey == InputKey;
        bool paired = (SelectedRender is not null || savedComparison is not null) && bitmap is not null;
        bool comparing = paired && mode == ImageMode.Compare;
        source.Checked = reviewing || mode == ImageMode.Source;
        result.Checked = !reviewing && mode == ImageMode.Result;
        compare.Checked = comparing;
        source.Enabled = reviewing || paired;
        result.Enabled = thumbnailIds.Length > 0;
        canCompare = compare.Enabled = paired;
        compare.ToolTip = paired ? "Compare with the original Rhino capture" : "Source image unavailable for this saved render";
        divider.Visible = dividerRow.Visible = comparing;
        frameSurface.Visible = image.Visible = bitmap is not null;
        canOpen = bitmap is not null;
        UpdateToolbar();
        save.Visible = !reviewing && (SelectedRender is not null || SelectedFileRow is not null && bitmap is not null);
        saveSurface.Refresh();
        if (SelectedRender is { } render)
        {
            var frame = render.Output.Metadata.Plan.Final;
            string kind = mode switch
            {
                ImageMode.Source => "Source",
                ImageMode.Compare => "Source and result",
                _ => render.Output.Metadata.IsUnchangedReference ? "Capture test" : "Result"
            };
            string saved = !render.Saving.Temporary && render.Saving.SavedPath is not null ? " · Saved" : "";
            caption.Text = $"{kind} · {render.Capture.ViewName} · {FormatSize(frame)}{saved}";
        }
        else if (SelectedFileRow is { } row && bitmap is not null)
        {
            string kind = mode switch
            {
                ImageMode.Source => "Source",
                ImageMode.Compare => "Source and result",
                _ => row.IsCaptureTest ? "Capture test" : "Result"
            };
            string availability = !paired && restoringComparisonDigest is null ? " · Source unavailable" : "";
            string saved = row.Temporary ? "" : " · Saved";
            caption.Text = $"{kind} · {row.ViewName} · {FormatSize(row.Frame)}{saved}{availability}";
        }
        image.Invalidate();
    }

    // Use the same explicit destination for all modes. Wine can draw an
    // ImageView at 1:1, and resizing axes independently distorts tall views.
    private void PaintPreview(Graphics graphics)
    {
        if (disposed || bitmap is not { } output || image.Width <= 0 || image.Height <= 0)
            return;
        var bounds = ImageInspection.FitInside(new(output.Width, output.Height), image.Width, image.Height);
        var frame = new RectangleF((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);
        if (mode == ImageMode.Compare && comparisonSource is { } reference)
            ImageInspectionWindow.DrawWipe(graphics, reference, output, frame, frame.Left + frame.Width * divider.Value / 100f);
        else
            graphics.DrawImage(mode == ImageMode.Source ? comparisonSource ?? output : output, frame);
    }

    // A project row's pixels live on disk alone: read on demand, bounded, and
    // a missing or oversized file is named honestly instead of guessed at.
    private static byte[]? ReadProjectFile(ProjectRenderRow? row)
    {
        if (row is null) return null;
        try
        {
            string path = row.ImagePath;
            if (File.Exists(path) && new FileInfo(path).Length <= 128L * 1024 * 1024)
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (PngHeader.ReadExport(bytes) == row.Frame)
                    return bytes;
            }
        }
        catch (Exception) { }
        return null;
    }

    private static string FormatSize(PixelSize size) => $"{size.Width:N0} × {size.Height:N0} px";

    private void FitPreview()
    {
        if (bitmap is not { Width: > 0, Height: > 0 } || Size.Width < 30) return;
        int innerWidth = Math.Min(Size.Width, frameSurface.Width);
        int width = Math.Max(30, innerWidth - 2);
        int height = (int)Math.Clamp(Math.Round((double)width * bitmap.Height / bitmap.Width), 65, 380);
        if (image.Height != height) image.Height = height;
        image.Invalidate();
    }

    private void SetNote(string message, string? path = null)
    {
        note.Text = message;
        note.Visible = message.Length != 0;
        note.ToolTip = path;
    }

    private void Open()
    {
        try
        {
            if (selectedKey == InputKey && input is { } prepared)
                ImageInspectionWindow.ShowPreview(this, prepared.Png, prepared.Description);
            else if (SelectedRender is { } item)
            {
                if (!TryOpenComparison(() => ComparisonSnapshot.Create(item.Capture.Manifest, item.Capture.Png, item.Output,
                    new RhinoImageProcessor()), item.Capture.ViewDescription))
                    ImageInspectionWindow.ShowResult(this, item.Output.PngBytes, item.Output.Metadata.Plan.Final, $"{caption.Text}\n{item.Capture.DisplayStyle}");
            }
            else if (SelectedFileRow is { } row && ReadProjectFile(row) is { } bytes)
            {
                if (savedComparison is not { } comparison || selectedComparisonStore?.ReadSource(comparison) is not { } original ||
                    !TryOpenComparison(() => ComparisonSnapshot.Create(comparison, original, bytes, new RhinoImageProcessor()), row.ViewName))
                    ImageInspectionWindow.ShowResult(this, bytes, row.Frame, $"{caption.Text}\n{row.DisplayStyle}\n{row.Model}");
            }
        }
        catch (Exception) { SetNote("Rhino could not open this image for inspection."); }
    }

    private bool TryOpenComparison(Func<ComparisonSnapshot> prepare, string description)
    {
        try
        {
            ImageInspectionWindow.ShowComparison(this, prepare(), description,
                startWithWipe: mode == ImageMode.Compare, startWithSource: mode == ImageMode.Source);
            return true;
        }
        catch (Exception)
        {
            SetNote("Source image unavailable in the full-size viewer.");
            return false;
        }
    }

    private void Export(bool folder = false)
    {
        var item = SelectedRender;
        var row = SelectedFileRow;
        byte[]? rendered = item?.Output.PngBytes ?? ReadProjectFile(row);
        if (rendered is null)
        {
            SetNote("The render could not be read.", row?.File);
            return;
        }

        string suggestedName = RenderExportName.Suggest(item?.Capture.ViewName ?? row?.ViewName, DateTimeOffset.Now);
        var record = savedComparison;
        var store = selectedComparisonStore;
        bool canExportLayers = item is not null || record is not null && store is not null;
        string? path;
        try
        {
            if (folder)
            {
                using var picker = new SelectFolderDialog { Title = "Choose where to create the PNG folder" };
                path = picker.ShowDialog(this) == DialogResult.Ok ? picker.Directory : null;
            }
            else
                path = ChooseExportFile(suggestedName, canExportLayers);
            if (path is null) return;
            if (!folder && Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                WritePng(path, rendered);
                SetNote("PNG exported.", path);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetNote(ex.Message);
            return;
        }

        byte[]? original = item?.Capture.Png;
        Func<ComparisonSnapshot>? pair = null;
        if (item is not null)
            pair = () => ComparisonSnapshot.Create(item.Capture.Manifest, item.Capture.Png, item.Output, new RhinoImageProcessor());
        else if (record is not null && store is not null)
            pair = () =>
            {
                original = store.ReadSource(record) ?? throw new InvalidOperationException("The original Rhino view is unavailable.");
                return ComparisonSnapshot.Create(record, original, rendered, new RhinoImageProcessor());
            };

        Func<ComparisonSnapshot, SurfaceSnapshot>? maps = null;
        if (item?.Capture.SavedMaps is { } memory)
            maps = snapshot => SurfaceSnapshot.Decode(memory, snapshot.SceneId, snapshot.Frame);
        else if (item is null && record?.MapsSha256 is not null && store is not null)
            maps = snapshot => SurfaceSnapshot.Decode(store.ReadMaps(record) ??
                throw new InvalidOperationException("The saved Rhino maps are unavailable."), snapshot.SceneId, snapshot.Frame);

        Func<ComparisonSnapshot, SurfaceCapture>? recapture = document?.Invoke() is { } doc
            ? snapshot => CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber)
                .CaptureLayers(doc, snapshot.Frame, original!, item?.Capture.Manifest)
            : null;
        if (pair is null)
        {
            SetNote("The original Rhino view is unavailable for this render.");
            return;
        }
        using var dialog = new RenderExportDialog(path, folder, pair, maps, recapture);
        dialog.ShowModal(this);
        if (dialog.ExportedPath is { } exported)
            SetNote($"Exported {Path.GetFileName(exported)}.", exported);
    }

    private string? ChooseExportFile(string suggestedName, bool canExportLayers)
    {
        using var picker = new SaveFileDialog
        {
            Title = "Export VisoLoom render",
            FileName = suggestedName
        };
        // Older Rhino Mac save panels retain the previous extension on a format
        // change. Leave extensions unrestricted there and apply the chosen
        // format to the final name below, before checking for replacement.
        bool mac = OperatingSystem.IsMacOS();
        picker.Filters.Add(new FileFilter("PNG image (.png)", mac ? "*" : ".png"));
        if (canExportLayers)
        {
            picker.Filters.Add(new FileFilter("Photoshop (.psd)", mac ? "*" : ".psd"));
            picker.Filters.Add(new FileFilter("OpenRaster (.ora)", mac ? "*" : ".ora"));
        }
        picker.CurrentFilterIndex = 0;
        if (picker.ShowDialog(this) != DialogResult.Ok) return null;

        string path = Path.GetFullPath(picker.FileName);
        string suffix = Path.GetExtension(path).ToLowerInvariant();
        bool hasFormatSuffix = suffix is ".png" or ".psd" or ".ora";
        string extension = picker.CurrentFilterIndex switch
        {
            0 => ".png",
            1 when canExportLayers => ".psd",
            2 when canExportLayers => ".ora",
            _ when canExportLayers && hasFormatSuffix => suffix,
            _ => ".png"
        };
        string corrected = RenderExportName.ForFormat(path, extension);
        if (corrected == path) return path;

        // The native dialog confirmed the name it returned. Check replacement
        // separately if applying the chosen format changes the destination.
        return !File.Exists(corrected) || MessageBox.Show(this,
            $"Replace {Path.GetFileName(corrected)}?", "VisoLoom · Export render",
            MessageBoxButtons.YesNo) == DialogResult.Yes ? corrected : null;
    }

    internal static void SavePng(Control owner, string fileName, byte[] bytes, Action<string, string?> report)
    {
        using var dialog = new SaveFileDialog { Title = "Save VisoLoom image", FileName = fileName };
        dialog.Filters.Add(new FileFilter("PNG image", ".png"));
        if (dialog.ShowDialog(owner) != DialogResult.Ok) return;
        try
        {
            WritePng(dialog.FileName, bytes);
            report("PNG exported.", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { report("The image could not be saved. Check the destination and free disk space.", null); }
    }

    internal static void WritePng(string path, byte[] bytes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string target = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, ".visoloom-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            disposed = true;
            imageMenu.Dispose();
            bitmap?.Dispose();
            comparisonSource?.Dispose();
            foreach (var tile in tiles) tile.Image = null;
            foreach (var thumb in thumbnailImages.Values) thumb?.Dispose();
            thumbnailImages.Clear();
        }
        base.Dispose(disposing);
    }
}
