using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Starward.Core.HoYoPlay;
using Starward.GameInstall.Model;
using Starward.GameInstall.Service;
using System.Text.Json;
using Starward.Setup.Core;

namespace Starward.GameInstall.Step;

internal class PackageUpdateStep : PackageStepBase
{

    private readonly ILogger<PackageUpdateStep> _logger;

    public PackageUpdateStep(GameInstallContext context, IServiceProvider serviceProvider) : base(context, serviceProvider)
    {
        _logger = serviceProvider.GetRequiredService<ILogger<PackageUpdateStep>>();
    }


    private GamePackage _package;

    private List<GamePackageFile> _gamePackages;

    private List<GamePackageFile> _audioPackages;

    private List<GamePackageFile> _packageFiles;



    public override async Task PrepareAsync(CancellationToken cancellation = default)
    {
        if (_context.GameConfig.DefaultDownloadMode is not DownloadMode.DOWNLOAD_MODE_FILE)
        {
            _logger.LogWarning("Not support download mode DOWNLOAD_MODE_FILE.");
            throw new NotSupportedException($"Game ({_context.GameId.Id}, {_context.GameId.GameBiz}) not support download mode DOWNLOAD_MODE_FILE.");
        }
        _package ??= (await _hoYoPlayService.GetGamePackageAsync(_context.GameId, cancellation).ConfigureAwait(false)).EnsureNotNull(_context.GameId);
        if (_package.Main is null)
        {
            _logger.LogWarning("Main package resource is null.");
            throw new NotSupportedException($"Main package resource of game ({_context.GameId.Id}, {_context.GameId.GameBiz}) is null.");
        }
        string? localVersion = _context.ConfigIni.GameVersion?.ToString();
        GamePackageResource resource = _package.Main.Patches.FirstOrDefault(x => x.Version == localVersion) ?? _package.Main.Major!;
        (_gamePackages, _audioPackages) = GameResourceService.GetDownloadPackageFiles(resource, _context.AudioLanguage);
        _packageFiles = [.. _gamePackages, .. _audioPackages];
        _logger.LogInformation("Update package resource version: {version}, file count: {count}.", resource.Version, _packageFiles.Count);
    }



    protected override async Task ExecuteInternalAsync(CancellationToken cancellation = default)
    {
        await MoveCachedResourceAsync(cancellation).ConfigureAwait(false);

        long totalSize = _packageFiles.Sum(x => x.Size);

        _context.ClearProgress();
        _context.Step = RunnerStep.Downloading;
        _context.ProgressDisplay = ProgressDisplay.NetworkSpeed | ProgressDisplay.NetworkBytes;
        _context.NetworkTotalBytes = totalSize;
        _logger.LogInformation("Start downloading {count} package files, total: {totalSize} bytes.", _packageFiles.Count, totalSize);

        await _polly.ForEachAsync(_packageFiles, _context.DownloadParallelism, cancellation, async (item, token) =>
        {
            string path = Path.Combine(_context.InstallPath, Helper.GetUrlFileName(item.Url));
            await DownloadFileAndVerifyAsync(path, item.Url, item.Size, item.MD5, token).ConfigureAwait(false);
        }).ConfigureAwait(false);

        _context.ClearProgress();
        _context.Step = RunnerStep.Patching;
        _context.ProgressDisplay = ProgressDisplay.Progress;
        double ratio = _gamePackages.Sum(x => x.Size) / (double)totalSize / 2;
        await ExtractPackagesAsync(_gamePackages, ratio, cancellation).ConfigureAwait(false);
        await PatchDiffFilesAsync(ratio, cancellation).ConfigureAwait(false);

        foreach (GamePackageFile package in _audioPackages)
        {
            ratio = package.Size / (double)totalSize / 2;
            await ExtractPackagesAsync([package], ratio, cancellation).ConfigureAwait(false);
            await PatchDiffFilesAsync(ratio, cancellation).ConfigureAwait(false);
        }

        _context.ClearProgress();
        _context.Step = RunnerStep.Cleaning;
        _context.ProgressDisplay = ProgressDisplay.None;
        DeletePackageFiles(_packageFiles);
    }



    protected override Task PostAsync(CancellationToken cancellation = default)
    {
        if (_package.Main.Major is not null && Version.TryParse(_package.Main.Major.Version, out Version? version))
        {
            _context.ConfigIni.GameVersion = version;
            _logger.LogInformation("Set game version to {version}.", version);
        }
        _context.ConfigIni.Settings.Remove("predownload");
        return Task.CompletedTask;
    }


    private async Task PatchDiffFilesAsync(double percentRatio, CancellationToken cancellation = default)
    {
        Lock lockObj = new();

        string hdifffiles = Path.Combine(_context.InstallPath, "hdifffiles.txt");
        if (File.Exists(hdifffiles))
        {
            using FileStream fs = File.OpenRead(hdifffiles);
            List<HDiffFile?> hdiffFiles = await JsonSerializer.DeserializeAsyncEnumerable<HDiffFile>(fs, true, null, cancellation).ToListAsync(cancellation).ConfigureAwait(false);
            if (hdiffFiles.Count > 0)
            {
                _logger.LogInformation("Patch {count} files by hdifffiles.txt.", hdiffFiles.Count);
                double increase = percentRatio / hdiffFiles.Count;
                await Parallel.ForEachAsync(hdiffFiles, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, _context.PatchParallelism),
                    CancellationToken = cancellation,
                }, async (item, token) =>
                {
                    if (item is null)
                    {
                        return;
                    }
                    string target = GamePathBoundary.Resolve(_context.InstallPath, item.RemoteName);
                    string diff = target + ".hdiff";
                    try
                    {
                        await PatchFileAsync(target, diff, target, token).ConfigureAwait(false);
                        if (File.Exists(diff))
                        {
                            File.Delete(diff);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Patch file failed, path: {path}.", target);
                        throw;
                    }
                    lock (lockObj)
                    {
                        _context.PercentProgress += increase;
                    }
                }).ConfigureAwait(false);
            }
            File.Delete(hdifffiles);
        }

        string hdiffmap = Path.Combine(_context.InstallPath, "hdiffmap.json");
        if (File.Exists(hdiffmap))
        {
            string content = await File.ReadAllTextAsync(hdiffmap, cancellation).ConfigureAwait(false);
            DiffMap? diffMap = JsonSerializer.Deserialize<DiffMap>(content);
            if (diffMap?.DiffMapItems is { Count: > 0 } diffMapItems)
            {
                _logger.LogInformation("Patch {count} files by hdiffmap.json.", diffMapItems.Count);
                double increase = percentRatio / diffMapItems.Count;
                await Parallel.ForEachAsync(diffMapItems, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, _context.PatchParallelism),
                    CancellationToken = cancellation,
                }, async (item, token) =>
                {
                    string source = GamePathBoundary.Resolve(_context.InstallPath, item.SourceFileName);
                    string target = GamePathBoundary.Resolve(_context.InstallPath, item.TargetFileName);
                    string diff = GamePathBoundary.Resolve(_context.InstallPath, item.PatchFileName);
                    try
                    {
                        await PatchFileAsync(source, diff, target, token, item.TargetFileSize, item.TargetFileMd5).ConfigureAwait(false);
                        if (File.Exists(diff))
                        {
                            File.Delete(diff);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Patch file failed, target: {target}.", target);
                        throw;
                    }
                    lock (lockObj)
                    {
                        _context.PercentProgress += increase;
                    }
                }).ConfigureAwait(false);
            }
            File.Delete(hdiffmap);
        }

        string delete = Path.Combine(_context.InstallPath, "deletefiles.txt");
        if (File.Exists(delete))
        {
            string[] lines = await File.ReadAllLinesAsync(delete, cancellation).ConfigureAwait(false);
            _logger.LogInformation("Delete {count} files by deletefiles.txt.", lines.Count(x => !string.IsNullOrWhiteSpace(x)));
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                cancellation.ThrowIfCancellationRequested();
                string target = GamePathBoundary.Resolve(_context.InstallPath, line);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }
                HardLinkService.DeleteGameFileItem(target);
            }
            File.Delete(delete);
        }
    }


    private async Task PatchFileAsync(string source, string diff, string target, CancellationToken cancellation, long? expectedSize = null, string? expectedMd5 = null)
    {
        if (expectedSize is { } size && !string.IsNullOrWhiteSpace(expectedMd5) &&
            await HashService.CheckFileMD5Async(target, size, expectedMd5, cancellation).ConfigureAwait(false)) return;
        if (!File.Exists(diff) && File.Exists(target)) return;
        if (!File.Exists(source) || !File.Exists(diff))
        {
            throw new FileNotFoundException("更新所需的源文件或差分文件缺失。", !File.Exists(source) ? source : diff);
        }
        string tmp = target + ".tmp";
        try
        {
            using FileStream fs_source = File.OpenRead(source);
            using FileStream fs_diff = File.OpenRead(diff);
            using FileStream fs_target = File.Create(tmp);
            await HPatch.HPatch.PatchAsync(fs_source, fs_diff, fs_target, cancellation);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Patch failed, target: {target}.", target);
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
            throw;
        }
        if (expectedSize is { } expected && !string.IsNullOrWhiteSpace(expectedMd5) &&
            !await HashService.CheckFileMD5Async(tmp, expected, expectedMd5, cancellation).ConfigureAwait(false))
        {
            File.Delete(tmp);
            throw new InvalidDataException("差分合并结果校验失败。");
        }
        File.Move(tmp, target, true);
        if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(source);
            HardLinkService.DeleteGameFileItem(source);
        }
        if (await HashService.GetFileMD5Async(target, cancellation).ConfigureAwait(false) is string md5)
        {
            HardLinkService.InsertGameFileItem(_context.GameId, target, new FileInfo(target).Length, md5);
        }
    }


}
