using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Management;

/// <summary>
/// Saving a finished archive on this computer. The server offers the task only for the owner's own, complete archives; what
/// is asked here is where the file goes. A file that is already there is never replaced, and a half-written one never stays.
/// </summary>
public sealed partial class ManagementPage
{
    private const string PathBox = "archive-path";

    private readonly TextEditor _path = new() { MaxLength = 1024 };
    private DeskRow? _archive;
    private string? _pathProblem;

    private bool Saving => _archive is not null;

    /// <summary>The server names this task; it is the only one that is a file on this computer instead of a form.</summary>
    private static bool IsDownload(DeskAction action) => action.Key == "download";

    [Command]
    private void Download(int at)
    {
        // The list may have been read again since this card was drawn.
        if (_view?.Rows is not { } rows || at >= rows.Count)
            return;
        (_archive, _done, _pathProblem, Problem) = (rows[at], null, null, null);
        _path.SetText("");
        Focus(PathBox);
    }

    [Command]
    private void PathEdited() => _pathProblem = null;

    [Command]
    private void CancelSave()
    {
        if (Busy)
            return;
        _archive = null;
        Focus(SearchBox);
    }

    private void SaveDialog()
    {
        using (Dialog().Width(540).Pad(24).Gap(16).OnDismiss(CancelSaveCommand))
        {
            DialogTitle("Download archive");
            Text(_archive?.Title ?? "").Bold().Wrap();
            Text("Type the full path of the new file. Shopper never replaces a file that is already there.").Muted().Wrap();
            using (Column().Disabled(Busy))
            using (Field("Save path", _pathProblem, "For example /home/ama/shop.shopper", id: PathBox))
                Entry(_path, PathBox, "/home/ama/shop.shopper").OnChange(PathEditedCommand).OnKey(Keys.Enter, SaveArchiveCommand);
            using (Row().Gap(12))
            {
                Button("Cancel", CancelSaveCommand, id: "archive-cancel").MinHeight(48).Disabled(Busy);
                Spacer();
                Button(Busy ? "Saving…" : "Save archive", SaveArchiveCommand, ButtonKind.Primary, id: "archive-save")
                    .MinHeight(48)
                    .Disabled(Busy);
            }
        }
    }

    [Command]
    private async void SaveArchive()
    {
        if (Busy || _archive is not { } row)
            return;
        var path = _path.Value.Trim().Trim('"', '\'');
        if ((_pathProblem = PathProblem(path)) is not null)
        {
            Focus(PathBox);
            return;
        }
        string? failed = null;
        await OnceAsync(async () =>
        {
            try
            {
                failed = await WriteNewAsync(path, await client.DownloadExportAsync(Guid.Parse(row.Id), proof));
            }
            catch (Exception closing) when (Gone(closing))
            {
                _closed = true;
            }
        });
        if (_closed)
            return;
        // A refusal or a lost connection is shown beside the box, with what was typed kept, so it can be sent again.
        _pathProblem = failed ?? (Refusal is null ? null : Problem);
        Problem = null;
        if (_pathProblem is not null)
        {
            Focus(PathBox);
            Invalidate();
            return;
        }
        _archive = null;
        _done = new DeskResult($"Archive saved to {path}.");
        Focus(SearchBox);
        Invalidate();
    }

    private static string? PathProblem(string path)
    {
        if (path.Length == 0)
            return "Type where to save the archive, for example /home/ama/shop.shopper.";
        if (!Path.IsPathFullyQualified(path))
            return "Type the full path, starting from the drive or the root folder.";
        if (Directory.Exists(path))
            return "That is a folder. Add a file name, such as shop.shopper.";
        if (File.Exists(path))
            return AlreadyThere;
        return Directory.Exists(Path.GetDirectoryName(path))
            ? null
            : "That folder was not found. Check the path and its spelling.";
    }

    private const string AlreadyThere = "That file already exists. Shopper never replaces a file. Choose another name.";

    /// <summary>Creates the file, private to this person on Linux, and keeps nothing of it when the write does not finish.</summary>
    private static async Task<string?> WriteNewAsync(string path, byte[] bytes)
    {
        var created = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(path, options);
            created = true;
            await file.WriteAsync(bytes);
            file.Flush(flushToDisk: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Only a file made here is removed. One that appeared meanwhile is somebody else's.
            if (created)
                DeleteQuietly(path);
            return e switch
            {
                _ when !created && File.Exists(path) => AlreadyThere,
                UnauthorizedAccessException => "Shopper may not save there. Choose a folder you can write to.",
                _ => "The archive could not be saved. Check that the disk has room, then try again.",
            };
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
