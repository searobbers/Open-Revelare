using OpenRevelare.Gui.Models;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ManualSplitDraftTests
{
    [Theory]
    [InlineData(80, false)]
    [InlineData(81, true)]
    public void Discards_only_above_eighty_percent_near_black(int blackRows, bool discarded)
    {
        var draft = new ManualSplitDraft(Scene(200, 100, (x, y) => x < 100 && y < blackRows), null);
        Assert.True(draft.AddLine(horizontal: false, 0.5));
        Assert.Equal(discarded, draft.Regions[0].Discarded);
        Assert.False(draft.Regions[1].Discarded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Thin_cells_are_discarded_in_either_direction_and_can_be_kept_by_clicking(bool horizontal)
    {
        var draft = new ManualSplitDraft(Scene(100, 100, (_, _) => false), null);
        Assert.True(draft.AddLine(horizontal, 0.25));
        Assert.True(draft.Regions[0].Discarded);
        draft.ToggleRegion(draft.RegionIndex(0.1, 0.1));
        Assert.False(draft.Regions[0].Discarded);
        draft.MoveLine(new ManualSplitDraft.Line(horizontal, 0), 0.20);
        Assert.False(draft.Regions[0].Discarded);
        Assert.True(draft.AddLine(!horizontal, 0.5));
        Assert.Equal(4, draft.Regions.Count);
        Assert.False(draft.Regions[0].Discarded);
        Assert.False(draft.Regions[horizontal ? 1 : 2].Discarded);
        Assert.All(draft.ToLayout().KeptRegions(), bounds => Assert.True(bounds.W > 0 && bounds.H > 0));
    }

    [Fact]
    public void Moving_lines_does_not_cross_other_cuts_and_the_saved_grid_keeps_overrides()
    {
        PresentationScene scene = Scene(100, 100, (_, _) => false);
        var draft = new ManualSplitDraft(scene, null);
        Assert.True(draft.AddLine(horizontal: false, 0.25));
        Assert.True(draft.AddLine(horizontal: false, 0.75));
        Assert.False(draft.AddLine(horizontal: false, 0.75));
        draft.MoveLine(new ManualSplitDraft.Line(false, 0), 0.9);
        Assert.True(draft.Vertical[0] < draft.Vertical[1]);
        draft.ToggleRegion(draft.RegionIndex(0.9, 0.5));
        var saved = draft.ToLayout();
        var reopened = new ManualSplitDraft(scene, saved);
        Assert.Equal(draft.Regions, reopened.Regions);
        Assert.Equal(saved.Id, reopened.ToLayout().Id);
    }

    [Theory]
    [InlineData(0.3, true)]
    [InlineData(0.4, false)]
    public void Small_regions_are_discarded_even_when_bright_and_near_square(double height, bool discarded)
    {
        var draft = new ManualSplitDraft(Scene(100, 100, (_, _) => false), null);
        draft.AddLine(horizontal: false, 0.25);
        draft.AddLine(horizontal: true, height);
        Assert.Equal(discarded, draft.Regions[0].Discarded);
        draft.ToggleRegion(draft.RegionIndex(0.1, 0.1));
        Assert.Equal(!discarded, draft.Regions[0].Discarded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_a_line_reclassifies_merged_regions_and_preserves_other_choices(bool horizontal)
    {
        var draft = new ManualSplitDraft(Scene(100, 100, (_, _) => false), null);
        draft.AddLine(horizontal, 0.3);
        draft.AddLine(horizontal, 0.7);
        int last = draft.RegionIndex(0.9, 0.9);
        draft.ToggleRegion(last);
        Assert.False(draft.Regions[last].Discarded);
        draft.RemoveLine(new ManualSplitDraft.Line(horizontal, 0));
        Assert.Equal(2, draft.Regions.Count);
        Assert.All(draft.Regions, region => Assert.False(region.Discarded));
        draft.RemoveLine(new ManualSplitDraft.Line(horizontal, 0));
        Assert.False(draft.HasLines);
        Assert.Empty(draft.Regions);
    }

    private static PresentationScene Scene(int width, int height, Func<int, int, bool> black) =>
        GrayscaleScene(width, height, (x, y) => black(x, y) ? (byte)8 : (byte)128);

    private static PresentationScene GrayscaleScene(int width, int height, Func<int, int, byte> value) =>
        ColorScene(width, height, (x, y) =>
        {
            byte gray = value(x, y);
            return (gray, gray, gray);
        });

    private static PresentationScene ColorScene(int width, int height, Func<int, int, (byte R, byte G, byte B)> value)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            (rgba[offset], rgba[offset + 1], rgba[offset + 2]) = value(x, y);
            rgba[offset + 3] = 255;
        }
        return PresentationSceneFactory.FromSrgbRgba8(rgba, new(width, height), 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_places_two_lines_at_the_edges_of_the_dark_separator(bool horizontal)
    {
        var scene = Scene(200, 200, (x, y) => (horizontal ? y : x) is >= 93 and < 103);
        var bands = FilmBaseBandDetector.Detect(scene);
        var band = Assert.Single(bands);
        Assert.Equal(horizontal, band.Horizontal);
        Assert.Equal(0.46, band.Start);
        Assert.Equal(0.52, band.End);
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(bands);
        Assert.Equal(new[] { false, true, false }, draft.Regions.Select(region => region.Discarded));
        Assert.Equal(2, draft.ToLayout().KeptRegions().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_moves_both_cuts_past_slanted_dark_edges_and_the_dim_transition(bool horizontal)
    {
        var scene = GrayscaleScene(400, 400, (x, y) =>
        {
            int along = horizontal ? y : x;
            int across = horizontal ? x : y;
            int slant = across / 100;
            if (across < 20) return 8; // Outer border should not drag either cut inward.
            if (along >= 183 + slant && along < 213 + slant) return 8;
            if (along >= 181 + slant && along < 215 + slant) return 32;
            return 128;
        });

        var band = Assert.Single(FilmBaseBandDetector.Detect(scene), band => band.Horizontal == horizontal);
        Assert.Equal(180, band.Start * 400, 6);
        Assert.Equal(219, band.End * 400, 6);
    }

    [Fact]
    public void Auto_trims_an_outer_black_border_but_ignores_a_shadow_that_only_crosses_part_of_the_frame()
    {
        var scene = Scene(200, 200, (x, y) => x < 20 || (x is >= 93 and < 103 && y < 150));
        var band = Assert.Single(FilmBaseBandDetector.Detect(scene));
        Assert.Equal(new FilmBaseBandDetector.Band(false, 0, 0.105), band);
    }

    [Fact]
    public void Auto_places_lines_on_both_axes_with_off_center_bands_and_a_bright_strip_outside_the_film()
    {
        var scene = Scene(500, 300, (x, y) => x is >= 103 and < 120 or >= 310 and < 325 or >= 390 and < 490
            || y is < 5 or >= 145 and < 156 or >= 289);
        var bands = FilmBaseBandDetector.Detect(scene);
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(bands);

        Assert.Equal(new[] { 102d / 500, 121d / 500, 309d / 500, 326d / 500, 389d / 500 }, draft.Vertical);
        Assert.Equal(new[] { 6d / 300, 144d / 300, 157d / 300, 288d / 300 }, draft.Horizontal);
        Assert.True(draft.Regions[draft.RegionIndex(0.99, 0.30)].Discarded);
        Assert.True(draft.Regions[draft.RegionIndex(0.45, 0.01)].Discarded);
        Assert.True(draft.Regions[draft.RegionIndex(0.45, 0.50)].Discarded);
        Assert.False(draft.Regions[draft.RegionIndex(0.45, 0.25)].Discarded);
    }

    [Fact]
    public void Auto_finds_a_thin_horizontal_edge_visible_on_only_one_side_of_a_vertical_band()
    {
        var scene = Scene(400, 240, (x, y) => x is >= 176 and < 192 || (x < 176 && y < 4));
        var bands = FilmBaseBandDetector.Detect(scene);
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(bands);

        Assert.Equal(5d / 240, Assert.Single(draft.Horizontal));
        Assert.Equal(new[] { 175d / 400, 193d / 400 }, draft.Vertical);
        Assert.Equal(2, draft.ToLayout().KeptRegions().Count());
    }

    [Fact]
    public void Auto_supports_a_border_narrower_than_the_manual_spacing_and_ignores_an_all_black_frame()
    {
        var scene = Scene(1200, 200, (x, _) => x == 0);
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(FilmBaseBandDetector.Detect(scene));
        Assert.Equal(2d / 1200, Assert.Single(draft.Vertical));
        Assert.True(draft.Regions[0].Discarded);
        Assert.Empty(FilmBaseBandDetector.Detect(Scene(200, 200, (_, _) => true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_trims_brown_film_base_even_when_no_pixels_reach_the_black_threshold(bool horizontal)
    {
        var scene = ColorScene(320, 320, (x, y) => (horizontal ? y : x) >= 300
            ? ((byte)80, (byte)49, (byte)35)
            : ((byte)135, (byte)152, (byte)168));

        var band = Assert.Single(FilmBaseBandDetector.Detect(scene));
        Assert.Equal(new FilmBaseBandDetector.Band(horizontal, 299d / 320, 1), band);
    }

    [Fact]
    public void Auto_trims_a_bright_slanted_margin_using_the_other_sides_of_the_film_through_light_leaks()
    {
        var scene = ColorScene(480, 320, (x, y) =>
        {
            if (x < 24 || x >= 456) return (255, 255, 255);
            if (x < 44 || x >= 436 || x is >= 230 and < 247) return (80, 49, 35);
            int photoEnd = 293 - x / 75;
            if (y == 308 && x % 52 < 24) return (255, 175, 120);
            if (y >= photoEnd && y < photoEnd + 4) return (251, 183, 135);
            if (y >= photoEnd || x is >= 50 and < 135) return (255, 255, 255);
            return (116, 154, 180);
        });
        var bands = FilmBaseBandDetector.Detect(scene);

        var bottom = Assert.Single(bands, band => band.Horizontal);
        Assert.InRange(bottom.Start * 320, 283, 288);
        Assert.Equal(1, bottom.End);
        Assert.Contains(bands, band => !band.Horizontal && band.Start == 0);
        Assert.Contains(bands, band => !band.Horizontal && band.End == 1);
    }

    [Fact]
    public void Auto_does_not_treat_a_bright_sky_as_a_scan_margin_without_perpendicular_film_edges()
    {
        var scene = GrayscaleScene(480, 320, (x, y) => x is >= 225 and < 246 ? (byte)8
            : y < 36 ? (byte)250 : (byte)135);

        var band = Assert.Single(FilmBaseBandDetector.Detect(scene));
        Assert.False(band.Horizontal);
        Assert.InRange(band.Start, 0.46, 0.48);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Auto_detects_a_white_rim_only_a_few_pixels_wide_without_a_dark_border(int highlightWidth)
    {
        var scene = GrayscaleScene(560, 400, (x, _) => x < highlightWidth ? (byte)255 : (byte)120);
        var band = Assert.Single(FilmBaseBandDetector.Detect(scene));

        Assert.False(band.Horizontal);
        Assert.Equal(0, band.Start);
        Assert.Equal((highlightWidth + 1d) / 560, band.End);
    }

    [Fact]
    public void Auto_detects_a_single_dark_line_inside_the_bright_rim()
    {
        var scene = GrayscaleScene(560, 400, (x, _) => x < 5 ? (byte)255 : x == 5 ? (byte)6 : (byte)135);

        var band = Assert.Single(FilmBaseBandDetector.Detect(scene));
        Assert.Equal(new FilmBaseBandDetector.Band(false, 0, 7d / 560), band);
    }

    [Fact]
    public void Auto_shapes_a_single_frame_with_one_detected_dark_side_and_bright_outer_edges()
    {
        var scene = GrayscaleScene(640, 480, (x, y) =>
        {
            if (x < 33 || x >= 607 || y < 25 || y >= 455) return 255;
            if (y < 43) return 5;
            if (x < 56 || x >= 584) return y < 245 ? (byte)50 : (byte)64;
            return (byte)(105 + (x + y) % 17);
        });
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(FilmBaseBandDetector.Detect(scene));

        var crop = Assert.Single(draft.ToLayout().KeptRegions());
        Assert.InRange(crop.X * 640, 55, 59);
        Assert.InRange((crop.X + crop.W) * 640, 581, 585);
        Assert.InRange(crop.Y * 480, 42, 47);
        Assert.InRange((crop.Y + crop.H) * 480, 451, 455);
    }

    [Fact]
    public void Auto_discards_a_blank_strip_end_and_finds_borders_within_the_remaining_picture()
    {
        var scene = GrayscaleScene(600, 400, (x, y) =>
        {
            if (x < 264 || y < 25 || y >= 370) return 255;
            if (x < 283 || x is >= 524 and < 550 || y is < 29 or >= 366) return 8;
            return 125;
        });
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(FilmBaseBandDetector.Detect(scene));

        Assert.Equal(2, draft.Vertical.Count);
        Assert.Equal(2, draft.Horizontal.Count);
        var crop = Assert.Single(draft.ToLayout().KeptRegions());
        Assert.InRange(crop.X * 600, 282, 286);
        Assert.InRange((crop.X + crop.W) * 600, 521, 524);
        Assert.InRange(crop.Y * 400, 28, 31);
        Assert.InRange((crop.Y + crop.H) * 400, 363, 366);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_finds_a_frame_well_inside_a_white_surround_with_perforations_and_a_bright_lower_edge(bool rotated)
    {
        var scene = GrayscaleScene(rotated ? 440 : 640, rotated ? 640 : 440, (x, y) =>
        {
            if (rotated) (x, y) = (639 - y, x);
            if (x < 87 || x >= 552 || y < 70 || y >= 385) return 255;
            if (y < 84 && x % 55 < 24) return 255;
            if (x < 104 || x >= 531 || y < 93) return 12;
            return y < 374 ? (byte)145 : (byte)(220 + 3 * (y - 374));
        });
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(FilmBaseBandDetector.Detect(scene));
        Assert.Equal(2, draft.Vertical.Count);
        Assert.Equal(2, draft.Horizontal.Count);
        var crop = Assert.Single(draft.ToLayout().KeptRegions());
        double left = rotated ? (1 - crop.Y - crop.H) * 640 : crop.X * 640;
        double right = rotated ? (1 - crop.Y) * 640 : (crop.X + crop.W) * 640;
        double top = (rotated ? crop.X : crop.Y) * 440;
        double bottom = (rotated ? crop.X + crop.W : crop.Y + crop.H) * 440;
        Assert.InRange(left, 104, 107);
        Assert.InRange(right, 528, 531);
        Assert.InRange(top, 93, 96);
        Assert.InRange(bottom, 371, 375);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Auto_recovers_a_separator_from_the_clear_end_when_cyan_flare_obscures_the_other_end(bool rotated, bool mirrored)
    {
        const int width = 600, height = 400;
        var scene = ColorScene(rotated ? height : width, rotated ? width : height, (x, y) =>
        {
            if (rotated) (x, y) = (y, x);
            if (mirrored) y = height - 1 - y;
            if (y < 27 || x < 30) return (255, 255, 255);
            if (y >= 389)
            {
                if (x % 70 < 25) return (4, 2, 1);
                return (255, 255, 255);
            }
            bool film = x < 54 || x is >= 307 and < 330 || x >= 583;
            if (y >= 262)
            {
                if (film) return (57, 169, 161);
                return (96, 187, 180);
            }
            if (film) return (5, 5, 5);
            return (110, 114, 118);
        });

        var bands = FilmBaseBandDetector.Detect(scene);
        var separator = Assert.Single(bands, band => band.Horizontal == rotated && band.Start > 0 && band.End < 1);
        Assert.InRange(separator.Start * width, 303, 307);
        Assert.InRange(separator.End * width, 330, 334);
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(bands);
        Assert.Equal(2, draft.ToLayout().KeptRegions().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_trims_past_the_innermost_perforation_in_a_tilted_row(bool rotated)
    {
        const int width = 600, height = 400;
        var scene = GrayscaleScene(rotated ? height : width, rotated ? width : height, (x, y) =>
        {
            if (rotated) (x, y) = (y, height - 1 - x);
            int hole = (x - 30) / 68;
            int offset = (x - 30) % 68;
            // One missing hole and an irregular row depth should not leave the inner tip behind.
            bool perforation = x >= 30 && hole != 4 && offset < 28 && y >= 378 - hole && y < 392;
            return perforation || y >= 395 ? (byte)255 : (byte)125;
        });
        var draft = new ManualSplitDraft(scene, null);
        draft.AddFilmBaseBands(FilmBaseBandDetector.Detect(scene));

        var crop = Assert.Single(draft.ToLayout().KeptRegions());
        double bottom = rotated ? (1 - crop.X) * height : (crop.Y + crop.H) * height;
        Assert.InRange(bottom, 368, 370);
    }

    [Fact]
    public void Auto_ignores_irregular_bright_objects_near_the_image_edge()
    {
        var scene = GrayscaleScene(600, 400, (x, y) =>
            y is >= 363 and < 385 && (x is >= 37 and < 64 or >= 118 and < 145 or >= 279 and < 306 or >= 505 and < 532)
                ? (byte)255 : (byte)125);

        Assert.Empty(FilmBaseBandDetector.Detect(scene));
    }
}
