using Eto.Drawing;
using Eto.Forms;
using Rhino;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal static class ProjectRenderManagement
{
    private sealed record RenderFile(ProjectRenderRow Row, long Bytes)
    {
        public string Title => $"{Row.ViewName} · {Row.CompletedAt.ToLocalTime():g} · " +
            (Bytes == 0 ? "File unavailable" : FormatSize(Bytes)) + (Row.Temporary ? " · Temporary" : "");
    }

    public static string OpenFolder(string? folder)
    {
        if (!Directory.Exists(folder)) return "The render folder isn’t available yet.";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder!) { UseShellExecute = true });
            return "";
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { return "Couldn’t open the render folder."; }
    }

    public static string? FolderFor(ProjectRenderRow? row, RhinoDoc? document)
    {
        if (row is not null && File.Exists(row.ImagePath))
        {
            string? parent = Path.GetDirectoryName(row.ImagePath);
            return RenderComparisonStore.ForBundle(row.ImagePath, row.ResultId) is null ? parent : Path.GetDirectoryName(parent);
        }
        return ProjectImageStorage.Destination(document)?.Folder ?? (row?.Temporary == true ? ProjectImageStorage.TemporaryFolder : null);
    }

    public static void Show(Control owner, RhinoDoc document)
    {
        var session = CaptureCoordinator.ForDocument(document.RuntimeSerialNumber);
        using var dialog = new Dialog { Title = "Project renders", ClientSize = new Size(500, 370), Resizable = true };
        var list = new ListBox();
        var usage = VisoLoomPanel.CreateLabel("");
        var path = SettingsLayout.Secondary("");
        var status = VisoLoomPanel.CreateLabel("");
        var keep = new Button { Text = "Keep temporary renders…" };
        var open = new Button { Text = "Open render folder" };
        var remove = new Button { Text = "Remove…" };
        var close = new Button { Text = "Done" };
        var layout = new DynamicLayout { Padding = 12, Spacing = new Size(6, 7) };
        layout.AddRow(usage);
        layout.Add(list, xscale: true, yscale: true);
        layout.AddRow(path);
        layout.AddRow(status);
        layout.AddRow(SettingsLayout.Actions(open, keep));
        layout.AddRow(SettingsLayout.Row(remove, close));
        dialog.Content = layout;
        dialog.AbortButton = close;
        close.Click += (_, _) => dialog.Close();
        RenderFile[] files = [];
        bool busy = false, closed = false;
        dialog.Closed += (_, _) => closed = true;
        list.SelectedIndexChanged += (_, _) => Present();
        dialog.Shown += async (_, _) => await Refresh();
        open.Click += (_, _) => status.Text = OpenFolder(FolderFor(Selected()?.Row, document));
        keep.Click += async (_, _) =>
        {
            if (busy || ProjectImageStorage.Destination(document) is not { } destination) return;
            int expected = files.Count(item => item.Row.Temporary && item.Bytes != 0);
            if (MessageBox.Show(dialog, $"Keep {expected} temporary render(s) in this folder?\n\n{destination.Folder}",
                "Keep project renders", MessageBoxButtons.YesNo, MessageBoxType.Question) != DialogResult.Yes) return;
            busy = true;
            Present();
            try
            {
                int count = await session.KeepTemporaryRendersAsync(document);
                if (!closed) status.Text = count == 0 ? "The temporary renders could not be moved." :
                    $"Kept {count} of {expected}. Save the Rhino file to update its render links.";
            }
            finally { busy = false; if (!closed) await Refresh(); }
        };
        remove.Click += async (_, _) =>
        {
            if (busy || document.IsReadOnly || Selected() is not { } item) return;
            var bundle = RenderComparisonStore.ForBundle(item.Row.ImagePath, item.Row.ResultId);
            bool deleteFiles = bundle is not null && item.Bytes > 0;
            string message = deleteFiles
                ? $"Permanently delete this render and its source image, and remove its project entry?\n\n{item.Row.ImagePath}"
                : "Remove this render from the project history? Files on disk will be kept.";
            if (MessageBox.Show(dialog, message, "Remove render", MessageBoxButtons.YesNo, MessageBoxType.Warning) != DialogResult.Yes)
                return;
            busy = true;
            Present();
            try
            {
                if (deleteFiles && !await Task.Run(() => bundle!.RemoveBundle(item.Row.ResultId)))
                {
                    if (!closed) status.Text = "The render folder could not be removed. Check its files in Finder or Explorer.";
                    return;
                }
                session.RemoveRender(document, item.Row.ResultId);
            }
            finally { busy = false; if (!closed) await Refresh(); }
        };
        dialog.ShowModal(owner);

        RenderFile? Selected() => list.SelectedIndex is var index && index >= 0 && index < files.Length ? files[index] : null;

        void Present()
        {
            var selected = Selected()?.Row;
            path.Text = selected?.ImagePath ?? ProjectImageStorage.Destination(document)?.Folder ?? "";
            keep.Visible = files.Any(item => item.Row.Temporary);
            keep.Enabled = !busy && ProjectImageStorage.Destination(document) is not null && files.Any(item => item.Row.Temporary && item.Bytes != 0);
            open.Enabled = FolderFor(selected, document) is { } folder && Directory.Exists(folder);
            remove.Enabled = !busy && selected is not null && !document.IsReadOnly;
        }

        async Task Refresh()
        {
            busy = true;
            Present();
            var rows = session.ProjectRenders.ToArray();
            var updated = await Task.Run(() => rows.Select(row => new RenderFile(row, BytesFor(row))).ToArray());
            if (closed) return;
            files = updated;
            usage.Text = $"{files.Length:N0} render(s) · {FormatSize(files.Sum(file => file.Bytes))} on disk";
            list.Items.Clear();
            foreach (var file in files) list.Items.Add(file.Title);
            busy = false;
            Present();
        }
    }

    private static long BytesFor(ProjectRenderRow row)
    {
        try
        {
            if (RenderComparisonStore.ForBundle(row.ImagePath, row.ResultId) is { } bundle) return bundle.BundleSize(row.ResultId);
            return File.Exists(row.ImagePath) ? new FileInfo(row.ImagePath).Length : 0;
        }
        catch (Exception ex) when (ProjectImageStorage.StorageFailure(ex)) { return 0; }
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024d * 1024):0.#} MiB" : $"{bytes / 1024d:0.#} KiB";
}
