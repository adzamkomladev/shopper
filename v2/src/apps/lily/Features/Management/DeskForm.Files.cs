using System.Security.Cryptography;
using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Management;

/// <summary>
/// Files named by their full path: a workbook to import, or the PDFs of a business verification. A file is read once, when the
/// form is checked, and is never shown. What was read is what is sent, even if the file changes on disk afterwards.
/// </summary>
public sealed partial class DeskForm
{
    private const int LargestWorkbook = 1024 * 1024;
    private const string WorkbookPrefix = "data:application/vnd.openxmlformats-officedocument.spreadsheetml.sheet;base64,";

    /// <summary>Files are read while the boxes are being filled in. Neither the last look nor an agreed check reads them again.</summary>
    private bool Reading => !Reviewing && _plan is null;

    /// <summary>Reads the file a box names. The answer is what is wrong with it, or nothing when it is fine or is not a file.</summary>
    private string? Attach(DeskInput input)
    {
        var pdf = input.Field.Kind == "pdf";
        if (!Reading || (!pdf && input.Field.Kind != "spreadsheet"))
            return null;
        input.Bytes = null;
        var path = input.Value.Trim().Trim('"', '\'');
        // Rows pasted from Excel or a CSV file are never a single line ending in .xlsx.
        if (
            path.Length == 0
            || (!pdf && !(path.IndexOfAny(['\r', '\n']) < 0 && path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)))
        )
            return null;
        var what = pdf ? "PDF" : "workbook";
        if (!Path.IsPathFullyQualified(path))
            return $"Type the full path of the {what}, starting from the drive or the root folder.";
        var limit = pdf ? KybUpload.Limit : LargestWorkbook;
        byte[] bytes;
        try
        {
            using var file = File.OpenRead(path);
            var buffer = new byte[limit + 1];
            var read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read > limit)
                return pdf
                    ? "That PDF is larger than 5 MiB. Save a smaller copy."
                    : "That workbook is larger than 1 MiB. Remove extra sheets or pictures, or paste its rows instead.";
            bytes = buffer[..read];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return e switch
            {
                FileNotFoundException or DirectoryNotFoundException =>
                    $"That {what} was not found. Check the path and its spelling.",
                UnauthorizedAccessException => "Shopper may not open that. Choose a file, not a folder, that you can read.",
                _ => $"That {what} could not be read. Close it in other programs and try again.",
            };
        }
        if (!(pdf ? bytes.AsSpan().StartsWith("%PDF-"u8) : bytes.AsSpan().StartsWith("PK"u8)))
            return pdf
                ? "That file is not a PDF. Choose a PDF file."
                : "That file is not an Excel .xlsx workbook. Save it as .xlsx, or paste its rows.";
        input.Bytes = bytes;
        return null;
    }

    /// <summary>
    /// The request, with every file as the server wants it: a workbook inline, a PDF as the id of its upload. A PDF already
    /// uploaded is not uploaded again, so trying once more after a lost answer adds nothing new.
    /// </summary>
    private async Task<DeskEdit> ComposeAsync(string id, string version)
    {
        var values = new Dictionary<string, string>();
        foreach (var input in _inputs)
            values[input.Field.Key] =
                input.Bytes is not { } bytes ? input.Value
                : input.Field.Kind == "spreadsheet" ? WorkbookPrefix + Convert.ToBase64String(bytes)
                : await Uploaded(input, bytes);
        return new(section, action.Key, Guid.CreateVersion7(), id, version, values);
    }

    private async Task<string> Uploaded(DeskInput input, byte[] pdf)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(pdf));
        if (input.Uploaded is { } done && done.Hash == hash)
            return done.Id;
        try
        {
            var uploaded = (hash, (await client.UploadKybAsync(pdf, proof)).ToString());
            input.Uploaded = uploaded;
            return uploaded.Item2;
        }
        // The file store answers outside the shop's own protocol. Nothing has been submitted, so trying again is safe.
        catch (HttpRequestException failed)
        {
            throw new ServerUnreachable(
                $"“{input.Field.Label}” could not be sent. Check the connection and try again.",
                failed,
                sent: false
            );
        }
    }
}
