using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DesktopPet.Core.Actions;

namespace DesktopPet.Services;

public sealed record SyncedCloudInfo(string Id, string Name, string LocalPath);

/// <summary>
/// Safe user-scoped file exploration, content search, text note read/write, folder organization,
/// and cloud upload (direct copy into synced OneDrive / Google Drive / Dropbox folders, or
/// assisted browser upload + Explorer pre-selection for web-only clouds).
/// </summary>
public sealed class CloudAndFileService
{
    private const int MaxReadBytes = 8192;
    private const int MaxSearchFilesScanned = 400;

    private static readonly string[] ReadableTextExtensions =
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".log", ".ini",
        ".cs", ".py", ".js", ".ts", ".html", ".css", ".sql", ".ps1", ".sh",
    };

    private readonly string _userProfile;
    private readonly bool _isCustomProfile;

    public CloudAndFileService(string? customUserProfile = null)
    {
        _isCustomProfile = !string.IsNullOrWhiteSpace(customUserProfile);
        _userProfile = _isCustomProfile
            ? Path.GetFullPath(customUserProfile!)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public string UserProfile => _userProfile;

    public IReadOnlyList<SyncedCloudInfo> DetectSyncedClouds()
    {
        var clouds = new List<SyncedCloudInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string id, string name, string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
            {
                return;
            }

            var full = Path.GetFullPath(candidate);
            if (seenPaths.Add(full))
            {
                clouds.Add(new SyncedCloudInfo(id, name, full));
            }
        }

        if (!_isCustomProfile)
        {
            TryAdd("onedrive", "OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
            TryAdd("onedrive", "OneDrive", Environment.GetEnvironmentVariable("OneDriveCommercial"));
            TryAdd("onedrive", "OneDrive", Environment.GetEnvironmentVariable("OneDriveConsumer"));
        }

        TryAdd("onedrive", "OneDrive", Path.Combine(_userProfile, "OneDrive"));
        TryAdd("gdrive", "Google Drive", Path.Combine(_userProfile, "Google Drive"));

        if (!_isCustomProfile)
        {
            TryAdd("gdrive", "Google Drive", @"G:\Mi unidad");
            TryAdd("gdrive", "Google Drive", @"G:\My Drive");
        }

        TryAdd("dropbox", "Dropbox", Path.Combine(_userProfile, "Dropbox"));
        TryAdd("icloud", "iCloud Drive", Path.Combine(_userProfile, "iCloudDrive"));

        return clouds;
    }

    public string ResolveUserFolder(string? hint)
    {
        var h = (hint ?? string.Empty).Trim().ToLowerInvariant();
        if (h.Length == 0)
        {
            return _userProfile;
        }

        if (Path.IsPathRooted(hint!) && Directory.Exists(hint))
        {
            return Path.GetFullPath(hint!);
        }

        if (h.Contains("descarga") || h.Contains("download")) return Path.Combine(_userProfile, "Downloads");
        if (h.Contains("documento") || h.Contains("document")) return Path.Combine(_userProfile, "Documents");
        if (h.Contains("escritorio") || h.Contains("desktop")) return Path.Combine(_userProfile, "Desktop");
        if (h.Contains("imagen") || h.Contains("foto") || h.Contains("picture")) return Path.Combine(_userProfile, "Pictures");
        if (h.Contains("musica") || h.Contains("music")) return Path.Combine(_userProfile, "Music");
        if (h.Contains("video")) return Path.Combine(_userProfile, "Videos");

        var clouds = DetectSyncedClouds();
        var cloud = MatchCloud(clouds, h);
        if (cloud is not null)
        {
            return cloud.LocalPath;
        }

        var combined = Path.Combine(_userProfile, hint!.Trim());
        return Directory.Exists(combined) ? combined : _userProfile;
    }

    public string ResolveUserFilePath(string pathOrName)
    {
        var cleaned = pathOrName.Trim().Trim('"');
        if (Path.IsPathRooted(cleaned))
        {
            return Path.GetFullPath(cleaned);
        }

        // Handle prefixes like "Escritorio/nota.md" or "Documentos\resumen.txt"
        var normalized = cleaned.Replace('/', Path.DirectorySeparatorChar);
        var parts = normalized.Split(Path.DirectorySeparatorChar, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            var baseDir = ResolveUserFolder(parts[0]);
            if (!string.Equals(baseDir, _userProfile, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(Path.Combine(baseDir, parts[1]));
            }
        }

        return Path.GetFullPath(Path.Combine(Path.Combine(_userProfile, "Desktop"), normalized));
    }

    public string ListDirectory(string? folderHint)
    {
        var dir = ResolveUserFolder(folderHint);
        if (!Directory.Exists(dir))
        {
            return $"La carpeta '{dir}' no existe.";
        }

        try
        {
            var subdirs = Directory.EnumerateDirectories(dir)
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .Take(8)
                .Select(d => $"[Carpeta] {d.Name}");

            var files = Directory.EnumerateFiles(dir)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(12)
                .Select(f => $"{f.Name} ({FormatBytes(f.Length)})");

            var entries = subdirs.Concat(files).ToArray();
            return entries.Length == 0
                ? $"La carpeta '{dir}' esta vacia."
                : $"Contenido reciente en {dir}:\n" + string.Join("\n", entries);
        }
        catch (Exception ex)
        {
            return $"No pude listar '{dir}': {ex.Message}";
        }
    }

    public IReadOnlyList<string> FindFiles(string query, string? folderHint = null, int maxResults = 10)
    {
        var q = (query ?? string.Empty).Trim();
        if (q.Length == 0)
        {
            return Array.Empty<string>();
        }

        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(folderHint))
        {
            roots.Add(ResolveUserFolder(folderHint));
        }
        else
        {
            foreach (var sub in new[] { "Desktop", "Downloads", "Documents", "Pictures" })
            {
                var p = Path.Combine(_userProfile, sub);
                if (Directory.Exists(p)) roots.Add(p);
            }

            foreach (var c in DetectSyncedClouds())
            {
                if (!roots.Contains(c.LocalPath, StringComparer.OrdinalIgnoreCase))
                {
                    roots.Add(c.LocalPath);
                }
            }
        }

        var matches = new List<(string Path, DateTime Modified)>();
        var scanned = 0;

        foreach (var root in roots)
        {
            SearchDirBounded(root, depth: 0, maxDepth: 3, filePath =>
            {
                if (++scanned > MaxSearchFilesScanned * 3) return false;
                if (ActionSafetyPolicy.IsSensitivePath(filePath)) return true;

                var name = Path.GetFileName(filePath);
                if (name.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((filePath, File.GetLastWriteTimeUtc(filePath)));
                }

                return matches.Count < maxResults * 3;
            });
        }

        return matches
            .OrderByDescending(m => m.Modified)
            .Select(m => m.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToArray();
    }

    public string SearchInFiles(string textQuery, string? folderHint = null)
    {
        var q = (textQuery ?? string.Empty).Trim();
        if (q.Length < 2)
        {
            return "Indica un texto de al menos 2 caracteres para buscar dentro de archivos.";
        }

        var root = string.IsNullOrWhiteSpace(folderHint)
            ? Path.Combine(_userProfile, "Documents")
            : ResolveUserFolder(folderHint);

        if (!Directory.Exists(root))
        {
            return $"No encontre la carpeta '{root}'.";
        }

        var hits = new List<string>();
        var scanned = 0;

        SearchDirBounded(root, 0, 3, filePath =>
        {
            if (++scanned > MaxSearchFilesScanned || hits.Count >= 8) return false;
            if (ActionSafetyPolicy.IsSensitivePath(filePath)) return true;

            var ext = Path.GetExtension(filePath);
            if (!ReadableTextExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                var info = new FileInfo(filePath);
                if (info.Length > 512 * 1024) return true;
                var lineNo = 0;
                foreach (var line in File.ReadLines(filePath))
                {
                    lineNo++;
                    if (line.Contains(q, StringComparison.OrdinalIgnoreCase))
                    {
                        var snippet = line.Trim();
                        if (snippet.Length > 90) snippet = snippet[..90] + "…";
                        hits.Add($"{Path.GetFileName(filePath)} (L{lineNo}): {snippet} [{filePath}]");
                        break;
                    }
                }
            }
            catch
            {
            }

            return true;
        });

        return hits.Count == 0
            ? $"No encontre '{q}' dentro de archivos de texto en {root}."
            : $"Coincidencias para '{q}':\n" + string.Join("\n", hits);
    }

    public (bool Ok, string ContentOrError) ReadTextFile(string pathOrName)
    {
        var resolved = ResolveExistingFile(pathOrName);
        if (resolved is null)
        {
            return (false, $"No encontre el archivo '{pathOrName}'.");
        }

        if (ActionSafetyPolicy.IsSensitivePath(resolved))
        {
            return (false, "Archivo sensible bloqueado por seguridad.");
        }

        try
        {
            using var fs = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(fs.Length, MaxReadBytes);
            var buf = new byte[len];
            var read = fs.Read(buf, 0, len);
            var text = Encoding.UTF8.GetString(buf, 0, read);
            var suffix = fs.Length > MaxReadBytes ? "\n... [truncado a 8 KB]" : string.Empty;
            return (true, $"Archivo: {resolved}\n\n{text}{suffix}");
        }
        catch (Exception ex)
        {
            return (false, $"No pude leer '{resolved}': {ex.Message}");
        }
    }

    public (bool Ok, string Message) WriteTextFile(string pathOrName, string content)
    {
        var full = ResolveUserFilePath(pathOrName);
        if (ActionSafetyPolicy.IsSensitivePath(full) || !ActionSafetyPolicy.IsWithinAllowedUserArea(full, _userProfile))
        {
            return (false, "Ruta no permitida para escritura.");
        }

        try
        {
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, content, Encoding.UTF8);
            return (true, $"Archivo guardado en: {full}");
        }
        catch (Exception ex)
        {
            return (false, $"No pude guardar el archivo: {ex.Message}");
        }
    }

    public (bool Ok, string Message) OrganizeFile(string operation, string source, string destination)
    {
        var op = operation.Trim().ToLowerInvariant();
        try
        {
            if (op == "create_folder")
            {
                var targetDir = ResolveUserFilePath(destination);
                if (!ActionSafetyPolicy.IsWithinAllowedUserArea(targetDir, _userProfile))
                {
                    return (false, "Solo se permite crear carpetas dentro de tu usuario.");
                }

                Directory.CreateDirectory(targetDir);
                return (true, $"Carpeta creada: {targetDir}");
            }

            var resolvedSrc = ResolveExistingFile(source);
            if (resolvedSrc is null)
            {
                return (false, $"No encontre el archivo origen '{source}'.");
            }

            var targetDst = ResolveUserFilePath(destination);
            if (Directory.Exists(targetDst))
            {
                targetDst = Path.Combine(targetDst, Path.GetFileName(resolvedSrc));
            }

            if (!ActionSafetyPolicy.IsWithinAllowedUserArea(resolvedSrc, _userProfile) ||
                !ActionSafetyPolicy.IsWithinAllowedUserArea(targetDst, _userProfile))
            {
                return (false, "Operacion restringida a tu carpeta de usuario.");
            }

            var dstDir = Path.GetDirectoryName(targetDst);
            if (!string.IsNullOrEmpty(dstDir)) Directory.CreateDirectory(dstDir);
            targetDst = EnsureUniquePath(targetDst);

            if (op == "move")
            {
                File.Move(resolvedSrc, targetDst);
                return (true, $"Movido a: {targetDst}");
            }

            File.Copy(resolvedSrc, targetDst);
            return (true, $"Copiado a: {targetDst}");
        }
        catch (Exception ex)
        {
            return (false, $"Error organizando archivo: {ex.Message}");
        }
    }

    public (bool Ok, string Message, bool SyncedLocally, string? ResolvedFile, string? TargetPathOrUrl) PrepareCloudUpload(
        string fileOrName,
        string cloudName)
    {
        var resolved = ResolveExistingFile(fileOrName);
        if (resolved is null)
        {
            return (false, $"No encontre el archivo '{fileOrName}' en tus carpetas.", false, null, null);
        }

        var clouds = DetectSyncedClouds();
        var synced = MatchCloud(clouds, cloudName);
        if (synced is not null)
        {
            var dest = EnsureUniquePath(Path.Combine(synced.LocalPath, Path.GetFileName(resolved)));
            return (true, $"Copiar '{Path.GetFileName(resolved)}' a tu carpeta sincronizada de {synced.Name}:\n{resolved}\n-> {dest}", true, resolved, dest);
        }

        var webUrl = ResolveCloudWebUrl(cloudName);
        return (true, $"'{cloudName}' no tiene carpeta local sincronizada en este PC.\nAbrire {webUrl} y resaltare '{Path.GetFileName(resolved)}' en el Explorador para que lo arrastres.", false, resolved, webUrl);
    }

    public (bool Ok, string Message) ExecutePreparedCloudUpload(bool syncedLocally, string resolvedFile, string targetPathOrUrl, string cloudName)
    {
        try
        {
            if (syncedLocally)
            {
                var dir = Path.GetDirectoryName(targetPathOrUrl);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(resolvedFile, targetPathOrUrl);
                return (true, $"Listo! '{Path.GetFileName(resolvedFile)}' copiado a {cloudName} ({targetPathOrUrl}). La sincronizacion lo subira automaticamente.");
            }

            Process.Start(new ProcessStartInfo(targetPathOrUrl) { UseShellExecute = true });
            RevealInExplorer(resolvedFile);
            return (true, $"Abri {cloudName} en el navegador y seleccione '{Path.GetFileName(resolvedFile)}' en el Explorador listo para subirlo.");
        }
        catch (Exception ex)
        {
            return (false, $"No pude completar la subida a {cloudName}: {ex.Message}");
        }
    }

    public (bool Ok, string Message) RevealInExplorer(string pathOrName)
    {
        var resolved = ResolveExistingFile(pathOrName);
        if (resolved is null)
        {
            return (false, $"No encontre '{pathOrName}'.");
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{resolved}\"") { UseShellExecute = true });
            return (true, $"Mostrando '{Path.GetFileName(resolved)}' en el Explorador.");
        }
        catch (Exception ex)
        {
            return (false, $"No pude abrir el Explorador: {ex.Message}");
        }
    }

    public string? ResolveExistingFile(string pathOrName)
    {
        var cleaned = pathOrName.Trim().Trim('"');
        if (Path.IsPathRooted(cleaned) && File.Exists(cleaned))
        {
            return Path.GetFullPath(cleaned);
        }

        var candidate = ResolveUserFilePath(cleaned);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var matches = FindFiles(Path.GetFileName(cleaned), maxResults: 1);
        return matches.Count > 0 ? matches[0] : null;
    }

    private static SyncedCloudInfo? MatchCloud(IReadOnlyList<SyncedCloudInfo> clouds, string cloudName)
    {
        var q = (cloudName ?? string.Empty).Trim().ToLowerInvariant();
        if (q.Length == 0 && clouds.Count > 0)
        {
            return clouds[0];
        }

        if (q.Contains("onedrive") || q.Contains("one drive"))
        {
            return clouds.FirstOrDefault(c => c.Id == "onedrive");
        }

        if (q.Contains("google") || q.Contains("gdrive") || q == "drive")
        {
            return clouds.FirstOrDefault(c => c.Id == "gdrive");
        }

        if (q.Contains("dropbox"))
        {
            return clouds.FirstOrDefault(c => c.Id == "dropbox");
        }

        if (q.Contains("icloud"))
        {
            return clouds.FirstOrDefault(c => c.Id == "icloud");
        }

        return null;
    }

    private static string ResolveCloudWebUrl(string cloudName)
    {
        var q = (cloudName ?? string.Empty).Trim().ToLowerInvariant();
        if (q.Contains("google") || q.Contains("gdrive") || q == "drive") return "https://drive.google.com/drive/my-drive";
        if (q.Contains("dropbox")) return "https://www.dropbox.com/home";
        if (q.Contains("mega")) return "https://mega.nz/fm";
        if (q.Contains("wetransfer")) return "https://wetransfer.com/";
        if (q.Contains("icloud")) return "https://www.icloud.com/iclouddrive";
        return "https://onedrive.live.com/";
    }

    private static string EnsureUniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i <= 99; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return path;
    }

    private static void SearchDirBounded(string dir, int depth, int maxDepth, Func<string, bool> onFile)
    {
        if (depth > maxDepth) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (!onFile(file)) return;
            }

            if (depth == maxDepth) return;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                SearchDirBounded(sub, depth + 1, maxDepth, onFile);
            }
        }
        catch
        {
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.1} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }
}
