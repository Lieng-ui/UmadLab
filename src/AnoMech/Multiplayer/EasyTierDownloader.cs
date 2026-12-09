using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AnoMech.Core;

namespace AnoMech.Multiplayer;

public enum EasyTierDownloadState
{
    NotInstalled,
    Downloading,
    Verifying,
    Ready,
    Failed,
}

// Downloads, SHA256-verifies, and extracts only easytier-core.exe and Packet.dll (v2.6.4) on first use.
public sealed class EasyTierDownloader : IDisposable
{
    private sealed record DownloadSource(string Url, string ExpectedZipSha256, long ExpectedZipBytes);

    public const string Version = "v2.6.4";
    public const string LiteZipRepoTag = "v0.3.2.1";
    public const string LiteZipFileName = "easytier-windows-x86_64-v2.6.4-lite.zip";
    public const long ExpectedLiteZipBytes = 9_951_829L;
    public const string ExpectedLiteZipSha256 = "97F42762AECDD57AFC249D5A52926247B0A1707814665F50CA39B2D516543CC3";

    public const long ExpectedZipBytes = 32_657_720L;
    public const long ExpectedExeBytes = 24_395_776L;
    public const long ExpectedPacketDllBytes = 220_032L;
    public const string ExpectedZipSha256 = "27AF91E270E554709B048BD32327FEFD2DFCE5062AE1E8701AF7550C6F525F84";
    public const string ExpectedExeSha256 = "DA7EB2D24B5416F3D3407636949E964A0750E3F9DC53A828CB6799A57EAD445D";
    public const string ExpectedPacketDllSha256 = "C7C03A87EAC7243CCBE331554624B18803010B740E311FC8CFDDB573096EACAC";

    private const string UpstreamReleaseUrl =
        "https://github.com/EasyTier/EasyTier/releases/download/v2.6.4/easytier-windows-x86_64-v2.6.4.zip";

    private static IReadOnlyList<DownloadSource> BuildDownloadSources()
    {
        var sources = new List<DownloadSource>(7)
        {
            new($"https://cdn.jsdelivr.net/gh/Lieng-ui/UmadLab@{LiteZipRepoTag}/runtime/{LiteZipFileName}", ExpectedLiteZipSha256, ExpectedLiteZipBytes),
            new($"https://fastly.jsdelivr.net/gh/Lieng-ui/UmadLab@{LiteZipRepoTag}/runtime/{LiteZipFileName}", ExpectedLiteZipSha256, ExpectedLiteZipBytes),
        };
        var appVersion = PluginBuildInfo.Version;
        if (!string.IsNullOrWhiteSpace(appVersion)
            && !string.Equals(appVersion, "unknown", StringComparison.OrdinalIgnoreCase)
            && !string.Equals($"v{appVersion}", LiteZipRepoTag, StringComparison.OrdinalIgnoreCase))
        {
            sources.Add(new DownloadSource(
                $"https://cdn.jsdelivr.net/gh/Lieng-ui/UmadLab@v{appVersion}/runtime/{LiteZipFileName}",
                ExpectedLiteZipSha256,
                ExpectedLiteZipBytes));
        }

        sources.Add(new DownloadSource("https://gh-proxy.com/" + UpstreamReleaseUrl, ExpectedZipSha256, ExpectedZipBytes));
        sources.Add(new DownloadSource("https://hk.gh-proxy.com/" + UpstreamReleaseUrl, ExpectedZipSha256, ExpectedZipBytes));
        sources.Add(new DownloadSource("https://ghfast.top/" + UpstreamReleaseUrl, ExpectedZipSha256, ExpectedZipBytes));
        sources.Add(new DownloadSource(UpstreamReleaseUrl, ExpectedZipSha256, ExpectedZipBytes));
        return sources;
    }

    private static readonly TimeSpan MirrorConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MirrorTotalTimeout = TimeSpan.FromSeconds(120);
    private const int CopyBufferBytes = 65536;

    private readonly object gate = new();
    private readonly HttpClient http;
    private Task<string>? inflightTask;
    private CancellationTokenSource? activeCts;
    private bool disposed;

    private volatile EasyTierDownloadState state;
    private long downloadedBytes;
    private long totalBytes;
    private volatile string? error;

    public EasyTierDownloader()
    {
        var baseConfigDir = Plugin.PluginInterface?.ConfigDirectory.FullName
                            ?? Path.Combine(AppContext.BaseDirectory, "config");
        RootDirectory = Path.Combine(baseConfigDir, "easytier");
        InstallDirectory = Path.Combine(RootDirectory, Version);

        http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("UmadLab-EasyTier-Updater/1.0");

        if (HasMatchingSizeBinary())
        {
            state = EasyTierDownloadState.Ready;
            totalBytes = ExpectedExeBytes + ExpectedPacketDllBytes;
            downloadedBytes = totalBytes;
        }
        else
        {
            state = EasyTierDownloadState.NotInstalled;
        }
    }

    public string RootDirectory { get; }
    public string InstallDirectory { get; }
    public string BinaryPath => Path.Combine(InstallDirectory, "easytier-core.exe");
    public string PacketDllPath => Path.Combine(InstallDirectory, "Packet.dll");

    public EasyTierDownloadState State => state;
    public long DownloadedBytes => Interlocked.Read(ref downloadedBytes);
    public long TotalBytes => Interlocked.Read(ref totalBytes);

    public float Progress
    {
        get
        {
            var total = TotalBytes;
            if (total <= 0) return 0f;
            return Math.Clamp((float)DownloadedBytes / total, 0f, 1f);
        }
    }

    public string? Error => error;
    public bool IsReady => state == EasyTierDownloadState.Ready && File.Exists(BinaryPath) && File.Exists(PacketDllPath);
    public bool IsBusy => state is EasyTierDownloadState.Downloading or EasyTierDownloadState.Verifying;

    public bool HasInstalledFiles
    {
        get
        {
            try
            {
                return Directory.Exists(RootDirectory)
                       && (File.Exists(BinaryPath)
                           || File.Exists(PacketDllPath)
                           || Directory.GetFileSystemEntries(RootDirectory).Length > 0);
            }
            catch
            {
                return false;
            }
        }
    }

    private bool HasMatchingSizeBinary()
    {
        try
        {
            var exeInfo = new FileInfo(BinaryPath);
            var pktInfo = new FileInfo(PacketDllPath);
            return exeInfo.Exists && exeInfo.Length == ExpectedExeBytes
                   && pktInfo.Exists && pktInfo.Length == ExpectedPacketDllBytes;
        }
        catch
        {
            return false;
        }
    }

    public Task<string> EnsureAvailableAsync(CancellationToken ct, bool forceRedownload = false)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (inflightTask is { IsCompleted: false } running)
                return running;

            activeCts?.Dispose();
            activeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = activeCts.Token;
            var task = Task.Run(() => EnsureAvailableCoreAsync(token, forceRedownload), CancellationToken.None);
            inflightTask = task;
            return task;
        }
    }

    private async Task<string> EnsureAvailableCoreAsync(CancellationToken ct, bool forceRedownload)
    {
        var zipPartPath = Path.Combine(InstallDirectory, $"easytier-{Version}.zip.part");
        var exePartPath = Path.Combine(InstallDirectory, "easytier-core.exe.part");
        var pktPartPath = Path.Combine(InstallDirectory, "Packet.dll.part");

        try
        {
            if (!forceRedownload && File.Exists(BinaryPath) && File.Exists(PacketDllPath))
            {
                state = EasyTierDownloadState.Verifying;
                error = null;
                var existingExeHash = await ComputeSha256Async(BinaryPath, ct).ConfigureAwait(false);
                var existingPktHash = await ComputeSha256Async(PacketDllPath, ct).ConfigureAwait(false);
                if (string.Equals(existingExeHash, ExpectedExeSha256, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existingPktHash, ExpectedPacketDllSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Exchange(ref totalBytes, ExpectedExeBytes + ExpectedPacketDllBytes);
                    Interlocked.Exchange(ref downloadedBytes, ExpectedExeBytes + ExpectedPacketDllBytes);
                    state = EasyTierDownloadState.Ready;
                    return BinaryPath;
                }

                DiagnosticLog.Warn($"[EasyTier] Cached file checksum mismatch (exe={existingExeHash}, pkt={existingPktHash}); deleting and re-downloading.");
                TryDeleteFile(BinaryPath);
                TryDeleteFile(PacketDllPath);
            }

            Directory.CreateDirectory(InstallDirectory);
            error = null;

            foreach (var source in BuildDownloadSources())
            {
                ct.ThrowIfCancellationRequested();
                TryDeleteFile(zipPartPath);
                TryDeleteFile(exePartPath);
                TryDeleteFile(pktPartPath);

                try
                {
                    state = EasyTierDownloadState.Downloading;
                    Interlocked.Exchange(ref downloadedBytes, 0);
                    Interlocked.Exchange(ref totalBytes, source.ExpectedZipBytes);

                    DiagnosticLog.Info($"[EasyTier] Downloading {Version} from {source.Url}");
                    await DownloadWithTimeoutAsync(source.Url, zipPartPath, ct).ConfigureAwait(false);

                    state = EasyTierDownloadState.Verifying;
                    var zipHash = await ComputeSha256Async(zipPartPath, ct).ConfigureAwait(false);
                    if (!string.Equals(zipHash, source.ExpectedZipSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        DiagnosticLog.Warn($"[EasyTier] ZIP checksum mismatch from {source.Url} ({zipHash}); trying next mirror.");
                        continue;
                    }

                    ExtractRequiredFilesOnly(zipPartPath, exePartPath, pktPartPath);

                    var exeHash = await ComputeSha256Async(exePartPath, ct).ConfigureAwait(false);
                    if (!string.Equals(exeHash, ExpectedExeSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        DiagnosticLog.Warn($"[EasyTier] Extracted binary checksum mismatch ({exeHash}); trying next mirror.");
                        continue;
                    }

                    var pktHash = await ComputeSha256Async(pktPartPath, ct).ConfigureAwait(false);
                    if (!string.Equals(pktHash, ExpectedPacketDllSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        DiagnosticLog.Warn($"[EasyTier] Extracted Packet.dll checksum mismatch ({pktHash}); trying next mirror.");
                        continue;
                    }

                    File.Move(exePartPath, BinaryPath, overwrite: true);
                    File.Move(pktPartPath, PacketDllPath, overwrite: true);
                    TryDeleteFile(zipPartPath);
                    CleanupOldVersionDirectories();

                    Interlocked.Exchange(ref totalBytes, ExpectedExeBytes + ExpectedPacketDllBytes);
                    Interlocked.Exchange(ref downloadedBytes, ExpectedExeBytes + ExpectedPacketDllBytes);
                    state = EasyTierDownloadState.Ready;
                    error = null;
                    DiagnosticLog.Info($"[EasyTier] Installed verified {Version} files to {InstallDirectory}");
                    return BinaryPath;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Warn($"[EasyTier] Mirror failed ({source.Url}): {ex.Message}");
                }
            }

            state = EasyTierDownloadState.Failed;
            error = "下载 EasyTier 组件失败，请检查网络连接后重试。";
            throw new InvalidOperationException(error);
        }
        catch (OperationCanceledException)
        {
            state = HasMatchingSizeBinary() ? EasyTierDownloadState.Ready : EasyTierDownloadState.NotInstalled;
            error = null;
            throw;
        }
        finally
        {
            TryDeleteFile(zipPartPath);
            TryDeleteFile(exePartPath);
            TryDeleteFile(pktPartPath);
            lock (gate)
            {
                activeCts?.Dispose();
                activeCts = null;
                inflightTask = null;
            }
        }
    }

    private async Task DownloadWithTimeoutAsync(string url, string destinationPath, CancellationToken ct)
    {
        using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        totalCts.CancelAfter(MirrorTotalTimeout);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
        connectCts.CancelAfter(MirrorConnectTimeout);

        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength is > 0)
            Interlocked.Exchange(ref totalBytes, contentLength.Value);

        await using var remoteStream = await response.Content.ReadAsStreamAsync(totalCts.Token).ConfigureAwait(false);
        await using var fileStream = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            CopyBufferBytes,
            useAsync: true);

        var buffer = new byte[CopyBufferBytes];
        while (true)
        {
            var read = await remoteStream.ReadAsync(buffer, totalCts.Token).ConfigureAwait(false);
            if (read == 0) break;
            await fileStream.WriteAsync(buffer.AsMemory(0, read), totalCts.Token).ConfigureAwait(false);
            Interlocked.Add(ref downloadedBytes, read);
        }
        await fileStream.FlushAsync(totalCts.Token).ConfigureAwait(false);
    }

    private static void ExtractRequiredFilesOnly(string zipPath, string exePartPath, string pktPartPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? coreEntry = null;
        ZipArchiveEntry? pktEntry = null;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (string.Equals(normalized, "easytier-core.exe", StringComparison.OrdinalIgnoreCase)
                || normalized.EndsWith("/easytier-core.exe", StringComparison.OrdinalIgnoreCase))
            {
                coreEntry = entry;
            }
            else if (string.Equals(normalized, "Packet.dll", StringComparison.OrdinalIgnoreCase)
                     || normalized.EndsWith("/Packet.dll", StringComparison.OrdinalIgnoreCase))
            {
                pktEntry = entry;
            }
        }

        if (coreEntry == null)
            throw new InvalidDataException("ZIP 压缩包中未找到 easytier-core.exe。");
        if (pktEntry == null)
            throw new InvalidDataException("ZIP 压缩包中未找到 Packet.dll。");

        ExtractEntryToFile(coreEntry, exePartPath);
        ExtractEntryToFile(pktEntry, pktPartPath);
    }

    private static void ExtractEntryToFile(ZipArchiveEntry entry, string destinationPath)
    {
        using var src = entry.Open();
        using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferBytes);
        src.CopyTo(dst);
    }

    private void CleanupOldVersionDirectories()
    {
        try
        {
            if (!Directory.Exists(RootDirectory)) return;
            foreach (var dir in Directory.GetDirectories(RootDirectory))
            {
                if (!string.Equals(Path.GetFileName(dir), Version, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // best-effort cleanup of older versions
        }
    }

    public string? Uninstall()
    {
        Cancel();
        try
        {
            if (Directory.Exists(RootDirectory))
                Directory.Delete(RootDirectory, recursive: true);

            state = EasyTierDownloadState.NotInstalled;
            Interlocked.Exchange(ref downloadedBytes, 0);
            Interlocked.Exchange(ref totalBytes, 0);
            error = null;
            DiagnosticLog.Info("[EasyTier] Uninstalled component.");
            return null;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Warn($"[EasyTier] Uninstall failed: {ex.Message}");
            return "卸载失败：组件文件正在被占用，请稍后重试。";
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // best-effort cleanup of temp/corrupt artifacts
        }
    }

    public void Cancel()
    {
        lock (gate)
        {
            try
            {
                activeCts?.Cancel();
            }
            catch
            {
                // ignore cancellation races
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { activeCts?.Cancel(); } catch { /* ignore */ }
            activeCts?.Dispose();
            activeCts = null;
        }
        http.Dispose();
    }
}
