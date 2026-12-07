using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    /// <returns>False when the roll or preview cache changed and the render needs a new snapshot.</returns>
    private async Task<bool> UpdateRollSheetAsync(Catalog.Roll roll)
    {
        CommitLiveParams(CurrentFrame);
        long revision = _projectRevision;
        long generation = _tiles.Generation;
        ColorPipelineVersion version = _colorPipelineVersion;
        TiffInputAssumption assumption = _tiffInputAssumption;
        var sources = new SourceSnapshot(Frames.Select(f => f.Path));
        var notes = Notes.Clone();
        var cells = Frames.Select(f =>
        {
            var region = SplitCropOf(f);
            return (f.Path, Region: region, Key: PreviewKey(f.Path, region), Params: ForRegion(f.Params.Clone(), f, region));
        }).ToArray();

        var photos = new ImageBuffer?[cells.Length];
        Exception? decodeFailure = null;
        for (int i = 0; i < cells.Length; i++)
        {
            if (_tiles.Generation != generation || _projectRevision != revision) return false;
            var cell = cells[i];
            var tile = await Task.Run(() => _tiles.Get(cell.Key, generation, promote: false));
            if (tile is null)
            {
                try
                {
                    // A tile may be evicted, or a new crop may need a different source region.
                    // Use the same decoder as the editor, with the matching region and params.
                    WorkingFrame preview = (await PreviewAsync(cell.Path, cell.Region, version, assumption)).Working;
                    tile = await Task.Run(() => preview.WithPixels(Resample.Box(preview.Pixels, TileMaxEdge)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    if (SheetStore.Exists(roll.Id)) throw;
                    decodeFailure = ex;
                    continue;
                }
            }
            photos[i] = await Task.Run(() => Pipeline.RenderSdrRendition(tile, cell.Params, version, ColorManagement).Pixels);
        }

        if (!ReferenceEquals(_roll, roll) || _tiles.Generation != generation || _projectRevision != revision)
            return false;
        if (photos.All(photo => photo is null) && decodeFailure is not null)
            throw new IOException(decodeFailure.Message, decodeFailure);
        using var composed = FilmIndexCover.Compose(photos, notes, roll.Id, SheetStore.MaxLong);
        ImageBuffer sheet = SheetComposer.ToBuffer(composed);
        int[] selected = FilmIndexCover.PickPreviewFrames(Enumerable.Range(0, photos.Length)
            .Where(i => photos[i] is not null), roll.Id);
        using var strip = FilmIndexCover.ComposePreview(photos, selected, notes, roll.Id, photos.Length, SheetStore.PreviewWidth);
        using var previewStream = new MemoryStream();
        strip.Save(previewStream);
        byte[] previewPng = previewStream.ToArray();
        await Task.Run(() =>
        {
            sources.RequireCurrent();
            SheetStore.Save(roll.Id, sheet, previewPng, notes.Format);
        });
        await Library.RefreshCoverAsync(roll.Id);
        return true;
    }
}
