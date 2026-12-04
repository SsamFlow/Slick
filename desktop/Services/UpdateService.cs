using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;

namespace Slick.Services;

public enum UpdateState
{
    Idle, Checking, Current, Available, Downloading, WaitingForPresentation,
    Applying, ManualInstall, Error
}

// All public operations and event handlers are called on the WPF dispatcher.
public sealed class UpdateService : IDisposable
{
    private const string ReleaseUrl = "https://api.github.com/repos/SsamFlow/Slick/releases/latest";
    private const string ReleasePage = "https://github.com/SsamFlow/Slick/releases/";
    private const string ExeName = "Slick.exe";
    private const string PortableZipName = "Slick-portable-win-x64.zip";
    private const string ChecksumsName = "SHA256SUMS.txt";
    private const string SignatureName = ChecksumsName + ".sig";
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEd94zNnQMPQNhRspU6CpLBjkooZnvgwoya0lwwGjCAk4iHTHwicWdu9p6BmlTmnHTJHbg10xAHwYGvN8qpkVqig==";
    private const string SignatureError = "업데이트 파일 서명을 확인하지 못했어요 · 릴리스 페이지에서 직접 받아 주세요";
    private const string InstallMessage = "새 버전으로 바꾸는 중이에요";

    /// <summary>Asset: 설치본은 Slick.exe, 포터블은 Slick-portable-win-x64.zip.</summary>
    private sealed record Release(Version Version, Uri Page, Uri? Asset, Uri? Checksums, Uri? Signature);

    public static Version CurrentVersion { get; } =
        Version.Parse(typeof(UpdateService).Assembly.GetName().Version!.ToString(3));

    private readonly HttpClient _http = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Func<bool> _autoUpdate;
    private readonly Func<bool> _isPresenting;
    private readonly Action<string> _showToast;
    private readonly Action _shutdown;
    private readonly string _exePath = Environment.ProcessPath!;
    private readonly string _directory;
    private readonly Task _initialized;
    // 포터블은 Slick.exe만 바꾸면 exe 옆 네이티브 DLL(.NET 패치 버전마다 다름)과 어긋날 수 있어
    // 릴리스의 포터블 압축 파일로 폴더의 Slick 파일 전체를 바꿔요(portable.txt·Slick-data는 그대로).
    private readonly bool _portable = InstallPaths.IsPortable;

    private Release? _release;
    private Version? _notifiedVersion;
    private Version? _failedInstallVersion;
    private string? _verifiedHash;
    private bool _manualInstallRequested;
    private bool _busy;
    private bool _showCheckError;
    private bool _disposed;

    private string AssetName => _portable ? PortableZipName : ExeName;
    private string DownloadPath => Path.Combine(_directory, "download", AssetName);
    /// <summary>포터블: 압축을 푼 곳. 안에 Slick\Slick.exe와 DLL이 있어요.</summary>
    private string StagedDirectory => Path.Combine(_directory, "download", "portable");
    private string StagedExe => Path.Combine(StagedDirectory, InstallPaths.AppName, ExeName);
    private string BackupPath => _exePath + ".old";
    /// <summary>포터블: 바꾸기 전 파일을 옮겨 두는 곳(사용자 폴더에 .old를 남기지 않아요).</summary>
    private string PortableBackupDirectory => Path.Combine(_directory, "backup");
    private string FailurePath => Path.Combine(_directory, "failure.txt");

    public UpdateState State { get; private set; }
    public Version? AvailableVersion => _release?.Version;
    public DateTimeOffset? LastChecked { get; private set; }
    public int? DownloadPercent { get; private set; }
    public string? ErrorDetail { get; private set; }
    public bool CanCheck => !_busy;
    public bool CanInstall => !_busy && _release is not null &&
        State is not (UpdateState.WaitingForPresentation or UpdateState.ManualInstall);

    public event Action? Changed;
    public event Action<int?>? DownloadProgress;
    public event Action<Version>? UpdateAvailable;
    public event Action<string, bool>? Log;

    public UpdateService(Func<bool> autoUpdate, Func<bool> isPresenting, Action<string> showToast, Action shutdown)
    {
        _autoUpdate = autoUpdate;
        _isPresenting = isPresenting;
        _showToast = showToast;
        _shutdown = shutdown;

        // 설치본: %LOCALAPPDATA%\Slick\updates\<exe 경로 해시>, 포터블: Slick-data\updates (InstallPaths 한곳에서 정해요).
        _directory = InstallPaths.UpdatesDirectory(_exePath)
            ?? Path.Combine(InstallPaths.TempDirectory, "Slick-updates",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_exePath.ToUpperInvariant()))));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Slick-Updater");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _initialized = CleanAfterRestartAsync(_stop.Token);
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(6);
            await CheckAsync(manual: false);
        };
        _timer.Start();
    }

    public async Task CheckAsync(bool manual)
    {
        if (_disposed) return;
        if (_busy)
        {
            if (State == UpdateState.Checking && manual)
                _showCheckError = true;
            return;
        }

        _busy = true;
        _showCheckError = manual;
        UpdateState previous = State;
        string? previousError = ErrorDetail;
        CancellationToken stop = _stop.Token;
        try
        {
            await _initialized;
            previous = State;
            previousError = ErrorDetail;
            if (manual)
                SetState(UpdateState.Checking);

            Release? release;
            try
            {
                release = await FetchLatestAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                Log?.Invoke($"새 버전을 확인하지 못했어요. {ex.Message}", false);
                if (_showCheckError)
                    SetState(UpdateState.Error, "인터넷 연결을 확인하고 다시 시도해 주세요.");
                else
                    SetState(previous, previousError);
                return;
            }
            finally
            {
                LastChecked = DateTimeOffset.Now;
            }

            if (release?.Version != _release?.Version || release?.Asset != _release?.Asset ||
                release?.Checksums != _release?.Checksums || release?.Signature != _release?.Signature)
            {
                _verifiedHash = null;
                _manualInstallRequested = false;
            }

            _release = release;
            if (release is null)
            {
                SetState(UpdateState.Current);
                return;
            }

            if (_failedInstallVersion == release.Version && !_manualInstallRequested)
            {
                SetState(UpdateState.Error, "지난번에 바꾸지 못했어요. 지금 업데이트를 눌러 다시 시도할 수 있어요.");
                return;
            }

            if (previous == UpdateState.ManualInstall && _verifiedHash is not null)
            {
                SetState(UpdateState.ManualInstall);
                return;
            }

            SetState(UpdateState.Available);
            if (_autoUpdate() || _manualInstallRequested)
                await DownloadAndApplyAsync(stop);
            else
                NotifyAvailable();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            FinishOperation();
        }
    }

    public async Task InstallAsync()
    {
        if (_disposed || !CanInstall) return;
        _busy = true;
        _manualInstallRequested = true;
        CancellationToken stop = _stop.Token;
        try
        {
            await DownloadAndApplyAsync(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            FinishOperation();
        }
    }

    public async Task ContinueAsync()
    {
        if (_disposed || State != UpdateState.WaitingForPresentation || _busy) return;
        if (!_manualInstallRequested && !_autoUpdate())
        {
            SetState(UpdateState.Available);
            NotifyAvailable();
            return;
        }
        if (_isPresenting()) return;

        _busy = true;
        CancellationToken stop = _stop.Token;
        try
        {
            await DownloadAndApplyAsync(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            FinishOperation();
        }
    }

    public void AutoUpdateChanged()
    {
        if (_busy) return;
        if (State == UpdateState.WaitingForPresentation)
            _ = ContinueAsync();
        else if (_autoUpdate() && State == UpdateState.Available)
            _ = CheckAsync(manual: false);
    }

    public void OpenReleaseNotes()
    {
        if (_release is { } release)
            OpenInShell(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true });
    }

    public void ShowDownloadedFile()
    {
        if (State != UpdateState.ManualInstall) return;
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            Arguments = $"/select,\"{DownloadPath}\"",
            UseShellExecute = false
        };
        OpenInShell(info);
    }

    private void OpenInShell(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
        }
        catch (Exception ex)
        {
            Log?.Invoke(ex.Message, false);
            SetState(State, "열지 못했어요. 다시 시도해 주세요.");
        }
    }

    private async Task<Release?> FetchLatestAsync(CancellationToken stop)
    {
        using var response = await _http.GetAsync(ReleaseUrl, stop);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop));
        JsonElement root = json.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out Version? version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("릴리스 버전 형식이 올바르지 않아요.");
        if (version <= CurrentVersion) return null;

        Uri page = ReadReleaseUri(root, "html_url", $"tag/{tag}")
            ?? throw new InvalidDataException("릴리스 주소를 확인하지 못했어요.");
        // 포터블은 포터블 압축 파일만 받아요(Slick.exe는 네이티브 DLL을 %TEMP%에 풀어요).
        string assetName = AssetName;
        Uri? download = null;
        Uri? checksums = null;
        Uri? signature = null;
        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            string? name = asset.GetProperty("name").GetString();
            if (name == assetName)
                download = ReadReleaseUri(asset, "browser_download_url", $"download/{tag}/{assetName}");
            else if (name == ChecksumsName)
                checksums = ReadReleaseUri(asset, "browser_download_url", $"download/{tag}/{ChecksumsName}");
            else if (name == SignatureName)
                signature = ReadReleaseUri(asset, "browser_download_url", $"download/{tag}/{SignatureName}");
        }

        return new Release(version, page, download, checksums, signature);
    }

    private static Uri? ReadReleaseUri(JsonElement element, string property, string suffix)
    {
        string expected = ReleasePage + suffix;
        return element.TryGetProperty(property, out JsonElement value) &&
            string.Equals(value.GetString(), expected, StringComparison.OrdinalIgnoreCase)
            ? new Uri(expected) : null;
    }

    private async Task DownloadAndApplyAsync(CancellationToken stop)
    {
        Release release = _release!;
        try
        {
            if (_verifiedHash is null)
            {
                if (release.Checksums is null || release.Signature is null)
                    throw new InvalidDataException(SignatureError);
                if (release.Asset is null)
                    throw new InvalidDataException(_portable
                        ? "릴리스에 포터블 압축 파일이 없어요. 릴리스 페이지에서 직접 받아 주세요."
                        : "릴리스에 Slick.exe가 없어요.");

                DownloadPercent = null;
                SetState(UpdateState.Downloading);
                var progress = new Progress<int?>(percent =>
                {
                    if (_disposed || State != UpdateState.Downloading) return;
                    DownloadPercent = percent;
                    DownloadProgress?.Invoke(percent);
                });
                _verifiedHash = await Task.Run(() => DownloadAsync(release, progress, stop), stop);
            }

            if (!_manualInstallRequested && !_autoUpdate())
            {
                SetState(UpdateState.Available);
                NotifyAvailable();
                return;
            }
            if (!CanWriteExecutableDirectory())
            {
                SetState(UpdateState.ManualInstall);
                Log?.Invoke("설치 폴더에 쓸 수 없어 내려받은 파일을 사용할 수 있게 했어요.", false);
                _showToast("내려받은 파일은 설정에서 열 수 있어요");
                return;
            }
            if (_isPresenting())
            {
                SetState(UpdateState.WaitingForPresentation);
                return;
            }

            SetState(UpdateState.Applying);
            _showToast(InstallMessage);
            await Task.Delay(1000, stop);
            if (MayApply())
                await StartInstallerAsync(release.Version, stop);
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            _manualInstallRequested = false;
            Log?.Invoke(ex.Message, false);
            SetState(UpdateState.Error, ex is InvalidDataException ? ex.Message :
                "업데이트를 마치지 못했어요. 다시 시도해 주세요.");
        }
    }

    private bool MayApply()
    {
        if (!_manualInstallRequested && !_autoUpdate())
        {
            SetState(UpdateState.Available);
            NotifyAvailable();
            return false;
        }

        if (!_isPresenting()) return true;
        SetState(UpdateState.WaitingForPresentation);
        return false;
    }

    private async Task<byte[]> ReadVerifiedChecksumsAsync(Release release, CancellationToken stop)
    {
        try
        {
            using var key = ECDsa.Create();
            byte[] keyData = Convert.FromBase64String(PublicKey);
            key.ImportSubjectPublicKeyInfo(keyData, out int bytesRead);
            byte[] sums = await _http.GetByteArrayAsync(release.Checksums!, stop);
            byte[] signature = await _http.GetByteArrayAsync(release.Signature!, stop);
            if (bytesRead == keyData.Length &&
                key.VerifyData(sums, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                return sums;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested &&
            ex is (FormatException or CryptographicException or HttpRequestException or OperationCanceledException))
        {
            throw new InvalidDataException(SignatureError, ex);
        }
        throw new InvalidDataException(SignatureError);
    }

    private async Task<string> DownloadAsync(Release release, IProgress<int?> progress, CancellationToken stop)
    {
        byte[] sums = await ReadVerifiedChecksumsAsync(release, stop);
        string assetName = AssetName;
        using var checksums = new StreamReader(new MemoryStream(sums), Encoding.UTF8);
        string? expected = null;
        while (checksums.ReadLine() is { } line)
        {
            if (!line.EndsWith("  " + assetName, StringComparison.Ordinal)) continue;
            if (expected is not null || line.Length != 66 + assetName.Length ||
                !line.AsSpan(0, 64).ToString().All(Uri.IsHexDigit))
                throw new InvalidDataException($"{assetName}의 SHA-256 기록이 올바르지 않아요.");
            expected = line[..64];
        }
        if (expected is null)
            throw new InvalidDataException($"{assetName}의 SHA-256 기록을 찾지 못했어요.");

        Directory.CreateDirectory(Path.GetDirectoryName(DownloadPath)!);
        string temporary = DownloadPath + ".part";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            CancellationToken download = timeout.Token;
            using var response = await _http.GetAsync(release.Asset!, HttpCompletionOption.ResponseHeadersRead, download);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(download))
            {
                byte[] buffer = new byte[81920];
                long received = 0;
                int previousPercent = -1;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), download)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), download);
                    hash.AppendData(buffer, 0, read);
                    received += read;
                    if (total is > 0)
                    {
                        int percent = (int)Math.Min(100, 100.0 * received / total.Value);
                        if (percent != previousPercent)
                        {
                            progress.Report(percent);
                            previousPercent = percent;
                        }
                    }
                }
            }

            string actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("내려받은 파일의 SHA-256이 일치하지 않아요.");
            File.Move(temporary, DownloadPath, overwrite: true);
            return _portable ? ExtractPortable(release.Version) : actual;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// 포터블: 검증한 압축 파일을 풀고(경로 밖으로 나가는 항목은 .NET이 막아요) Slick\Slick.exe가 Slick이고
    /// 릴리스 버전과 같은지 봐요. 바꾸기 스크립트가 다시 확인하도록 풀린 Slick.exe의 SHA-256을 돌려줘요.
    /// </summary>
    private string ExtractPortable(Version version)
    {
        if (Directory.Exists(StagedDirectory))
            Directory.Delete(StagedDirectory, recursive: true);
        ZipFile.ExtractToDirectory(DownloadPath, StagedDirectory);
        if (!InstallPaths.IsSlickExecutable(StagedExe))
            throw new InvalidDataException("포터블 압축 파일에 Slick.exe가 없어요.");
        if (InstallPaths.ReadFileVersion(StagedExe) != version)
            throw new InvalidDataException("포터블 압축 파일의 Slick.exe 버전이 릴리스와 달라요.");
        using var stream = File.OpenRead(StagedExe);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private bool CanWriteExecutableDirectory()
    {
        try
        {
            if ((File.GetAttributes(_exePath) & FileAttributes.ReadOnly) != 0)
                return false;

            string probe = Path.Combine(Path.GetDirectoryName(_exePath)!, $".slick-{Guid.NewGuid():N}.tmp");
            using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task StartInstallerAsync(Version version, CancellationToken stop)
    {
        string script = Path.Combine(_directory, "replace.ps1");
        string ready = Path.Combine(_directory, "ready");
        string apply = Path.Combine(_directory, "apply");
        if (_portable && Directory.Exists(PortableBackupDirectory))
            throw new InvalidDataException("이전 복구 파일이 남아 있어요. Slick-data\\updates\\backup 폴더를 확인해 주세요.");
        if (!_portable && File.Exists(BackupPath))
            throw new InvalidDataException("이전 복구 파일이 남아 있어요. 설치 폴더의 .old 파일을 확인해 주세요.");
        if (_portable && !File.Exists(StagedExe))
            throw new InvalidDataException("내려받은 포터블 파일이 없어요. 다시 시도해 주세요.");

        File.Delete(ready);
        File.Delete(apply);
        await File.WriteAllTextAsync(script, _portable ? PortableReplaceScript : ReplaceScript, stop);
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
            "-ExecutionPolicy", "Bypass", "-File", script })
            info.ArgumentList.Add(argument);
        info.Environment["SLICK_UPDATE_PID"] = Environment.ProcessId.ToString();
        info.Environment["SLICK_UPDATE_EXE"] = _exePath;
        info.Environment["SLICK_UPDATE_HASH"] = _verifiedHash;
        info.Environment["SLICK_UPDATE_VERSION"] = version.ToString();
        // --portable 인자로만 포터블인 경우, 바꾼 뒤 다시 실행할 때도 넘겨야 설치본으로 넘어가지 않아요.
        info.Environment["SLICK_UPDATE_PORTABLE_ARG"] = InstallPaths.PortableByArgument ? "1" : "0";

        using Process worker = Process.Start(info) ?? throw new IOException("업데이트 도우미를 열지 못했어요.");
        bool committed = false;
        try
        {
            for (int attempt = 0; !File.Exists(ready); attempt++)
            {
                if (attempt == 60 || worker.HasExited)
                    throw new IOException("업데이트 도우미가 시작되지 않았어요.");
                await Task.Delay(100, stop);
            }
            if (!MayApply()) return;

            File.WriteAllText(apply, "");
            committed = true;
            _shutdown();
        }
        finally
        {
            if (!committed && !worker.HasExited)
            {
                try { worker.Kill(); }
                catch (InvalidOperationException) { }
                await worker.WaitForExitAsync();
            }
        }
    }

    private async Task CleanAfterRestartAsync(CancellationToken stop)
    {
        // Let the coordinator subscribe to logging before reporting recovery results.
        await Task.Yield();
        try
        {
            if (!Directory.Exists(_directory)) return;
            string lockPath = Path.Combine(_directory, "install.lock");
            FileStream installLock;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    installLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException) when (attempt < 60)
                {
                    await Task.Delay(200, stop);
                }
            }

            using (installLock)
            {
                string installed = Path.Combine(_directory, "installed");
                if (File.Exists(installed))
                {
                    string marker = (await File.ReadAllTextAsync(installed, stop)).Trim();
                    if (_portable)
                    {
                        if (Directory.Exists(PortableBackupDirectory))
                            Directory.Delete(PortableBackupDirectory, recursive: true);
                    }
                    else
                    {
                        File.Delete(BackupPath);
                    }
                    File.Delete(installed);
                    if (Version.TryParse(marker, out Version? expected) && CurrentVersion < expected)
                    {
                        // The release exe still reports an older version. Remember it so the
                        // automatic check does not reinstall the same release on every start.
                        await File.WriteAllLinesAsync(FailurePath, new[]
                        {
                            expected.ToString(),
                            $"{expected} 릴리스의 Slick.exe가 {CurrentVersion} 버전으로 표시돼 자동으로 다시 바꾸지 않아요."
                        }, stop);
                    }
                    else
                    {
                        _failedInstallVersion = null;
                        File.Delete(FailurePath);
                        Log?.Invoke($"{CurrentVersion} 버전으로 바꿨어요.", true);
                    }
                }
                if (File.Exists(FailurePath))
                {
                    string[] failure = await File.ReadAllLinesAsync(FailurePath, stop);
                    if (failure.Length > 0)
                    {
                        Version.TryParse(failure[0], out _failedInstallVersion);
                        Log?.Invoke(string.Join(" ", failure.Skip(1)), false);
                        SetState(UpdateState.Error, "지난번 업데이트를 마치지 못했어요.");
                    }
                }

                string downloadDirectory = Path.GetDirectoryName(DownloadPath)!;
                if (Directory.Exists(downloadDirectory))
                    Directory.Delete(downloadDirectory, recursive: true);
                foreach (string name in new[] { "replace.ps1", "ready", "apply" })
                    File.Delete(Path.Combine(_directory, name));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log?.Invoke($"업데이트 파일을 정리하지 못했어요. {ex.Message}", false);
        }
    }

    private void NotifyAvailable()
    {
        if (_release is not { } release || _notifiedVersion == release.Version) return;
        _notifiedVersion = release.Version;
        UpdateAvailable?.Invoke(release.Version);
    }

    private void SetState(UpdateState state, string? error = null)
    {
        State = state;
        ErrorDetail = error;
        if (!_disposed) Changed?.Invoke();
    }

    private void FinishOperation()
    {
        _busy = false;
        if (!_disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _stop.Cancel();
        _stop.Dispose();
        _http.Dispose();
    }

    private const string ReplaceScript = """
        $ErrorActionPreference = 'Stop'
        $exe = $env:SLICK_UPDATE_EXE
        $backup = $exe + '.old'
        $temp = $exe + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $directory = Split-Path -LiteralPath $exe
        $download = Join-Path $PSScriptRoot 'download\Slick.exe'
        $lock = [IO.File]::Open((Join-Path $PSScriptRoot 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        $backedUp = $false
        $committed = $false
        try {
            $parent = [Diagnostics.Process]::GetProcessById([int]$env:SLICK_UPDATE_PID)
            $null = $parent.Handle
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'ready'), '')
            $exited = $parent.WaitForExit(30000)
            $committed = [IO.File]::Exists((Join-Path $PSScriptRoot 'apply'))
            if (-not $committed) { return }
            if (-not $exited) { throw 'Slick did not exit.' }

            [IO.File]::Copy($download, $temp)
            if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $env:SLICK_UPDATE_HASH) {
                throw 'SHA-256 mismatch.'
            }
            [IO.File]::Move($exe, $backup)
            $backedUp = $true
            [IO.File]::Move($temp, $exe)
            $updated = Start-Process -FilePath $exe -ArgumentList '--minimized' -WorkingDirectory $directory -PassThru
            if ($updated.WaitForExit(3000)) { throw 'The updated Slick exited during startup.' }
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'installed'), $env:SLICK_UPDATE_VERSION)
        }
        catch {
            if (-not $committed) { throw }
            $problem = $_.Exception.Message
            $canRestart = $exited
            try {
                if ($backedUp) {
                    [IO.File]::Delete($exe)
                    [IO.File]::Move($backup, $exe)
                }
            }
            catch {
                $canRestart = $false
                $problem += ' Rollback failed: ' + $_.Exception.Message
            }
            try {
                [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'failure.txt'),
                    [string[]]@($env:SLICK_UPDATE_VERSION, $problem))
            }
            finally {
                if ($canRestart) {
                    Start-Process -FilePath $exe -ArgumentList '--minimized' -WorkingDirectory $directory
                }
            }
        }
        finally {
            try { [IO.File]::Delete($temp) }
            finally { $lock.Dispose() }
        }
        """;

    // 포터블: 풀어 둔 Slick 폴더의 파일(Slick.exe·네이티브 DLL 등)로 exe 폴더의 같은 이름 파일을 바꿔요.
    // portable.txt와 Slick-data는 건드리지 않고, 바꾸기 전 파일은 updates\backup에 옮겨 두었다가 실패하면 모두 되돌려요.
    // ASCII만 써요(한글 경로는 환경 변수로 받아요).
    private const string PortableReplaceScript = """
        $ErrorActionPreference = 'Stop'
        $exe = $env:SLICK_UPDATE_EXE
        $directory = [IO.Path]::GetDirectoryName($exe)
        $source = Join-Path $PSScriptRoot 'download\portable\Slick'
        $backupRoot = Join-Path $PSScriptRoot 'backup'
        $arguments = @('--minimized')
        if ($env:SLICK_UPDATE_PORTABLE_ARG -eq '1') { $arguments += '--portable' }
        $lock = [IO.File]::Open((Join-Path $PSScriptRoot 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        $replaced = New-Object 'System.Collections.Generic.List[string]'
        $added = New-Object 'System.Collections.Generic.List[string]'
        $committed = $false
        $exited = $false
        $ownsBackup = $false

        # The running exe may have been renamed; the new Slick.exe replaces that file, other files keep their names.
        function Get-Target([string]$relative) {
            if ($relative -ieq 'Slick.exe') { return $exe }
            return (Join-Path $directory $relative)
        }

        function Invoke-Retry([scriptblock]$action) {
            for ($i = 0; ; $i++) {
                try { & $action; return }
                catch { if ($i -ge 10) { throw }; Start-Sleep -Milliseconds 300 }
            }
        }

        try {
            $parent = [Diagnostics.Process]::GetProcessById([int]$env:SLICK_UPDATE_PID)
            $null = $parent.Handle
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'ready'), '')
            $exited = $parent.WaitForExit(30000)
            $committed = [IO.File]::Exists((Join-Path $PSScriptRoot 'apply'))
            if (-not $committed) { return }
            if (-not $exited) { throw 'Slick did not exit.' }

            $newExe = Join-Path $source 'Slick.exe'
            if ((Get-FileHash -LiteralPath $newExe -Algorithm SHA256).Hash -ne $env:SLICK_UPDATE_HASH) {
                throw 'SHA-256 mismatch.'
            }
            if ([IO.Directory]::Exists($backupRoot)) { throw 'Backup folder already exists.' }
            $ownsBackup = $true

            $prefix = $source.TrimEnd('\') + '\'
            foreach ($file in [IO.Directory]::GetFiles($source, '*', [IO.SearchOption]::AllDirectories)) {
                $relative = $file.Substring($prefix.Length)
                if ($relative -ieq 'portable.txt') { continue }
                if ($relative -ieq 'Slick-data' -or $relative.StartsWith('Slick-data\', [StringComparison]::OrdinalIgnoreCase)) { continue }
                $target = Get-Target $relative
                $backup = Join-Path $backupRoot $relative
                $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
                if ([IO.File]::Exists($target)) {
                    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backup))
                    Invoke-Retry { [IO.File]::Move($target, $backup) }
                    $replaced.Add($relative)
                }
                else {
                    $added.Add($relative)
                }
                Invoke-Retry { [IO.File]::Copy($file, $target) }
            }

            $updated = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $directory -PassThru
            if ($updated.WaitForExit(3000)) { throw 'The updated Slick exited during startup.' }
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'installed'), $env:SLICK_UPDATE_VERSION)
        }
        catch {
            if (-not $committed) { throw }
            $problem = $_.Exception.Message
            $canRestart = $exited
            try {
                foreach ($relative in $added) {
                    $target = Get-Target $relative
                    if ([IO.File]::Exists($target)) { Invoke-Retry { [IO.File]::Delete($target) } }
                }
                foreach ($relative in $replaced) {
                    $target = Get-Target $relative
                    if ([IO.File]::Exists($target)) { Invoke-Retry { [IO.File]::Delete($target) } }
                    Invoke-Retry { [IO.File]::Move((Join-Path $backupRoot $relative), $target) }
                }
                # Every backed-up file is back in place here, so the backup folder made by this run is empty.
                if ($ownsBackup -and [IO.Directory]::Exists($backupRoot)) {
                    [IO.Directory]::Delete($backupRoot, $true)
                }
            }
            catch {
                $canRestart = $false
                $problem += ' Rollback failed: ' + $_.Exception.Message
            }
            try {
                [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'failure.txt'),
                    [string[]]@($env:SLICK_UPDATE_VERSION, $problem))
            }
            finally {
                if ($canRestart) {
                    Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $directory
                }
            }
        }
        finally {
            $lock.Dispose()
        }
        """;
}
