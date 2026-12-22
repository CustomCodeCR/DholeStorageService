using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Dhole.Storage.Contracts.Files.Response;

namespace Dhole.Storage.Api.Services;

/// <summary>Creates inert previews; original files are never evaluated by an
/// Office application, nor sent to a public document conversion service.</summary>
public static class OperationsDocumentPreview
{
    public sealed record Preview(byte[] Content, string MimeType);
    private const int MaxTextLength = 200_000;
    private static readonly SemaphoreSlim ConversionGate = new(2, 2);

    public static async Task<Preview?> CreateAsync(DownloadFileDto document, CancellationToken ct)
    {
        await using var content = document.Content;
        if (document.SizeInBytes > 50L * 1024 * 1024) return null;
        try
        {
            var extension = Path.GetExtension(document.FileName).ToLowerInvariant();
            if (extension is ".docx" or ".xlsx")
            {
                using var archive = new ZipArchive(content, ZipArchiveMode.Read);
                if (archive.Entries.Count > 4096 || archive.Entries.Sum(x => x.Length) > 256L * 1024 * 1024) return null;
                var text = extension == ".docx" ? ReadWord(archive) : ReadWorkbook(archive);
                return text is null ? null : new(Encoding.UTF8.GetBytes(text[..Math.Min(text.Length, MaxTextLength)]), "text/plain; charset=utf-8");
            }

            if (extension == ".pdf") return await RasterizePdfAsync(content, ct);
            if (extension is ".doc" or ".xls") return await LegacyOfficeToTextAsync(content, extension, ct);
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".tiff" or ".tif" or ".bmp" or ".heic" or ".heif")) return null;
            if (extension is ".heic" or ".heif")
                return await RasterizeAsync(content, "/usr/bin/convert", [
                    "-regard-warnings", "-limit", "memory", "128MiB", "-limit", "map", "128MiB",
                    "-limit", "disk", "0", "-limit", "thread", "1", "-limit", "time", "15",
                    "-limit", "width", "30000", "-limit", "height", "30000",
                    "HEIC:-[0]", "-resize", "1600x1600>", "-strip", "PNG:-"], ct);
            return await RasterizeAsync(content, "/usr/bin/ffmpeg", [
                "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "pipe",
                "-max_alloc", "134217728", "-max_pixels", "30000000", "-threads", "1",
                "-i", "pipe:0", "-frames:v", "1", "-vf", "scale=1600:1600:force_original_aspect_ratio=decrease",
                "-c:v", "png", "-threads", "1", "-f", "image2pipe", "pipe:1"], ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException
            or IOException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return null; }
    }

    // Decode all frames through explicitly selected image coders. This is a
    // validation pass only: never replace or transcode the original upload.
    public static async Task<bool> IsDecodableImageAsync(byte[] bytes, string mimeType, CancellationToken ct)
    {
        var coder = mimeType switch
        {
            "image/jpeg" => "JPEG", "image/png" => "PNG", "image/webp" => "WEBP",
            "image/gif" => "GIF", "image/tiff" => "TIFF", "image/bmp" => "BMP",
            "image/heic" or "image/heif" => "HEIC", _ => null
        };
        if (coder is null) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var entered = false;
        Process? process = null;
        try
        {
            await ConversionGate.WaitAsync(deadline.Token);
            entered = true;
            var start = new ProcessStartInfo("/usr/bin/convert")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var arg in new[] { "-regard-warnings", "-limit", "memory", "128MiB",
                "-limit", "map", "128MiB", "-limit", "disk", "0", "-limit", "thread", "1",
                "-limit", "time", "15", "-limit", "width", "30000", "-limit", "height", "30000",
                coder + ":-", "null:" })
                start.ArgumentList.Add(arg);
            process = Process.Start(start);
            if (process is null) return false;
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            try { await process.StandardInput.BaseStream.WriteAsync(bytes, deadline.Token); }
            finally { process.StandardInput.Close(); }
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return false; }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
            }
            if (entered) ConversionGate.Release();
        }
    }

    private static XDocument? ReadXml(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path);
        if (entry is null || entry.Length > 8L * 1024 * 1024) return null;
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8L * 1024 * 1024
        });
        return XDocument.Load(reader);
    }

    private static string? ReadWord(ZipArchive archive)
    {
        var document = ReadXml(archive, "word/document.xml");
        if (document is null) return null;
        XNamespace ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        return string.Join('\n', document.Descendants(ns + "p").Take(2000)
            .Select(p => string.Concat(p.Descendants(ns + "t").Select(t => t.Value))));
    }

    private static string? ReadWorkbook(ZipArchive archive)
    {
        var workbook = ReadXml(archive, "xl/workbook.xml");
        if (workbook is null) return null;
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var strings = ReadXml(archive, "xl/sharedStrings.xml")?.Descendants(ns + "si")
            .Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToArray() ?? [];
        var builder = new StringBuilder();
        foreach (var sheet in archive.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)
                 && e.FullName.EndsWith(".xml", StringComparison.Ordinal)).Take(20))
        {
            var document = ReadXml(archive, sheet.FullName);
            if (document is null) continue;
            builder.AppendLine(Path.GetFileNameWithoutExtension(sheet.FullName));
            foreach (var row in document.Descendants(ns + "row").Take(200))
            {
                foreach (var cell in row.Elements(ns + "c").Take(100))
                {
                    var value = cell.Element(ns + "v")?.Value ?? string.Concat(cell.Descendants(ns + "t").Select(t => t.Value));
                    if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index) && index >= 0 && index < strings.Length)
                        value = strings[index];
                    builder.Append((string?)cell.Attribute("r")).Append(": ").Append(value).Append('\t');
                    if (builder.Length >= MaxTextLength) return builder.ToString();
                }
                builder.AppendLine();
            }
            builder.AppendLine();
        }
        return builder.ToString();
    }

    private static async Task<Preview?> LegacyOfficeToTextAsync(Stream content, string extension, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var entered = false;
        Process? process = null;
        string? directory = null;
        try
        {
            await ConversionGate.WaitAsync(deadline.Token);
            entered = true;
            // Legacy parsers consume only the local temporary copy and never
            // launch Office, evaluate formulas or execute embedded macros.
            directory = Path.Combine(Path.GetTempPath(), "dhole-doc-preview-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsLinux())
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "document" + extension);
            await using (var input = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await content.CopyToAsync(input, deadline.Token);
            var start = new ProcessStartInfo(extension == ".doc" ? "/usr/bin/antiword" : "/usr/bin/xls2csv")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, WorkingDirectory = directory
            };
            start.ArgumentList.Add(path);
            process = Process.Start(start);
            if (process is null) return null;
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            var output = new StringBuilder();
            var buffer = new char[4096];
            while (output.Length < MaxTextLength)
            {
                var count = await process.StandardOutput.ReadAsync(buffer.AsMemory(), deadline.Token);
                if (count == 0) break;
                output.Append(buffer, 0, Math.Min(count, MaxTextLength - output.Length));
            }
            if (output.Length >= MaxTextLength)
            {
                process.Kill(entireProcessTree: true);
                return new(Encoding.UTF8.GetBytes(output.ToString()), "text/plain; charset=utf-8");
            }
            await process.WaitForExitAsync(deadline.Token);
            await errors;
            return process.ExitCode == 0 && output.Length > 0
                ? new(Encoding.UTF8.GetBytes(output.ToString()), "text/plain; charset=utf-8") : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
            }
            if (directory is not null)
                try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
            if (entered) ConversionGate.Release();
        }
    }

    private static Task<Preview?> RasterizePdfAsync(Stream content, CancellationToken ct) =>
        RasterizeAsync(content, "/usr/bin/pdftoppm", ["-png", "-f", "1", "-l", "1", "-scale-to", "1600", "-singlefile", "-"], ct);

    private static async Task<Preview?> RasterizeAsync(Stream content, string executable, string[] arguments, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var entered = false;
        Process? process = null;
        try
        {
            await ConversionGate.WaitAsync(deadline.Token);
            entered = true;
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var arg in arguments)
                start.ArgumentList.Add(arg);
            process = Process.Start(start);
            if (process is null) return null;
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await using var output = new MemoryStream();
            var read = process.StandardOutput.BaseStream.CopyToAsync(output, deadline.Token);
            try { await content.CopyToAsync(process.StandardInput.BaseStream, deadline.Token); }
            finally { process.StandardInput.Close(); }
            await process.WaitForExitAsync(deadline.Token);
            await read;
            await errors;
            return process.ExitCode == 0 && output.Length is > 0 and < 16_000_000
                ? new(output.ToArray(), "image/png") : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
            }
            if (entered) ConversionGate.Release();
        }
    }
}
