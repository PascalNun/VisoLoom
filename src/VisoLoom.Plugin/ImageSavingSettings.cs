using Eto.Forms;
using Rhino;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal static class ImageSavingSettings
{
    // An existing additional-copy choice now becomes the initial destination.
    public static string? OutputFolder
    {
        get
        {
            string? folder = VisoLoomPlugIn.Instance?.Settings.GetString("Images.OutputFolder", "");
            return string.IsNullOrWhiteSpace(folder) ? null : folder;
        }
    }

    public static Control CreateControl(RhinoDoc? document = null)
    {
        document ??= RhinoDoc.ActiveDoc;
        var doc = document;
        var destination = ProjectImageStorage.Destination(doc);
        return CreateControl(destination?.Folder, folder =>
        {
            if (doc is not null) ProjectImageStorage.ChooseFolder(doc, folder);
        }, ProjectImageStorage.TemporaryFolder, doc, destination?.Create == true);
    }

    internal static Control CreateControl(string? projectFolder, Action<string?> saveFolder, string? temporaryFolder = null,
        RhinoDoc? document = null, bool defaultSelected = false)
    {
        temporaryFolder ??= ProjectImageStorage.TemporaryFolder;
        var summary = SettingsLayout.Secondary("");
        var current = SettingsLayout.Secondary("");
        var status = VisoLoomPanel.CreateLabel("");
        status.Visible = false;
        var options = new Button { Text = "Options…" };
        var choose = new Button { Text = "Choose folder…" };
        var reset = new Button { Text = "Use default folder" };
        var open = new Button { Text = "Open render folder" };
        var manage = new Button { Text = "Manage renders…", Visible = document is not null };
        var oldRenders = new Button { Text = "Open earlier local renders", Visible = document is not null && Directory.Exists(RenderImageStore.DefaultFolder) };
        var fields = SettingsLayout.Inset(SettingsLayout.Stack(
            SettingsLayout.Caption("Project render folder", current),
            SettingsLayout.Actions(choose, reset),
            SettingsLayout.Actions(open, manage),
            SettingsLayout.Rule(),
            VisoLoomPanel.CreateLabel("Temporary renders", bold: true),
            SettingsLayout.Secondary("Renders for unsaved projects are kept here for 30 days."),
            SettingsLayout.Secondary(temporaryFolder),
            oldRenders, status));
        fields.Visible = false;
        var layout = SettingsLayout.Stack(SettingsLayout.Row(SettingsLayout.Caption("Image saving", summary), options), fields);
        options.Click += (_, _) => fields.Visible = !fields.Visible;
        choose.Click += (_, _) =>
        {
            using var picker = new SelectFolderDialog { Title = "Choose the project render folder" };
            if (picker.ShowDialog(layout) != DialogResult.Ok) return;
            if (!Path.IsPathFullyQualified(picker.Directory) || !Directory.Exists(picker.Directory))
            { SetStatus("Choose an available folder."); return; }
            saveFolder(picker.Directory);
            projectFolder = picker.Directory;
            defaultSelected = false;
            Refresh();
        };
        reset.Click += (_, _) =>
        {
            saveFolder(null);
            projectFolder = ProjectImageStorage.Destination(document)?.Folder;
            defaultSelected = true;
            Refresh();
        };
        open.Click += (_, _) => SetStatus(ProjectRenderManagement.OpenFolder(projectFolder ?? temporaryFolder));
        oldRenders.Click += (_, _) => SetStatus(ProjectRenderManagement.OpenFolder(RenderImageStore.DefaultFolder));
        manage.Click += (_, _) =>
        {
            if (document is not null) ProjectRenderManagement.Show(layout, document);
        };
        Refresh();
        return layout;

        void Refresh()
        {
            summary.Text = projectFolder is null ? "Temporary storage · 30 days" : "Saved in the project render folder";
            current.Text = projectFolder ?? "Save the Rhino project to choose a render folder.";
            bool editableProject = document is null || !document.IsReadOnly && ProjectRenderIndex.DirectoryFor(document.Path) is not null;
            choose.Enabled = editableProject;
            reset.Visible = editableProject && projectFolder is not null && !defaultSelected;
            SetStatus("");
        }

        void SetStatus(string message)
        {
            status.Text = message;
            status.Visible = message.Length != 0;
        }
    }
}
