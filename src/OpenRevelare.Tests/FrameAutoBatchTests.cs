using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class FrameAutoBatchTests
{
    [Fact]
    public async Task Density_sync_copies_one_rgb_endpoint_and_skips_a_locked_frame()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "density-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "source.ncproj");
        string saved = Path.Combine(folder, "saved.ncproj");
        double[] sourceMin = [.21, .34, .48], sourceMax = [1.71, 1.84, 1.98];
        double[] targetMin = [.15, .26, .37], targetMax = [1.45, 1.56, 1.67];
        var frames = new List<Project.Frame>();
        for (int i = 0; i < 3; i++)
        {
            string path = Path.Combine(folder, $"scan{i}.tif");
            TiffIO.ExportTiff16(Negative(i), path);
            frames.Add(new() { SourcePath = path, Params = new()
            {
                DMinPerChannel = i == 0 ? sourceMin : targetMin,
                DMaxPerChannel = i == 0 ? sourceMax : targetMax,
            } });
        }
        Project.Save(project, new() { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        vm.EnterDevelop();
        await WaitForFrame(vm);
        var locked = vm.Frames[1];
        var target = vm.Frames[2];
        // The runner has no Avalonia bitmap backend for the outgoing thumbnail.
        vm.HasImage = false;
        vm.CurrentFrame = locked;
        await WaitForFrame(vm);
        vm.ToggleDensitySyncLockCommand.Execute(null);
        Assert.True(locked.Params.DensitySyncLocked);
        vm.Undo();
        Assert.False(locked.Params.DensitySyncLocked);
        vm.Redo();
        Assert.True(locked.Params.DensitySyncLocked);

        vm.HasImage = false;
        vm.CurrentFrame = vm.Frames[0];
        await WaitForFrame(vm);
        locked.IsSelected = true;
        vm.SyncDMaxCommand.Execute(null);
        Assert.Equal(sourceMax, target.Params.DMaxPerChannel);
        Assert.Equal(targetMin, target.Params.DMinPerChannel);
        Assert.Equal(targetMax, locked.Params.DMaxPerChannel);
        vm.SyncDMinCommand.Execute(null);
        Assert.Equal(sourceMin, target.Params.DMinPerChannel);
        Assert.Equal(targetMin, locked.Params.DMinPerChannel);
        vm.ApplyCalibrationToRoll();
        Assert.Equal(targetMax, locked.Params.DMaxPerChannel);
        Assert.Equal(targetMin, locked.Params.DMinPerChannel);

        Assert.True(await vm.SaveProjectAsync(saved));
        var reopened = Project.Load(saved);
        Assert.True(reopened.Frames[1].Params.DensitySyncLocked);
        Assert.False(reopened.Frames[2].Params.DensitySyncLocked);
    }

    [Fact]
    public async Task Calibration_box_tracks_fixed_scan_coordinates_after_crop_mirror_and_reopen()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "tracked-calibration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "scan.tif");
        string project = Path.Combine(folder, "source.ncproj");
        string saved = Path.Combine(folder, "saved.ncproj");
        TiffIO.ExportTiff16(Negative(0), path);
        Project.Save(project, new() { Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = [new() { SourcePath = path }] });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        vm.SetCalibrationRegion((.2, .3, .2, .2));
        vm.SetCrop((.1, .1, .5, .8));
        CheckBox(.2, .25, .4, .25);
        vm.FlipHorizontal();
        CheckBox(.4, .25, .4, .25);
        vm.FlipVertical();
        CheckBox(.4, .5, .4, .25);
        Assert.True(await vm.SaveProjectAsync(saved));
        await vm.OpenProjectAsync(saved);
        await WaitForFrame(vm);
        CheckBox(.4, .5, .4, .25);
        vm.ClearCrop();
        CheckBox(.6, .5, .2, .2);

        void CheckBox(double x, double y, double w, double h)
        {
            var box = Assert.IsType<ValueTuple<double, double, double, double>>(vm.VisibleCalibrationRegion);
            Assert.Equal(x, box.Item1, 12);
            Assert.Equal(y, box.Item2, 12);
            Assert.Equal(w, box.Item3, 12);
            Assert.Equal(h, box.Item4, 12);
        }
    }

    [Fact]
    public async Task Import_estimates_a_shared_calibration_box_without_cropping_the_frame()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "imported-calibration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "scan.tif");
        string saved = Path.Combine(folder, "saved.ncproj");
        TiffIO.ExportTiff16(FilmAutoCropTests.Perforated(false), path);
        using var vm = new MainViewModel();
        await vm.LoadRollAsync([path]);
        await WaitForFrame(vm);
        Assert.True(vm.HasCalibrationRegion);
        Assert.True(await vm.SaveProjectAsync(saved));
        var project = Project.Load(saved);
        Assert.Null(Assert.Single(project.Frames).Params.CropRect);
        Assert.True(project.Meta.CalibrationRegion.HasValue);
        var box = project.Meta.CalibrationRegion.Value;
        Assert.Equal(90, project.Meta.AutoCalibrationRegionPercent);
        Assert.InRange((box.X + box.W / 2) * 640, 324, 336);
        Assert.InRange((box.Y + box.H / 2) * 480, 234, 246);
        Assert.InRange(box.W * 640, 349 * .9, 371 * .9);

        int savedPreference = Settings.Current.AutoCalibrationRegionPercent;
        try
        {
            vm.AutoCalibrationRegionPercent = 100;
            var expanded = vm.VisibleCalibrationRegion!.Value;
            Assert.Equal(box.W / .9, expanded.W, 12);
            Assert.Equal(box.H / .9, expanded.H, 12);
            Assert.Equal(box.X + box.W / 2, expanded.X + expanded.W / 2, 12);
            Assert.Equal(box.Y + box.H / 2, expanded.Y + expanded.H / 2, 12);
            Assert.True(await vm.SaveProjectAsync(saved));
            await vm.OpenProjectAsync(saved);
            await WaitForFrame(vm);
            Assert.Equal(100m, vm.AutoCalibrationRegionPercent);

            var manual = (X: .2, Y: .2, W: .6, H: .6);
            vm.SetCalibrationRegion(manual);
            vm.AutoCalibrationRegionPercent = 80;
            var manualVisible = vm.VisibleCalibrationRegion!.Value;
            Assert.Equal(manual.X, manualVisible.X, 12);
            Assert.Equal(manual.W, manualVisible.W, 12);
        }
        finally
        {
            Settings.Current.AutoCalibrationRegionPercent = savedPreference;
            Settings.Save();
        }
    }

    [Fact]
    public async Task Calibration_area_matches_a_composition_crop_in_independent_automatic_calibration()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "calibration-area-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        const int offset = 24;
        var region = (X: 24d / 288, Y: 24d / 208, W: 240d / 288, H: 160d / 208);
        var selected = new List<Project.Frame>();
        var references = new List<Project.Frame>();
        for (int i = 0; i < 2; i++)
        {
            var film = Negative(i);
            var scan = new ImageBuffer(film.Width + 2 * offset, film.Height + 2 * offset);
            Array.Fill(scan.Data, 0.99f, 0, scan.Width * offset * 3);
            for (int y = 0; y < film.Height; y++)
            for (int x = 0; x < film.Width; x++)
            for (int c = 0; c < 3; c++)
            {
                int pixel = ((y + offset) * scan.Width + offset + x) * 3 + c;
                scan.Data[pixel] = x < 24 ? 0.95f : x < 72 ? (0.49f - c * 0.1f) * (1 - i * 0.07f)
                    : film.Data[(y * film.Width + x) * 3 + c] * 0.55f;
            }
            string selectedPath = Path.Combine(folder, $"scan-{i}.tif");
            TiffIO.ExportTiff16(scan, selectedPath);
            // Both projects open the same pixels. The reference applies a real composition crop.
            selected.Add(new() { SourcePath = selectedPath });
            references.Add(new() { SourcePath = selectedPath, Params = new() { CropRect = region } });
        }
        // A project saved by the per-frame implementation should recover its area as a roll setting.
        selected[1].Params.CalibrationRegion = (region.X, region.Y, region.W / 2, region.H);

        string scanProject = Path.Combine(folder, "scans.ncproj");
        string referenceProject = Path.Combine(folder, "references.ncproj");
        string savedProject = Path.Combine(folder, "saved.ncproj");
        Project.Save(scanProject, new() { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = selected });
        Project.Save(referenceProject, new() { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = references });
        using var scanVm = new MainViewModel();
        await scanVm.OpenProjectAsync(scanProject);
        await WaitForFrame(scanVm);
        Assert.Equal(selected[1].Params.CalibrationRegion, scanVm.VisibleCalibrationRegion);
        scanVm.SetCalibrationRegion(region);
        Assert.Equal(region, scanVm.VisibleCalibrationRegion);
        scanVm.Undo();
        Assert.Equal(selected[1].Params.CalibrationRegion, scanVm.VisibleCalibrationRegion);
        scanVm.Redo();
        Assert.Equal(region, scanVm.VisibleCalibrationRegion);
        scanVm.ShowCalibrationRegion = false;
        Assert.Null(scanVm.VisibleCalibrationRegion);
        Assert.True(await scanVm.SaveProjectAsync(savedProject));
        await scanVm.OpenProjectAsync(savedProject);
        await WaitForFrame(scanVm);
        Assert.Equal(region, Project.Load(savedProject).Meta.CalibrationRegion);
        Assert.All(scanVm.Frames, frame => Assert.Null(frame.Params.CalibrationRegion));
        Assert.All(scanVm.Frames, frame => Assert.Null(frame.Params.CropRect));

        using var referenceVm = new MainViewModel();
        await referenceVm.OpenProjectAsync(referenceProject);
        await WaitForFrame(referenceVm);
        scanVm.AutoInvertCurrentFrame();
        referenceVm.AutoInvertCurrentFrame();
        AssertEndpointsMatch();
        Assert.NotEqual(new[] { 2d, 2d, 2d }, scanVm.DMaxPerChannel);
        Assert.Equal(new[] { 2d, 2d, 2d }, scanVm.Frames[1].Params.DMaxPerChannel);

        await scanVm.AutoInvertFramesInRollAsync();
        await referenceVm.AutoInvertFramesInRollAsync();
        AssertEndpointsMatch();
        Assert.NotEqual(new[] { 2d, 2d, 2d }, scanVm.Frames[1].Params.DMaxPerChannel);

        scanVm.SetCalibrationRegion(null);
        Assert.True(await scanVm.SaveProjectAsync(savedProject));
        await scanVm.OpenProjectAsync(savedProject);
        await WaitForFrame(scanVm);
        Assert.False(scanVm.HasCalibrationRegion);

        void AssertEndpointsMatch()
        {
            Assert.Equal(referenceVm.DMinPerChannel, scanVm.DMinPerChannel);
            Assert.Equal(referenceVm.DMaxPerChannel, scanVm.DMaxPerChannel);
            for (int i = 0; i < referenceVm.Frames.Count; i++)
            {
                Assert.Equal(referenceVm.Frames[i].Params.DMinPerChannel, scanVm.Frames[i].Params.DMinPerChannel);
                Assert.Equal(referenceVm.Frames[i].Params.DMaxPerChannel, scanVm.Frames[i].Params.DMaxPerChannel);
            }
        }
    }

    [Fact]
    public async Task Roll_batch_matches_each_frames_auto_and_undoes_together()
    {
        string folder = Path.Combine(TestDataIsolation.Root, "auto-each-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var frames = new List<Project.Frame>();
        for (int index = 0; index < 3; index++)
        {
            string path = Path.Combine(folder, $"frame{index}.tif");
            if (index < 2)
                TiffIO.ExportTiff16(Negative(index), path);
            else
                File.WriteAllText(path, "unreadable TIFF");
            frames.Add(new()
            {
                SourcePath = path,
                Params = new()
                {
                    CropRect = (0.05 + 0.1 * index, 0.05, 0.7, 0.9),
                    SprocketEnabled = index == 0,
                    SprocketThreshold = index == 0 ? 0.9 : null,
                    ExposureEv = index + 0.25,
                    BlackPoint = WbMath.BlackSliderToPoint(0.1),
                    WhitePoint = WbMath.WhiteSliderToPoint(-0.1),
                },
            });
        }

        string project = Path.Combine(folder, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WaitForFrame(vm);
        Assert.Equal(3, vm.Frames.Count);
        var current = vm.CurrentFrame;

        void CancelOnProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(vm.LongTaskStatus) && vm.HasLongTask) vm.CancelLongTask();
        }
        vm.PropertyChanged += CancelOnProgress;
        await vm.AutoInvertFramesInRollAsync();
        vm.PropertyChanged -= CancelOnProgress;
        Assert.All(vm.Frames, f => Assert.Equal(new[] { 2d, 2d, 2d }, f.Params.DMaxPerChannel));
        Assert.False(vm.HasLongTask);

        vm.Frames[1].IsSelected = true;
        await vm.AutoInvertFramesInRollAsync();
        Assert.Same(current, vm.CurrentFrame);
        Assert.Equal(frames.Select(f => f.Params.CropRect), vm.Frames.Select(f => f.Params.CropRect));
        Assert.Equal(frames.Select(f => f.Params.ExposureEv), vm.Frames.Select(f => f.Params.ExposureEv));
        var batch = vm.Frames.Select(f => f.Params.Clone()).ToArray();
        Assert.NotEqual(batch[0].DMaxPerChannel, batch[1].DMaxPerChannel);
        Assert.Equal(batch[0].DMaxPerChannel, vm.DMaxPerChannel);
        Assert.Equal(frames[2].Params.BlackPoint, batch[2].BlackPoint);
        Assert.Equal(frames[2].Params.DMaxPerChannel, batch[2].DMaxPerChannel);
        Assert.True(vm.CanUndo);

        vm.Undo();
        await WaitForFrame(vm);
        Assert.All(vm.Frames, f => Assert.Equal(new[] { 2d, 2d, 2d }, f.Params.DMaxPerChannel));
        for (int index = 0; index < 2; index++)
        {
            if (!ReferenceEquals(vm.CurrentFrame, vm.Frames[index]))
            {
                // The command already saved the outgoing parameters. There is no bitmap backend
                // in this runner to refresh the outgoing thumbnail during selection.
                vm.HasImage = false;
                vm.CurrentFrame = vm.Frames[index];
                await WaitForFrame(vm);
            }
            vm.AutoInvertCurrentFrame();
            Assert.Equal(vm.DMinPerChannel, batch[index].DMinPerChannel);
            Assert.Equal(vm.DMaxPerChannel, batch[index].DMaxPerChannel);
            Assert.Equal(vm.CurrentFrame.Params.BlackPoint, batch[index].BlackPoint);
            Assert.Equal(vm.CurrentFrame.Params.WhitePoint, batch[index].WhitePoint);
        }
    }

    private static async Task WaitForFrame(MainViewModel vm)
    {
        for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy);
        await vm.ScheduledRenderTask;
    }

    private static ImageBuffer Negative(int index)
    {
        var pixels = new ImageBuffer(240, 160);
        for (int y = 0; y < pixels.Height; y++)
        for (int x = 0; x < pixels.Width; x++)
        {
            float t = x < 8 || x >= pixels.Width - 8 ? 1
                : 0.12f + (0.58f + 0.16f * index) * x / pixels.Width * (0.6f + 0.4f * y / pixels.Height);
            int offset = 3 * (y * pixels.Width + x);
            pixels.Data[offset] = 0.74f * t;
            pixels.Data[offset + 1] = 0.53f * t;
            pixels.Data[offset + 2] = (0.33f + 0.07f * index) * t;
        }
        return pixels;
    }
}
