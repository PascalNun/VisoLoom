using Eto.Drawing;
using Eto.Forms;
using Rhino;
using System.Text.Json;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class LocalModelsControl : Panel
{
    private const string DownloadFolderKey = "LocalEngine.DownloadFolder";
    private readonly LocalModelLibrary library = new();
    private readonly LocalModelInstaller installer = new();
    private readonly CancellationToken lifetime;
    private readonly CaptureCoordinator? coordinator;
    private readonly Panel installed = new() { Visible = false };
    private readonly WrappingLabel inventoryNote = SettingsLayout.Secondary("Checking installed models…");
    private (string Name, string Status, bool Connected)[] installedRows = [];
    private readonly WrappingLabel engineStatus = SettingsLayout.Secondary("Stopped");
    private readonly Button checkEngine = new() { Text = "Check engine" };
    private readonly Dictionary<string, WrappingLabel> installStatus = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProgressBar> installBars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> installButtons = new(StringComparer.Ordinal);
    private bool engineBusy;
    private string? engineError;
    private readonly HashSet<string> openGates = new(StringComparer.Ordinal);
    private static readonly string[] PrimaryCatalogueIds =
        ["local-klein-native", "flux3-image-klein", "flux3-image-klein-base", "flux2-klein-9b",
         "qwen-image-edit-2511", "longcat-image-edit", "flux2-dev"];
    private static readonly string[] MoreCatalogueIds =
        ["llada-image-turbo", "qwen-image-2-1"];
    private readonly Button browseModels = new() { Text = "Browse models…" };
    private readonly Button useExisting = new() { Text = "Use existing files…" };
    private readonly Panel catalogue = new() { Visible = false };    // The Hugging Face token row (ADR 0032): entered once, stored in the OS
    // credential store, needed only by gated model files.
    private readonly PasswordBox tokenEntry = new() { Width = 1 };
    private readonly Button saveToken = new() { Text = "Save token", Enabled = false };
    private readonly Button forgetToken = new() { Text = "Forget", Visible = false };
    private readonly WrappingLabel tokenStatus = SettingsLayout.Secondary("No token saved");
    private bool tokenReady;
    private readonly Panel catalogueRows = new();
    private readonly Expander moreModels = new() { Header = "More local models", Expanded = false };
    private readonly Panel existingFiles = new() { Visible = false };
    private readonly WrappingLabel locationLabel = SettingsLayout.Secondary("");
    private readonly WrappingLabel installDetails = VisoLoomPanel.CreateLabel("");
    private readonly Button changeLocation = new() { Text = "Change…" };
    private readonly Button plan = new() { Text = "Check setup" };
    private readonly WrappingLabel setupDetails = VisoLoomPanel.CreateLabel("");
    private readonly ListBox folders = new() { Height = 82, Width = 1 };
    private readonly WrappingLabel details = VisoLoomPanel.CreateLabel("");
    private readonly Button browse = new() { Text = "Choose folder…" };
    private readonly Button refresh = new() { Text = "Refresh model files" };
    private readonly Button remove = new() { Text = "Forget location" };
    private readonly Button deleteDownload = new() { Text = "Delete downloaded files…" };
    private readonly HashSet<string> managedDestinations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> installedDestinations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> downloadedNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> missingPackages = new(StringComparer.Ordinal);
    private IReadOnlyList<LocalModelFolder> models = [];
    private string downloadRoot;
    private bool busy;
    private bool loaded;
    private bool inventoryRead;
    private bool FilesBusy => DeleteFilesBlocked(false, ModelDownloadService.Instance.Current is not null,
        CaptureCoordinator.HasActiveLocalOperations, coordinator is { IsBusy: true });
    private bool DeleteBlocked => busy || FilesBusy;

    public LocalModelsControl(CancellationToken lifetime)
    {
        this.lifetime = lifetime;
        var settings = VisoLoomPlugIn.Instance?.Settings;
        string? storedFolder = settings?.GetString(DownloadFolderKey, "");
        downloadRoot = Path.IsPathFullyQualified(storedFolder ?? "") ? storedFolder! : DefaultDownloadRoot();
        ShowDownloadFolder();
        if (RhinoDoc.ActiveDoc is { } active)
        {
            coordinator = CaptureCoordinator.ForDocument(active.RuntimeSerialNumber);
            coordinator.Changed += CoordinatorChanged;
        }
        ConnectionSettings.Changed += CoordinatorChanged;
        // Downloads live with the Rhino session: this surface only renders
        // them, and re-attaches whenever it is open — including to a
        // download started by an earlier Settings window.
        ModelDownloadService.Instance.Changed += DownloadChanged;

        // More rows render with the catalogue: a card with a reviewed package
        // downloads in place, a publisher-only card keeps its gate row.
        installDetails.Visible = false;
        // The token row sits beside the download folder: a credential for
        // gated files, disclosed the same way as the provider keys.
        tokenEntry.ID = "huggingface-token";
        var tokenHint = new LinkButton { Text = "Create a token on huggingface.co", ToolTip = "https://huggingface.co/settings/tokens" };
        tokenHint.Click += (_, _) => OpenWeb("https://huggingface.co/settings/tokens");
        tokenEntry.TextChanged += (_, _) => saveToken.Enabled = tokenEntry.Text.Length != 0;
        saveToken.Click += async (_, _) =>
        {
            try
            {
                ConnectionSettings.SetHuggingFaceToken(tokenEntry.Text);
                tokenEntry.Text = "";
            }
            catch (InvalidOperationException ex) { tokenStatus.Text = ex.Message; }
        };
        forgetToken.Click += (_, _) =>
        {
            try { ConnectionSettings.SetHuggingFaceToken(null); }
            catch (InvalidOperationException ex) { tokenStatus.Text = ex.Message; }
        };
        catalogue.Content = SettingsLayout.Inset(SettingsLayout.Stack(
            catalogueRows, moreModels, SettingsLayout.Rule(),
            SettingsLayout.Row(SettingsLayout.Caption("Download folder", locationLabel), changeLocation),
            // The entry sits on its own full-width line, the provider key
            // form's shape: a side-by-side row would collapse it to Width = 1.
            SettingsLayout.Caption("Hugging Face token", tokenStatus),
            tokenEntry,
            SettingsLayout.Actions(saveToken, forgetToken, tokenHint),
            SettingsLayout.Secondary("Needed only for gated model files. The bearer goes only to huggingface.co, never to signed CDN redirects, files or logs."),
            installDetails));
        RefreshTokenRow();

        existingFiles.Content = SettingsLayout.Inset(SettingsLayout.Stack(
            SettingsLayout.Actions(browse, refresh), folders, details,
            new Expander { Header = "Setup details", Content = SettingsLayout.Inset(setupDetails) },
            SettingsLayout.Actions(plan, remove), SettingsLayout.Actions(deleteDownload)));

        var actions = new List<Control>
        {
            installed, inventoryNote,
            SettingsLayout.Row(SettingsLayout.Caption("Local engine", engineStatus), checkEngine),
            SettingsLayout.Actions(browseModels, useExisting), catalogue, existingFiles
        };
        Content = SettingsLayout.Stack([.. actions]);
        checkEngine.Click += async (_, _) => await CheckEngineAsync();

        browseModels.Click += (_, _) =>
        {
            catalogue.Visible = !catalogue.Visible;
            if (catalogue.Visible) existingFiles.Visible = false;
        };
        useExisting.Click += (_, _) =>
        {
            existingFiles.Visible = !existingFiles.Visible;
            if (existingFiles.Visible)
            {
                catalogue.Visible = false;
                browse.Focus();
            }
        };
        changeLocation.Click += (_, _) =>
        {
            // A running download writes into the folder it was given; the
            // root can only move while no download is in flight.
            if (ModelDownloadService.Instance.Current is not null) return;
            using var dialog = new SelectFolderDialog { Title = "Choose the download folder" };
            if (dialog.ShowDialog(this) != DialogResult.Ok || !Path.IsPathFullyQualified(dialog.Directory)) return;
            downloadRoot = dialog.Directory;
            settings?.SetString(DownloadFolderKey, downloadRoot);
            ShowDownloadFolder();
        };
        deleteDownload.Click += async (_, _) => await DeleteDownloadedFilesAsync();
        folders.SelectedIndexChanged += (_, _) => ShowSelection();
        refresh.Click += async (_, _) => await RunAsync(() => RefreshAsync());
        browse.Click += async (_, _) =>
        {
            using var dialog = new SelectFolderDialog { Title = "Choose the model’s folder" };
            if (dialog.ShowDialog(this) != DialogResult.Ok) return;
            await RunAsync(async () =>
            {
                var report = await library.InspectAsync(dialog.Directory, lifetime);
                lifetime.ThrowIfCancellationRequested();
                if (!report.Candidate) { details.Text = report.Message; return; }
                await library.AddAsync(report.Directory, lifetime);
                // Verify the linked folder against its reviewed manifest and
                // register it with the running engine (expansion plan A2).
                // Gated components read their digest live with the saved token.
                // A failure keeps the library entry; the user can retry.
                // No ConfigureAwait(false) here: Eto's synchronization context
                // marshal continuations back to the UI thread for details.Text.
                string statusMessage;
                try
                {
                    var registered = await installer.VerifyAndRegisterAsync(report.Directory, lifetime,
                        ConnectionSettings.HuggingFaceToken);
                    await LocalEngineHost.RefreshAsync(() => CaptureCoordinator.HasActiveLocalOperations, lifetime);
                    statusMessage = "Files verified and registered. " + registered.ModelId +
                        " is ready for the local engine check before rendering.";
                }
                catch (ProviderException failure)
                {
                    statusMessage = "Folder added, but verification failed: " + failure.Message +
                        " Fix the files or save a Hugging Face token, then choose the folder again.";
                }
                await RefreshAsync(report.Id);
                // Set the status after RefreshAsync: ShowSelection overwrites
                // details.Text with the folder summary.
                details.Text = statusMessage;
            });
        };
        plan.Click += async (_, _) =>
        {
            if (Selected is not { } selected) return;
            await RunAsync(async () =>
            {
                var report = await library.PlanAsync(selected.Id, lifetime);
                lifetime.ThrowIfCancellationRequested();
                details.Text = report.State == "connectionCheckNeeded" ? "Files verified. Check the local engine before rendering." : report.Message;
                setupDetails.Text = selected.Directory + "\n\n" +
                    string.Join("\n\n", report.Steps.Select(step => step.Name + ": " + step.Message)) +
                    (report.PreparationFreeBytes is { } free ? "\n\nManaged-copy volume: " +
                        (free / (double)(1L << 30)).ToString("0.#") + " GiB free; preparation needs at least " +
                        (report.MinimumPreparationFreeBytes / (double)(1L << 30)).ToString("0.#") + " GiB." : "");
            });
        };
        remove.Click += async (_, _) =>
        {
            if (Selected is not { Configured: false } selected) return;
            await RunAsync(async () =>
            {
                // Forget location removes the library entry and any engine
                // registration for this folder, so another copy of the same
                // model can be registered (expansion plan A2). Model files
                // are never deleted.
                await library.RemoveAsync(selected.Id, lifetime);
                await installer.ForgetDirectoryAsync(selected.Directory, lifetime);
                await LocalEngineHost.RefreshAsync(() => CaptureCoordinator.HasActiveLocalOperations, lifetime);
                await RefreshAsync();
            });
        };
        Load += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            await RunAsync(() => RefreshAsync());
        };
        ShowSelection();
    }

    private LocalModelFolder? Selected => folders.SelectedIndex >= 0 && folders.SelectedIndex < models.Count ? models[folders.SelectedIndex] : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ConnectionSettings.Changed -= CoordinatorChanged;
            ModelDownloadService.Instance.Changed -= DownloadChanged;
            if (coordinator is { } session)
                session.Changed -= CoordinatorChanged;
        }
        base.Dispose(disposing);
    }

    // Settings never owns a download; it draws the one the session runs —
    // whether started from this window or by one that already closed.
    private void DownloadChanged(object? sender, EventArgs e)
    {
        if (lifetime.IsCancellationRequested) return;
        RenderDownload();
    }

    // Applies the session download to whatever rows exist right now: the
    // bar and Cancel button land on the package's row, the row set grey
    // out, and a completed outcome refreshes the catalogue. Also called
    // after the catalogue is rebuilt, so a window opened mid-download
    // attaches to it.
    private void RenderDownload()
    {
        var download = ModelDownloadService.Instance.Current;
        if (download is null)
        {
            var finished = ModelDownloadService.Instance.TakeOutcome();
            if (finished is { } done)
            {
                // The finished row needs its Installed state and the outcome's
                // sentence; busy state is the owning RunAsync's, not an event's
                // to flip while it runs, and an idle outcome needs no refresh.
                _ = RunAsync(() => RefreshAsync());
                ShowInstallStatus(done.Message, done.PackageId);
            }
            return;
        }
        ApplyAvailability();
        foreach (var row in installButtons)
        {
            bool enabled = row.Key == download.PackageId;
            if (row.Value.Enabled != enabled)
                row.Value.Enabled = enabled;
        }
        if (installBars.GetValueOrDefault(download.PackageId) is { } bar)
        {
            bar.Value = download.Thousandths;
            bar.Visible = true;
        }
        if (installButtons.GetValueOrDefault(download.PackageId) is { } rowButton)
            rowButton.Text = download.StatusLine.StartsWith("Stopping", StringComparison.Ordinal) ? "Stopping…" : "Cancel download";
        ShowInstallStatus(download.StatusLine, download.PackageId);
    }

    private void CoordinatorChanged(object? sender, EventArgs e)
    {
        if (lifetime.IsCancellationRequested)
            return;
        bool hadToken = tokenReady;
        RefreshInstalled();
        ApplyAvailability();
        RefreshTokenRow();
        // The catalogue is rebuilt only when the token's presence changed:
        // its Download buttons unlock for gated packages exactly at that
        // moment, and rows built moments ago stay as they were otherwise.
        if (tokenReady != hadToken)
            _ = RunAsync(() => RefreshAsync());
    }

    private void RefreshTokenRow()
    {
        tokenReady = ConnectionSettings.HuggingFaceIsReady;
        tokenStatus.Text = tokenReady ? "Token saved" : "No token saved";
        SettingsLayout.ConnectionStatus(tokenStatus, tokenReady);
        forgetToken.Visible = tokenReady;
        if (tokenEntry.Text.Length != 0)
            tokenEntry.Text = "";
    }

    private void RefreshInstalled()
    {
        var rows = new List<(string Name, string Status, bool Connected)>();
        var readyModels = coordinator?.ManagedModels ?? [];
        var readyProfiles = readyModels.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var model in readyModels)
        {
            var entry = ModelCatalogue.Choices.FirstOrDefault(choice => choice.EngineProfileId == model.Id);
            rows.Add((entry?.Name ?? model.DisplayName, "Ready to render", true));
        }
        var managed = managedDestinations.ToHashSet(StringComparer.Ordinal);
        foreach (var model in models)
        {
            var profile = ModelCatalogue.Choices.FirstOrDefault(choice => choice.DownloadPackageId is { } packageId && installedDestinations.GetValueOrDefault(packageId) == model.Directory)?.EngineProfileId;
            if (profile is not null && readyProfiles.Contains(profile)) continue;
            rows.Add((model.Name, managed.Contains(model.Directory) ? "Installed" : "Existing files linked", false));
        }
        foreach (var (packageId, name) in downloadedNames)
        {
            string? destination = installedDestinations.GetValueOrDefault(packageId);
            if (destination is not null && models.Any(model => model.Directory == destination)) continue;
            var profile = ModelCatalogue.Choices.FirstOrDefault(entry => entry.DownloadPackageId == packageId)?.EngineProfileId;
            if (profile is not null && readyProfiles.Contains(profile)) continue;
            rows.Add((name, "Installed", false));
        }
        if (!installedRows.SequenceEqual(rows))
        {
            installedRows = [.. rows];
            var captions = installedRows.Select(row =>
            {
                var status = SettingsLayout.Secondary(row.Status);
                SettingsLayout.ConnectionStatus(status, row.Connected);
                return (Control)SettingsLayout.Caption(row.Name, status);
            });
            var previous = installed.Content;
            installed.Content = SettingsLayout.Stack([.. captions]);
            installed.Visible = installedRows.Length != 0;
            previous?.Dispose();
        }
        RefreshEngineStatus();
        string inventory = installedRows.Length != 0
            ? ""
            : inventoryRead ? "No models installed" : "Checking installed models…";
        if (inventoryNote.Text != inventory) inventoryNote.Text = inventory;
        inventoryNote.Visible = inventoryNote.Text.Length != 0;
    }

    private void RefreshEngineStatus()
    {
        int ready = coordinator?.ManagedModels.Count ?? 0;
        bool running = ready != 0;
        bool checking = engineBusy || coordinator?.IsConnecting == true;
        engineStatus.Text = checking ? "Checking model files…"
            : engineError ?? (coordinator is null ? "Open a Rhino document to use local models."
                : running ? ready == 1 ? "1 model ready" : $"{ready} models ready" : "Starts when a local model is selected.");
        SettingsLayout.ConnectionStatus(engineStatus, running && !checking && engineError is null);
        checkEngine.Text = checking ? "Checking…" : "Check engine";
        checkEngine.Enabled = coordinator is not null && !checking;
    }

    private async Task CheckEngineAsync()
    {
        if (engineBusy || lifetime.IsCancellationRequested || coordinator is null) return;
        engineBusy = true;
        engineError = null;
        RefreshEngineStatus();
        try { await coordinator.CheckLocalEngineAsync(); }
        catch (Exception ex) when (ex is ProviderException or InvalidOperationException) { engineError = ex.Message; }
        catch (OperationCanceledException) { engineError = "Engine startup timed out. Verify the model files and try again."; }
        catch (IOException) { engineError = "The local engine could not read its files. Check the installation and try again."; }
        finally
        {
            engineBusy = false;
            if (!lifetime.IsCancellationRequested)
                RefreshEngineStatus();
        }
    }

    private void ShowDownloadFolder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        locationLabel.Text = !OperatingSystem.IsWindows() && home.Length != 0 && downloadRoot.StartsWith(home + "/", StringComparison.Ordinal)
            ? "~" + downloadRoot[home.Length..]
            : downloadRoot;
        locationLabel.ToolTip = downloadRoot;
    }

    private async Task RefreshAsync(string? selected = null)
    {
        await RefreshDownloadsAsync();
        var updated = await library.ListAsync(lifetime);
        lifetime.ThrowIfCancellationRequested();
        inventoryRead = true;
        models = updated;
        RefreshInstalled();
        folders.Items.Clear();
        foreach (var model in models)
            folders.Items.Add(new ListItem { Text = model.Name });
        folders.Visible = models.Count != 0;
        folders.SelectedIndex = selected is null ? (models.Count == 0 ? -1 : 0) : models.ToList().FindIndex(model => model.Id == selected);
        if (models.Count == 0) details.Text = "No model folders saved.";
        PanelTrace.Write($"settings: refreshed catalogue rows={installButtons.Count} installs={installedDestinations.Count} library={models.Count}");
        ShowSelection();
    }

    private void ShowSelection()
    {
        plan.Visible = Selected is not null;
        remove.Visible = Selected is { Configured: false };
        deleteDownload.Visible = Selected is { } folder && managedDestinations.Contains(folder.Directory);
        ApplyAvailability();
        if (Selected is not { } model) { setupDetails.Text = ""; return; }
        details.Text = model.FileCount + " files · " + ModelDownloadService.BytesDisplay(model.Bytes) + "\n" +
            (model.Configured && model.Readiness == "ready" ? "Files verified. Check the local engine before rendering." : "Setup needed.");
        setupDetails.Text = model.Directory + "\n\n" + (model.ReadinessMessage ?? model.Message);
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        SetBusy(true);
        details.Text = "Checking model folders…";
        try { await work(); }
        catch (ProviderException ex) { if (!lifetime.IsCancellationRequested) ReportFolderError(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { if (!lifetime.IsCancellationRequested) ReportFolderError("Could not read the model files. Check the folder or local engine setup."); }
        catch (OperationCanceledException)
        { if (!lifetime.IsCancellationRequested) ReportFolderError("The folder check timed out. Choose a folder on an available drive."); }
        finally { if (!lifetime.IsCancellationRequested) SetBusy(false); }
    }

    private void ReportFolderError(string message)
    {
        details.Text = message;
        if (!inventoryRead)
        {
            inventoryNote.Text = "Could not check installed models.";
            inventoryNote.Visible = true;
        }
    }

    private async Task RefreshDownloadsAsync()
    {
        IReadOnlyList<ReviewedModelPackage> packages;
        try
        {
            packages = await installer.ListPackagesAsync(lifetime);
            var records = await installer.InstallsAsync(lifetime);
            lifetime.ThrowIfCancellationRequested();
            managedDestinations.Clear();
            installedDestinations.Clear();
            missingPackages.Clear();
            downloadedNames.Clear();
            foreach (var record in records)
            {
                if (!record.FolderExists())
                {
                    missingPackages.Add(record.Id);
                    continue;
                }
                managedDestinations.Add(record.Destination);
                installedDestinations[record.Id] = record.Destination;
                downloadedNames[record.Id] = ModelCatalogue.Choices.FirstOrDefault(entry => entry.DownloadPackageId == record.Id)?.Name
                    ?? packages.FirstOrDefault(package => package.Id == record.Id)?.Display
                    ?? "Local model";
            }
        }
        catch (ProviderException failure)
        {
            PanelTrace.Write($"settings: download check refused {failure.Code}: {failure.Message}");
            ShowCatalogueNotice(failure.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            PanelTrace.Write($"settings: download check failed {ex.GetType().Name}: {ex.Message}");
            ShowCatalogueNotice("Could not read the model catalogue. Check the local engine setup and try again.");
            return;
        }
        if (packages.Count == 0)
        {
            ShowCatalogueNotice("No models are available for download right now.");
            return;
        }
        installStatus.Clear();
        var rows = new List<Control>();
        var packagesById = packages.ToDictionary(package => package.Id);
        foreach (var id in PrimaryCatalogueIds)
        {
            var entry = ModelCatalogue.Choices.FirstOrDefault(item => item.Id == id);
            if (entry is null) continue;
            if (entry.DownloadPackageId is { } packageId && packagesById.TryGetValue(packageId, out var package))
                rows.Add(PackageRow(package, entry));
            else if (entry.PublisherUrl is not null)
            {
                if (rows.Count != 0) rows.Add(SettingsLayout.Rule());
                rows.Add(GatedRow(entry));
            }
        }
        ReplaceCatalogue(SettingsLayout.Stack([.. rows]));
        // The More tab carries the same honesty: a reviewed package downloads
        // in place with its size and licence links; only a card without one
        // keeps the publisher gate.
        var more = new List<Control>();
        foreach (var id in MoreCatalogueIds)
        {
            if (ModelCatalogue.Choices.FirstOrDefault(entry => entry.Id == id) is not { } entry)
                continue;
            if (entry.DownloadPackageId is { } packageId && packagesById.TryGetValue(packageId, out var package))
            {
                if (more.Count != 0) more.Add(SettingsLayout.Rule());
                more.Add(PackageRow(package, entry));
            }
            else if (entry.PublisherUrl is not null)
            {
                if (more.Count != 0) more.Add(SettingsLayout.Rule());
                more.Add(GatedRow(entry));
            }
        }
        moreModels.Content = SettingsLayout.Stack([.. more]);
        // Fresh rows start neutral; the session download, if one runs,
        // paints its bar and Cancel button back onto them.
        RenderDownload();
    }

    private Control PackageRow(ReviewedModelPackage package, ModelCatalogueEntry? entry)
    {
        string? destination = installedDestinations.GetValueOrDefault(package.Id);
        string size = ModelDownloadService.BytesDisplay(package.TotalBytes);
        string availability = missingPackages.Contains(package.Id) && destination is null ? "Files missing · " + size : size;
        // A gated package needs the user's publisher token; acceptance of the
        // licence itself stays on the publisher's page (ADR 0032).
        bool gated = package.RequiresToken && !ConnectionSettings.HuggingFaceIsReady;
        var download = new Button
        {
            Text = destination is null ? gated ? "Needs token" : "Download" : "Delete…",
            Enabled = destination is null ? !gated : !DeleteBlocked
        };
        download.Click += async (_, _) =>
        {
            if (destination is null)
                await InstallAsync(package);
            else
                await DeletePackageFilesAsync(package, destination);
        };
        var progress = VisoLoomPanel.CreateLabel("");
        progress.Visible = false;
        installStatus[package.Id] = progress;
        // The bar and the row button live per package: the first progress
        // line lands within a second of the click and the button states
        // the row's own situation ("Downloading…"), so nothing looks dead.
        var bar = new ProgressBar { Visible = false, MinValue = 0, MaxValue = 1000 };
        installBars[package.Id] = bar;
        installButtons[package.Id] = download;
        var detail = new List<string> { package.Purpose };
        if (entry is not null)
        {
            detail.Add(entry.Hardware);
            detail.Add(entry.Storage);
        }
        var name = VisoLoomPanel.CreateLabel(entry?.Name ?? package.Display, bold: true);
        name.ToolTip = string.Join("\n", detail);
        var rowText = new List<Control> { name, SettingsLayout.Secondary(entry?.Fit ?? availability) };
        if (entry?.WeightsNote is { } note)
            rowText.Add(SettingsLayout.Secondary(note));
        else if (package.Terms.Length != 0)
            rowText.Add(SettingsLayout.Secondary("Licence · " + package.Terms));
        if (destination is not null)
            rowText.Add(SettingsLayout.Secondary(destination));
        if (destination is null && package.RequiresToken && ConnectionSettings.HuggingFaceIsReady)
            rowText.Add(SettingsLayout.Secondary("Gated files · uses the saved token; the licence stays between you and the publisher."));
        else if (destination is null && gated)
            rowText.Add(SettingsLayout.Secondary("Gated files · save a Hugging Face token below to download."));
        // Licensed downloads keep the publisher and licence links on the row;
        // terms stay the publisher's to review even after the download exists.
        var licenceLinks = new List<Control>();
        if (entry?.PublisherUrl is { } publisher)
        {
            var publisherLink = new LinkButton { Text = "Publisher weights", ToolTip = publisher };
            publisherLink.Click += (_, _) => OpenWeb(publisher);
            licenceLinks.Add(publisherLink);
        }
        if (entry?.LicenceUrl is { } licence)
        {
            var licenceLink = new LinkButton { Text = "Licence terms", ToolTip = licence };
            licenceLink.Click += (_, _) => OpenWeb(licence);
            licenceLinks.Add(licenceLink);
        }
        var row = SettingsLayout.Stack(
            SettingsLayout.Row(SettingsLayout.Stack([.. rowText]), download),
            progress,
            bar);
        if (licenceLinks.Count != 0)
            row.Items.Add(SettingsLayout.Actions([.. licenceLinks]));
        return row;
    }

    // A primary card without a reviewed package falls back to its publisher
    // card — the package list is unavailable, the reference stays honest.
    private Control? CatalogueRow(string id)
    {
        var entry = ModelCatalogue.Choices.FirstOrDefault(item => item.Id == id);
        return entry is null || entry.DownloadPackageId is not null ? null : GatedRow(entry);
    }

    private Control GatedRow(ModelCatalogueEntry entry)
    {
        var weights = new Button { Text = "Get weights…" };
        var panel = new Panel { Visible = openGates.Contains(entry.Id) };
        var gateLines = new List<Control>();
        if (entry.PublisherUrl is { } publisher)
        {
            var publisherLink = new LinkButton { Text = "Publisher weights", ToolTip = publisher };
            publisherLink.Click += (_, _) => OpenWeb(publisher);
            gateLines.Add(publisherLink);
        }
        if (entry.LicenceUrl is { } licence)
        {
            var licenceLink = new LinkButton { Text = "Licence terms", ToolTip = licence };
            licenceLink.Click += (_, _) => OpenWeb(licence);
            gateLines.Add(licenceLink);
        }
        var useExisting = new Button { Text = "Use existing files…" };
        useExisting.Click += (_, _) =>
        {
            catalogue.Visible = false;
            existingFiles.Visible = true;
            browse.Focus();
        };
        gateLines.Add(SettingsLayout.Actions(useExisting));
        panel.Content = SettingsLayout.Inset(SettingsLayout.Stack([.. gateLines]));
        weights.Click += (_, _) =>
        {
            panel.Visible = !panel.Visible;
            if (panel.Visible) openGates.Add(entry.Id); else openGates.Remove(entry.Id);
        };
        var name = VisoLoomPanel.CreateLabel(entry.Name, bold: true);
        name.ToolTip = entry.Strengths + "\n" + entry.Hardware + "\n" + entry.Storage + "\n" + entry.Setup;
        var rowText = new List<Control> { name };
        if (entry.Fit is { } fit)
            rowText.Add(SettingsLayout.Secondary(fit));
        if (entry.WeightsNote is { } note)
            rowText.Add(SettingsLayout.Secondary(note));
        return SettingsLayout.Stack(
            SettingsLayout.Row(SettingsLayout.Stack([.. rowText]), weights),
            panel);
    }

    private static void OpenWeb(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }


    private void ShowCatalogueNotice(string message)
    {
        if (lifetime.IsCancellationRequested) return;
        var rows = new List<Control> { VisoLoomPanel.CreateLabel(message) };
        rows.AddRange(PrimaryCatalogueIds.Select(CatalogueRow).OfType<Control>());
        ReplaceCatalogue(SettingsLayout.Stack([.. rows]));
    }

    private void ReplaceCatalogue(Control content)
    {
        var previous = catalogueRows.Content;
        catalogueRows.Content = content;
        previous?.Dispose();
    }

    private async Task InstallAsync(ReviewedModelPackage package)
    {
        // One download at a time: the downloading row's own button is the
        // cancel control, other rows grey out, and the session service runs
        // the transfer — closing Settings never stops it.
        if (lifetime.IsCancellationRequested) return;
        var service = ModelDownloadService.Instance;
        if (service.Current is { } active)
        {
            if (active.PackageId == package.Id)
                service.Cancel(package.Id);
            return;
        }
        string destination = Path.Combine(downloadRoot, package.Id);
        SetBusy(true);
        try
        {
            var check = await installer.PlanAsync(package.Id, destination, lifetime);
            lifetime.ThrowIfCancellationRequested();
            if (!check.Ready)
            {
                ShowInstallStatus(check.Reason, package.Id);
                return;
            }
            if (MessageBox.Show(ParentWindow, "Download " + ModelDownloadService.BytesDisplay(check.TotalBytes) + " to\n" + destination +
                "\n\nAvailable space: " + ModelDownloadService.BytesDisplay(check.FreeBytes),
                "Download model", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            // From here the download belongs to the session: progress and
            // the outcome arrive through DownloadChanged, so the row stays
            // live even after this window closes.
            service.Start(package, destination);
        }
        catch (ProviderException ex) { if (!lifetime.IsCancellationRequested) ShowInstallStatus(ex.Message, package.Id); }
        catch (OperationCanceledException) { if (!lifetime.IsCancellationRequested) ShowInstallStatus("Download stopped.", package.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException)
        { if (!lifetime.IsCancellationRequested) ShowInstallStatus("Could not start the download. Check the folder and try again.", package.Id); }
        finally
        {
            // The start's own span ends here; the download's file locks are
            // computed availability, not a lingering busy switch.
            if (!lifetime.IsCancellationRequested)
                SetBusy(false);
        }
    }

    private void ShowInstallStatus(string message, string? packageId = null)
    {
        var label = packageId is null ? installDetails : installStatus.GetValueOrDefault(packageId) ?? installDetails;
        label.Text = message;
        label.Visible = message.Length != 0;
    }

    internal static bool DeleteFilesBlocked(bool busy, bool downloadActive, bool localOperationActive, bool coordinatorBusy) =>
        busy || downloadActive || localOperationActive || coordinatorBusy;

    // A catalogue row's own files leave the same way linked files do: an
    // explicit confirmation, the installer's uninstall (staged receipts and
    // all), and never while a download or a render owns the machine.
    private async Task DeletePackageFilesAsync(ReviewedModelPackage package, string destination)
    {
        if (DeleteBlocked || !managedDestinations.Contains(destination))
            return;
        var confirmation = MessageBox.Show(ParentWindow,
            "Delete these downloaded files?\n" + destination +
            "\n\nThe local engine stops offering this model until it is downloaded again.",
            "Delete downloaded files", MessageBoxButtons.YesNo);
        if (confirmation != DialogResult.Yes || DeleteBlocked) return;
        await RunAsync(async () =>
        {
            // Look up the receipt before uninstall removes the ledger entry,
            // then deregister from the engine configuration (expansion plan A2).
            string? receipt = (await installer.InstallsAsync(lifetime))
                .FirstOrDefault(entry => entry.Destination == destination)?.Receipt;
            if (FilesBusy)
            {
                ShowInstallStatus("Wait for the active local render or download to finish.", package.Id);
                return;
            }
            await installer.UninstallAsync(destination, lifetime);
            if (receipt is not null)
            {
                await installer.UnregisterAsync(receipt, lifetime);
                await LocalEngineHost.RefreshAsync(() => CaptureCoordinator.HasActiveLocalOperations, lifetime);
            }
            await RefreshAsync();
            ShowInstallStatus("Downloaded files deleted.", package.Id);
        });
    }

    private async Task DeleteDownloadedFilesAsync()
    {
        // The running download's staged files are the installer's to remove;
        // deleting anything while a download or local render is active stays refused.
        if (DeleteBlocked || Selected is not { } folder || !managedDestinations.Contains(folder.Directory)) return;
        var confirmation = MessageBox.Show(ParentWindow,
            "Delete these downloaded files?\n" + folder.Directory +
            "\n\nOther programs using these files lose access. This also forgets the location in VisoLoom.",
            "Delete downloaded files", MessageBoxButtons.YesNo);
        if (confirmation != DialogResult.Yes || DeleteBlocked) return;
        await RunAsync(async () =>
        {
            string? receipt = (await installer.InstallsAsync(lifetime))
                .FirstOrDefault(entry => entry.Destination == folder.Directory)?.Receipt;
            if (FilesBusy)
            {
                details.Text = "Wait for the active local render or download to finish.";
                return;
            }
            await installer.UninstallAsync(folder.Directory, lifetime);
            if (receipt is not null)
            {
                await installer.UnregisterAsync(receipt, lifetime);
                await LocalEngineHost.RefreshAsync(() => CaptureCoordinator.HasActiveLocalOperations, lifetime);
            }
            await library.RemoveAsync(folder.Id, lifetime);
            await RefreshAsync();
            details.Text = "Downloaded files deleted.";
        });
    }

    private void SetBusy(bool working)
    {
        // A refresh in flight is this surface's own short work: it greys the
        // actions briefly. A running download is session state (ADR 0033) and
        // never greys the browsing surface — reopening Settings mid-download
        // keeps both sections clickable while the bytes stream.
        if (busy == working) return;
        busy = working;
        ApplyAvailability();
    }

    // Everything the two sections can do, computed from the surface's own
    // state: viewing always works, and only the actions whose files a
    // running download owns stay off. The catalogue rows pair with this:
    // the downloading row's own button is the cancel control and the other
    // rows grey out individually in RenderDownload.
    private void ApplyAvailability()
    {
        bool downloading = ModelDownloadService.Instance.Current is not null;
        // Download ticks re-run this: an enable flip repaints only on change.
        void Enable(Control control, bool enabled)
        {
            if (control.Enabled != enabled)
                control.Enabled = enabled;
        }
        Enable(browseModels, true);
        Enable(useExisting, true);
        Enable(browse, !busy);
        Enable(refresh, !busy);
        Enable(folders, !busy);
        Enable(plan, !busy);
        Enable(changeLocation, !busy && !downloading);
        Enable(remove, !busy && !downloading && Selected is { Configured: false });
        Enable(deleteDownload, !DeleteBlocked && Selected is { } folder && managedDestinations.Contains(folder.Directory));
        foreach (var button in installButtons.Values.Where(button => button.Text == "Delete…"))
            Enable(button, !DeleteBlocked);
    }

    private static string DefaultDownloadRoot() => LocalModelInstaller.DefaultDownloadRoot();
}
