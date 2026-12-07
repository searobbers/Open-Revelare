using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenRevelare.Gui.Services;

internal static class CanisterCatalog
{
    internal sealed record Attributes(string Manufacturer, string FilmType, int? Iso);

    internal sealed record Stock(string Id, string Name, Attributes Attrs, string[] Tags, string Notes, string Original)
    {
        internal string EnglishBrand => Attrs.Manufacturer switch
        {
            "岳CrystalFilm" => "CrystalFilm",
            "乐凯LUCKY" => "Lucky",
            "喏斯ROSFILM" => "ROSFILM",
            "菲林啃噬者" => "",
            "Ilford" when Name.StartsWith("HARMAN ", StringComparison.OrdinalIgnoreCase) => "Harman",
            "Kodak" when Name == "QuickSnap" => "Fujifilm",
            _ => Attrs.Manufacturer,
        };

        internal string DisplayName => WithBrand(Name, EnglishBrand);

        internal bool MatchesModel(string? model) =>
            string.Equals(model, Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(model, DisplayName, StringComparison.OrdinalIgnoreCase);

        public string TypeKey => Attrs.FilmType switch
        {
            "彩色负片" => "color-negative",
            "彩色反转片" => "color-positive",
            "黑白负片" => "mono-negative",
            "黑白反转片" => "mono-positive",
            _ => "",
        };
    }

    private sealed record CatalogData(Stock[] Items);
    internal sealed record Cutout(byte[] Rgba, int Width, int Height)
    {
        internal Bitmap ToBitmap() => BitmapConvert.ToRgbaOverlay(Rgba, Width, Height);
    }
    private static readonly Lazy<CatalogData> Data = new(() =>
    {
        using var file = Open("index.json");
        return JsonSerializer.Deserialize<CatalogData>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    });

    internal static IReadOnlyList<Stock> Stocks => Data.Value.Items;

    internal static Stock? Find(string? id) => id is null ? null : Stocks.FirstOrDefault(s => s.Id == id);

    internal static string BrandedName(string? model, Project.RollCanister? canister) =>
        BrandedName(model, canister?.LibraryId, canister?.FilmType);

    internal static string BrandedName(string? model, string? libraryId, string? filmType)
    {
        model = model?.Trim() ?? "";
        var linked = Find(libraryId);
        if (linked is not null) return model.Length == 0 ? linked.DisplayName : WithBrand(model, linked.EnglishBrand);
        if (model.Length == 0) return model;

        // Old projects can have just a typed model. Shared model names such as C200
        // only identify a brand when the matching entries agree.
        var brands = Stocks.Where(stock => (string.IsNullOrEmpty(filmType) || stock.TypeKey == filmType) && stock.MatchesModel(model))
            .Select(stock => stock.EnglishBrand).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return brands.Length == 1 ? WithBrand(model, brands[0]) : model;
    }

    private static string WithBrand(string label, string brand)
    {
        if (brand.Length == 0) return label;
        for (int offset = 0; (offset = label.IndexOf(brand, offset, StringComparison.OrdinalIgnoreCase)) >= 0; offset++)
        {
            int after = offset + brand.Length;
            if ((offset == 0 || !char.IsAsciiLetterOrDigit(label[offset - 1])) &&
                (after == label.Length || !char.IsAsciiLetterOrDigit(label[after])))
                return label;
        }
        return $"{brand} {label}";
    }

    internal static Bitmap? LoadArtwork(Stock? stock) => stock is null ? null : LoadCutout(stock).ToBitmap();

    internal static Cutout LoadCutout(Stock stock, int? displaySize = null)
    {
        using var file = Open(Path.GetFileName(stock.Original));
        var options = new DecoderOptions { TargetSize = displaySize is int edge ? new Size(edge, edge) : null };
        using var image = Image.Load<Rgba32>(options, file);
        var pixels = new Rgba32[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        return RenderCutout(pixels, image.Width, image.Height);
    }

    private static Stream Open(string name) => AssetLoader.Open(new Uri($"avares://OpenRevelare/Assets/canisters/{name}"));

    // Key only the near-white exterior of opaque source images. The original alpha and white
    // printing inside the artwork are preserved. The bounds use the visible subject so the
    // connection guides line up with the actual canister across different source crops.
    private static Cutout RenderCutout(Rgba32[] pixels, int width, int height)
    {
        var edges = new List<int>(2 * (width + height));
        for (int x = 0; x < width; x++)
        {
            edges.Add(x);
            edges.Add((height - 1) * width + x);
        }
        for (int y = 1; y < height - 1; y++)
        {
            edges.Add(y * width);
            edges.Add(y * width + width - 1);
        }

        if (edges.Count(i => pixels[i].A < 24) < edges.Count / 2)
        {
            var queue = new Queue<int>();
            foreach (int edge in edges) Visit(edge);
            while (queue.TryDequeue(out int i))
            {
                if (i % width > 0) Visit(i - 1);
                if (i % width < width - 1) Visit(i + 1);
                if (i >= width) Visit(i - width);
                if (i < pixels.Length - width) Visit(i + width);
            }

            void Visit(int i)
            {
                var pixel = pixels[i];
                if (pixel.A == 0) return;
                int low = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                int high = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                if (low < 228 || high - low > 20) return;
                pixels[i].A = 0;
                queue.Enqueue(i);
            }
        }

        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (pixels[y * width + x].A < 24) continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        if (right < left) return new Cutout(new byte[4], 1, 1);
        int w = right - left + 1, h = bottom - top + 1;
        byte[] rgba = new byte[w * h * 4];
        var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Rgba32>(rgba);
        for (int y = 0; y < h; y++)
            pixels.AsSpan((top + y) * width + left, w).CopyTo(target[(y * w)..]);
        return new Cutout(rgba, w, h);
    }
}
