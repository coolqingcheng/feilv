using System.Diagnostics;

namespace LanChat.Infrastructure.Updates;

public static class UpdateCache
{
    internal const string Installed = "更新成功";
    internal const string AwaitingReadiness = "新版已启动，保留备份等待确认";

    internal static string GetDirectory(string dataDirectory) => Path.Combine(Path.GetFullPath(dataDirectory), "Data", "Updates");

    public static async Task RemoveCompletedPackagesAsync(string dataDirectory, string? readyPath)
    {
        var root = GetDirectory(dataDirectory);
        if (!Directory.Exists(root)) return;
        try
        {
            UpdatePackage.EnsureNoLinks(Path.GetFullPath(dataDirectory), root);
            string? current = null;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                if (IsWithin(directory, Environment.ProcessPath)
                    || (OperatingSystem.IsLinux() && IsWithin(directory, Environment.GetEnvironmentVariable("APPIMAGE"))))
                    continue;
                if (Path.Combine(directory, "app-ready").Equals(readyPath, PathComparison))
                    current = directory;
                else
                    await TryRemovePackageAsync(root, directory).ConfigureAwait(false);
            }

            // This can be the first startup after an update run by an older helper.
            // Wait for its successful result and give Windows time to release locked files.
            if (current is null) return;
            var elapsed = Stopwatch.StartNew();
            while (!await TryRemovePackageAsync(root, current).ConfigureAwait(false) && elapsed.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(250).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsWithin(string directory, string? path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)
        && Path.GetFullPath(path).StartsWith(directory + Path.DirectorySeparatorChar, PathComparison);

    internal static async Task<bool> IsCompletedAsync(string root, string directory, CancellationToken cancellationToken = default)
    {
        var resultPath = Path.Combine(directory, "result.txt");
        var result = new FileInfo(resultPath);
        if (!result.Exists || result.Length > 4096) return false;
        UpdatePackage.EnsureNoLinks(root, resultPath);
        var status = await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false);
        return status == Installed || (status == AwaitingReadiness && File.Exists(Path.Combine(directory, "app-ready")));
    }

    private static async Task<bool> TryRemovePackageAsync(string root, string directory)
    {
        try
        {
            if (!await IsCompletedAsync(root, directory).ConfigureAwait(false)) return false;

            var image = Path.Combine(directory, "package.download");
            UpdatePackage.EnsureNoLinks(directory, image);
            File.Delete(image);
            foreach (var name in new[] { "payload", "bundle", "helper" })
            {
                var path = Path.Combine(directory, name);
                if (!Directory.Exists(path)) continue;
                UpdatePackage.EnsureNoLinks(directory, path);
                Directory.Delete(path, recursive: true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Leave the result in place so the next startup can retry.
            return false;
        }
    }
}
