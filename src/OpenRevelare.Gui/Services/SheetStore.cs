using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

/// <summary>
/// Cached full-roll frame renders and short film strips for the library.
///
/// Lives in %LOCALAPPDATA% (or a user-chosen directory), NOT in the config dir: it is regenerable
/// cache, and cache does not belong in the folder that holds the license and the settings. Losing
/// it costs one re-render, never an adjustment.
/// </summary>
public static class SheetStore
{
    /// <summary>Long edge of the stored sheet. 2048 is what the export path already uses, and a
    /// roll cover is never displayed larger than a card — storing 3072 would nearly double the
    /// footprint to sharpen an image nothing zooms into.</summary>
    public const int MaxLong = 2048;
    internal const int PreviewWidth = 1536;

    /// <summary>Quality 82: at this size the difference from 88 is invisible on a cover and worth
    /// ~20% of the file. The exported sheet the user actually keeps is still written at 92.</summary>
    private const int Quality = 82;

    public static string Dir
    {
        get
        {
            string custom = Settings.Current.SheetCacheDirectory;
            if (!string.IsNullOrWhiteSpace(custom)) return custom;
            string local = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Environment.GetEnvironmentVariable("XDG_CACHE_HOME")
                  ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            return Path.Combine(local, "OpenRevelare", "sheets");
        }
    }

    public static string PathFor(string rollId) => Path.Combine(Dir, rollId + ".jpg");
    internal static string PreviewPathFor(string rollId) => Path.Combine(Dir, rollId + ".preview-v6.png");
    internal static string PreviousPreviewPathFor(string rollId) => Path.Combine(Dir, rollId + ".preview-v5.png");
    internal static string OlderPreviewPathFor(string rollId) => Path.Combine(Dir, rollId + ".preview-v4.png");

    public static bool Exists(string rollId) => File.Exists(PathFor(rollId));

    /// <summary>Write a roll's sheet, then bring the store back under budget.</summary>
    internal static void Save(string rollId, ImageBuffer sheet, byte[] preview, string format)
    {
        Directory.CreateDirectory(Dir);
        // The temp-and-replace this used to do by hand now lives in ExportFile, which
        // JpegIO.ExportJpeg routes through — so the roll list still never sees a half-written
        // cover, and there is one implementation of the dance instead of two.
        JpegIO.ExportJpeg(sheet, PathFor(rollId), Quality, FilmIndexCover.CacheFormatPrefix + format);
        ExportFile.Write(PreviewPathFor(rollId), path => File.WriteAllBytes(path, preview));
        DeleteLegacyPreviews(rollId);
        Trim();
    }

    public static void Delete(string rollId)
    {
        DeleteFile(PathFor(rollId));
        DeletePreview(rollId);
    }

    internal static void DeletePreview(string rollId)
    {
        DeleteFile(PreviewPathFor(rollId));
        DeleteLegacyPreviews(rollId);
    }

    private static void DeleteLegacyPreviews(string rollId)
    {
        DeleteFile(PreviousPreviewPathFor(rollId));
        DeleteFile(OlderPreviewPathFor(rollId));
        DeleteFile(Path.Combine(Dir, rollId + ".preview-v3.png"));
        DeleteFile(Path.Combine(Dir, rollId + ".preview-v2.png"));
        DeleteFile(Path.Combine(Dir, rollId + ".preview.png"));
        DeleteFile(Path.Combine(Dir, rollId + ".preview.jpg"));
    }

    private static void DeleteFile(string path)
    {
        try { File.Delete(path); } catch { /* already gone */ }
    }

    private static IEnumerable<FileInfo> CachedFiles(DirectoryInfo dir) =>
        dir.EnumerateFiles("*.jpg").Concat(dir.EnumerateFiles("*.preview*.png"));

    /// <summary>Total bytes on disk — shown in preferences so the cost is never a mystery.</summary>
    public static long TotalBytes()
    {
        try
        {
            return new DirectoryInfo(Dir).Exists
                ? CachedFiles(new DirectoryInfo(Dir)).Sum(f => f.Length)
                : 0;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Drop least-recently-written sheets past the budget. At ~300 KB a roll the default 1 GB is
    /// some 3000 rolls, so this effectively never fires — it exists so a pathological catalog
    /// cannot quietly eat a disk. An evicted sheet costs one re-render when its roll is opened.
    /// </summary>
    public static void Trim()
    {
        long budget = Math.Max(1, Settings.Current.SheetCacheBudgetGb) * (1L << 30);
        try
        {
            var dir = new DirectoryInfo(Dir);
            if (!dir.Exists) return;
            // Sheets are rewritten constantly, so this is the one directory where a crash mid-write
            // is likely enough to be worth sweeping on the regular maintenance pass.
            ExportFile.CleanupStale(Dir);
            FileInfo[] files = CachedFiles(dir)
                .Where(file => !file.Name.StartsWith(ExportFile.TempPrefix, StringComparison.Ordinal))
                .ToArray();
            long total = files.Sum(f => f.Length);
            if (total <= budget) return;
            foreach (FileInfo f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= budget) break;
                total -= f.Length;
                try { f.Delete(); } catch { /* in use → skip it */ }
            }
        }
        catch { /* cache maintenance is never worth an exception */ }
    }
}
