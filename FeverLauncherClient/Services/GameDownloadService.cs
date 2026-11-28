using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>Raised when a manifest or a chunk cannot be processed.</summary>
    public class GameDownloadException : Exception
    {
        public GameDownloadException(string message)
            : base(message)
        {
            IsTransient = true;
        }

        public GameDownloadException(string message, Exception inner)
            : base(message, inner)
        {
            IsTransient = true;
        }

        public GameDownloadException(string message, Exception inner, bool isTransient)
            : base(message, inner)
        {
            IsTransient = isTransient;
        }

        /// <summary>
        /// False for failures that cannot be fixed by repeating the request
        /// (HTTP 4xx other than timeout/rate limit, malformed manifest, ...).
        /// </summary>
        public bool IsTransient { get; private set; }
    }

    /// <summary>
    /// Raised when a downloaded file does not match the manifest MD5. Never
    /// transient: the file has to be downloaded again from its first byte.
    /// </summary>
    public sealed class FileContentMismatchException : GameDownloadException
    {
        public FileContentMismatchException(string message)
            : base(message, null, false)
        {
        }
    }

    /// <summary>
    /// Port of the official chunked downloader: fetch the distribution manifest,
    /// decode every file index (AES-CTR + zstd), download 8 chunks in parallel,
    /// verify slice/file MD5 and keep a resume journal next to the game files.
    /// </summary>
    public sealed class GameDownloadService
    {
        public const int DefaultGameAppId = 81;

        public const string DefaultGameName = "我的世界基岩版";

        private const string Host = "https://loadingbaycn.webapp.163.com";
        private const string ManifestPath = "/app/v1/file_distribution_v2/manifest_url";
        private const string LatestBuildPath = "/app/v1/file_distribution/latest_build";
        private const string ManifestAppVersion = "w1.18.42.12";
        private const string DownloaderVersion = "1.0.2.9.9";
        private const string UserAgent = "a50_manager_E9jGg8q0";
        private const int MaxRetries = 3;

        private static readonly Lazy<GameDownloadService> LazyInstance =
            new Lazy<GameDownloadService>(() => new GameDownloadService());

        private static readonly HttpClient Client = CreateClient();

        /// <summary>
        /// Shared cap for in-flight chunk requests. Every download job counts
        /// here, so raising the parallel file count alone cannot flood the
        /// server, which is what used to turn high concurrency into failures.
        /// </summary>
        private static readonly ConnectionThrottle Throttle = new ConnectionThrottle();

        /// <summary>Chunk request timeout; a stuck request must fail fast so it can be retried.</summary>
        private static readonly TimeSpan ChunkRequestTimeout = TimeSpan.FromSeconds(15);

        public static GameDownloadService Instance
        {
            get { return LazyInstance.Value; }
        }

        // ----------------- Build info ----------------- //

        /// <summary>
        /// Resolves the current build of an app (app content id + target version)
        /// from the same endpoint the official downloader uses. Public, no sid.
        /// </summary>
        public Task<GameBuildInfo> GetBuildInfoAsync(int appId, CancellationToken cancellationToken)
        {
            return GetBuildInfoAsync(appId, null, cancellationToken);
        }

        /// <summary>
        /// Version check used before launching a game: the installed version is
        /// sent along, and the server answers with the update actions (empty when
        /// the build is current).
        /// </summary>
        public async Task<GameBuildInfo> GetBuildInfoAsync(
            int appId,
            string originVersionCode,
            CancellationToken cancellationToken)
        {
            string url = Host + LatestBuildPath + "?app_ids="
                + Uri.EscapeDataString("[" + appId.ToString(CultureInfo.InvariantCulture) + "]");

            if (!string.IsNullOrWhiteSpace(originVersionCode))
            {
                var origin = new JArray
                {
                    new JObject
                    {
                        ["app_id"] = appId,
                        ["origin_version_code"] = originVersionCode
                    }
                };
                url += "&app_origin_versions=" + Uri.EscapeDataString(origin.ToString(Formatting.None));
            }

            JObject json = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
            var data = json["data"] as JObject;
            var apps = data == null ? null : data["apps"] as JArray;
            if (apps == null || apps.Count == 0)
            {
                throw new GameDownloadException("无法获取游戏版本信息：" + DescribeError(json));
            }

            var app = apps[0] as JObject;
            var build = new GameBuildInfo
            {
                AppId = appId,
                MainContentId = ReadInt(app, "main_content_id", 0),
                VersionCode = ReadString(app, "version_code"),
                Size = ReadLong(app, "size"),
                RunningProcessName = ReadString(app, "running_process_name"),
                UninstallProcessName = ReadString(app, "uninstall_process_name")
            };

            var updateActions = app["update_actions"] as JArray;
            if (updateActions != null)
            {
                foreach (JToken action in updateActions)
                {
                    if (action != null && action.Type != JTokenType.Null)
                    {
                        build.UpdateActions.Add(action.ToString());
                    }
                }
            }

            JToken originVersion = app["app_origin_version"];
            if (originVersion != null && originVersion.Type != JTokenType.Null)
            {
                build.OriginVersionCode = originVersion.ToString();
            }

            if (build.MainContentId <= 0 || string.IsNullOrEmpty(build.VersionCode))
            {
                throw new GameDownloadException("该游戏暂不支持当前下载方式。");
            }

            return build;
        }

        // ----------------- Manifest ----------------- //

        /// <summary>Downloads the manifest (server config + file list).</summary>
        public async Task<GameManifest> GetManifestAsync(
            GameBuildInfo build,
            IProgress<DownloadProgressReport> progress,
            CancellationToken cancellationToken)
        {
            if (build == null)
            {
                throw new ArgumentNullException(nameof(build));
            }

            Report(progress, "正在获取下载配置...");

            JObject config = await GetJsonAsync(BuildConfigUrl(build), cancellationToken).ConfigureAwait(false);
            var data = config["data"] as JObject;
            if (data == null)
            {
                throw new GameDownloadException("无法获取下载配置：" + DescribeError(config));
            }

            string aesKey = ReadString(data, "aes_key");
            string manifestUrl = ReadString(data, "manifest_url");
            if (string.IsNullOrEmpty(aesKey) || string.IsNullOrEmpty(manifestUrl))
            {
                throw new GameDownloadException("下载配置缺少 aes_key 或 manifest_url。");
            }

            if (manifestUrl.StartsWith("/", StringComparison.Ordinal))
            {
                manifestUrl = Host + manifestUrl;
            }

            Report(progress, "正在获取游戏清单...");

            JObject manifestJson = await GetJsonAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
            JArray files = manifestJson["files"] as JArray;
            if (files == null)
            {
                var manifestData = manifestJson["data"] as JObject;
                if (manifestData != null)
                {
                    files = manifestData["files"] as JArray;
                }
            }

            if (files == null)
            {
                throw new GameDownloadException("游戏清单格式不正确：" + DescribeError(manifestJson));
            }

            string folderName = ReadString(data, "name");
            var manifest = new GameManifest
            {
                AesKey = aesKey,
                ManifestUrl = manifestUrl,
                AppId = ReadInt(data, "app_id", build.AppId),
                DisplayName = folderName,
                FolderName = string.IsNullOrWhiteSpace(folderName) ? "app_" + build.AppId : folderName.Trim()
            };

            foreach (JToken token in files)
            {
                var json = token as JObject;
                if (json == null)
                {
                    continue;
                }

                var file = new ManifestFile
                {
                    Name = ReadString(json, "name"),
                    IndexUrl = ReadString(json, "index_url_v2"),
                    CompressMethod = ReadInt(json, "compress_method", 2),
                    StageSize = ReadLong(json, "stage_size"),
                    Md5 = ReadString(json, "md5"),
                    IsDirectory = ReadInt(json, "dir", 0) == 1
                };

                if (file.IsDirectory
                    || string.IsNullOrEmpty(file.Name)
                    || string.IsNullOrEmpty(file.IndexUrl)
                    || file.StageSize <= 0)
                {
                    continue;
                }

                manifest.Files.Add(file);
                manifest.TotalBytes += file.StageSize;
            }

            if (manifest.Files.Count == 0)
            {
                throw new GameDownloadException("游戏清单中没有可下载的文件。");
            }

            Report(progress, "清单解析完成，共 " + manifest.Files.Count + " 个文件。");
            return manifest;
        }
        // ----------------- Download ----------------- //

        /// <summary>Downloads every file of the manifest into the target directory.</summary>
        public async Task<DownloadResult> DownloadAsync(
            GameManifest manifest,
            string targetDirectory,
            DownloadOptions options,
            IProgress<DownloadProgressReport> progress,
            Action<DownloadFileUpdate> fileUpdate,
            CancellationToken cancellationToken)
        {
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                throw new ArgumentException("下载目录不能为空。", nameof(targetDirectory));
            }

            if (options == null)
            {
                options = new DownloadOptions();
            }

            Directory.CreateDirectory(targetDirectory);
            string root = Path.GetFullPath(targetDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            ApplyConnectionLimit(options);

            var store = new DownloadProgressStore(Path.Combine(targetDirectory, ".download_progress.json"));
            var reporter = new ProgressReporter(progress, manifest.TotalBytes, manifest.Files.Count);
            var result = new DownloadResult
            {
                Directory = targetDirectory,
                TotalFiles = manifest.Files.Count,
                TotalBytes = manifest.TotalBytes
            };

            var resultLock = new object();
            var queue = new ConcurrentQueue<ManifestFile>(manifest.Files);
            int workerCount = Math.Max(1, Math.Min(options.MaxParallelFiles, manifest.Files.Count));
            var workers = new List<Task>(workerCount);

            for (int i = 0; i < workerCount; i++)
            {
                workers.Add(Task.Run(
                    async () =>
                    {
                        ManifestFile file;
                        while (queue.TryDequeue(out file))
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            reporter.SetCurrentFile(file.Name);
                            fileUpdate?.Invoke(new DownloadFileUpdate
                            {
                                Name = file.Name,
                                Size = file.StageSize,
                                DownloadedBytes = 0,
                                Status = "下载中"
                            });

                            try
                            {
                                string path = ResolvePath(root, file.Name);
                                bool skipped = await DownloadFileAsync(
                                        file,
                                        path,
                                        manifest.AesKey,
                                        store,
                                        reporter,
                                        fileUpdate,
                                        options,
                                        cancellationToken)
                                    .ConfigureAwait(false);

                                lock (resultLock)
                                {
                                    if (skipped)
                                    {
                                        result.SkippedFiles++;
                                    }
                                    else
                                    {
                                        result.CompletedFiles++;
                                    }
                                }

                                fileUpdate?.Invoke(new DownloadFileUpdate
                                {
                                    Name = file.Name,
                                    Size = file.StageSize,
                                    DownloadedBytes = file.StageSize,
                                    Status = skipped ? "已存在" : "已完成"
                                });

                                reporter.MarkFileDone();
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                lock (resultLock)
                                {
                                    result.FailedFiles++;
                                    result.FailedNames.Add(file.Name);
                                    result.LastError = ex.Message;
                                }

                                fileUpdate?.Invoke(new DownloadFileUpdate
                                {
                                    Name = file.Name,
                                    Size = file.StageSize,
                                    Status = "失败"
                                });
                            }
                        }
                    },
                    cancellationToken));
            }

            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            finally
            {
                store.Flush();
            }

            if (result.FailedFiles == 0)
            {
                store.ClearAll();
            }

            reporter.Complete();
            return result;
        }

        /// <summary>
        /// Downloads only the named files of a manifest (integrity repair). The
        /// intact files are neither verified nor reported here, so the repair
        /// task in the download center lists just the files that are fixed.
        /// </summary>
        public Task<DownloadResult> DownloadFilesAsync(
            GameManifest manifest,
            string targetDirectory,
            IReadOnlyCollection<string> fileNames,
            DownloadOptions options,
            IProgress<DownloadProgressReport> progress,
            Action<DownloadFileUpdate> fileUpdate,
            CancellationToken cancellationToken)
        {
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }

            var wanted = new HashSet<string>(StringComparer.Ordinal);
            if (fileNames != null)
            {
                foreach (string name in fileNames)
                {
                    if (!string.IsNullOrEmpty(name))
                    {
                        wanted.Add(name);
                    }
                }
            }

            var subset = new GameManifest
            {
                AesKey = manifest.AesKey,
                ManifestUrl = manifest.ManifestUrl,
                AppId = manifest.AppId,
                DisplayName = manifest.DisplayName,
                FolderName = manifest.FolderName
            };

            foreach (ManifestFile file in manifest.Files)
            {
                if (!file.IsDirectory && wanted.Contains(file.Name))
                {
                    subset.Files.Add(file);
                    subset.TotalBytes += file.StageSize;
                }
            }

            if (subset.Files.Count == 0)
            {
                return Task.FromResult(new DownloadResult
                {
                    Directory = targetDirectory,
                    TotalFiles = 0,
                    TotalBytes = 0
                });
            }

            return DownloadAsync(
                subset,
                targetDirectory,
                options,
                progress,
                fileUpdate,
                cancellationToken);
        }

        /// <summary>
        /// Downloads one file, retrying the whole file transfer when a chunk
        /// runs out of its own attempts. The chunk journal makes the retry
        /// cheap: chunks that already landed are not fetched again.
        /// </summary>
        private async Task<bool> DownloadFileAsync(
            ManifestFile file,
            string path,
            string aesKey,
            DownloadProgressStore store,
            ProgressReporter reporter,
            Action<DownloadFileUpdate> fileUpdate,
            DownloadOptions options,
            CancellationToken cancellationToken)
        {
            // Whole file already there? Verify its MD5 and skip.
            if (File.Exists(path)
                && new FileInfo(path).Length == file.StageSize
                && string.Equals(ComputeFileMd5(path, cancellationToken), file.Md5, StringComparison.OrdinalIgnoreCase))
            {
                store.RemoveFile(file.Name);
                reporter.AddSkippedBytes(file.StageSize);
                fileUpdate?.Invoke(new DownloadFileUpdate
                {
                    Name = file.Name,
                    Size = file.StageSize,
                    DownloadedBytes = file.StageSize,
                    Status = "已存在"
                });
                return true;
            }

            if (!File.Exists(path) || new FileInfo(path).Length != file.StageSize)
            {
                store.RemoveFile(file.Name);
            }

            var fileProgress = new FileProgressReporter(file.Name, file.StageSize, fileUpdate);
            var accounting = new FileByteAccounting(reporter, fileProgress);
            int maxAttempts = Math.Max(1, options.RetryCount);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadFileAttemptAsync(
                            file,
                            path,
                            aesKey,
                            store,
                            accounting,
                            options,
                            cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A content mismatch is not worth retrying chunk by chunk, but
                    // the whole file may well succeed when fetched again.
                    bool canRetry = IsRetryable(ex) || ex is FileContentMismatchException;
                    if (!canRetry || attempt >= maxAttempts)
                    {
                        throw BuildTransferFailure("文件 " + file.Name, attempt, maxAttempts, ex);
                    }

                    // A file that no longer matches its MD5 has to start over, so
                    // undo the bytes reported for it before trying again.
                    if (ex is FileContentMismatchException)
                    {
                        store.RemoveFile(file.Name);
                        accounting.Reset();
                    }

                    NotifyRetry(fileUpdate, file, attempt, maxAttempts);
                    await DelayAsync(options.GetRetryDelayMs(attempt), cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            store.RemoveFile(file.Name);
            return false;
        }

        /// <summary>One attempt of the file transfer, from the index to the MD5 check.</summary>
        private async Task DownloadFileAttemptAsync(
            ManifestFile file,
            string path,
            string aesKey,
            DownloadProgressStore store,
            FileByteAccounting accounting,
            DownloadOptions options,
            CancellationToken cancellationToken)
        {
            byte[] indexPayload = await GetBytesAsyncWithRetry(
                    file.IndexUrl,
                    options,
                    cancellationToken)
                .ConfigureAwait(false);

            byte[] indexData = NeteasePayloadCodec.Decode(indexPayload, aesKey, file.CompressMethod);
            FileChunkIndex index = DownloadIndexParser.Parse(indexData);
            if (index.ChunkUrls.Count == 0)
            {
                throw new GameDownloadException(
                    "文件索引中没有可用的下载分块。",
                    null,
                    false);
            }

            var chunkBlocks = new Dictionary<string, List<ChunkBlock>>(StringComparer.Ordinal);
            foreach (ChunkBlock block in index.Blocks)
            {
                if (string.IsNullOrEmpty(block.ChunkId))
                {
                    continue;
                }

                List<ChunkBlock> list;
                if (!chunkBlocks.TryGetValue(block.ChunkId, out list))
                {
                    list = new List<ChunkBlock>();
                    chunkBlocks[block.ChunkId] = list;
                }

                list.Add(block);
            }

            EnsureFileSize(path, file.StageSize);

            HashSet<string> completedChunks = store.GetCompletedChunks(file.Name);
            long journalBytes = 0;
            var pending = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> pair in index.ChunkUrls)
            {
                if (completedChunks.Contains(pair.Key))
                {
                    journalBytes += SumBlockSize(chunkBlocks, pair.Key);
                    continue;
                }

                pending.Add(pair);
            }

            accounting.BeginAttempt(journalBytes);

            int threads = Math.Max(1, Math.Min(options.FileThreads, 64));
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            using (var gate = new SemaphoreSlim(threads))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var writeLock = new object();
                var tasks = new List<Task>(pending.Count);

                try
                {
                    foreach (KeyValuePair<string, string> pair in pending)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

                        string chunkId = pair.Key;
                        string url = pair.Value;
                        List<ChunkBlock> blocks = chunkBlocks.ContainsKey(chunkId)
                            ? chunkBlocks[chunkId]
                            : new List<ChunkBlock>();

                        tasks.Add(Task.Run(
                            async () =>
                            {
                                try
                                {
                                    long written = await DownloadChunkAsync(
                                            chunkId,
                                            url,
                                            blocks,
                                            stream,
                                            writeLock,
                                            aesKey,
                                            file.CompressMethod,
                                            options,
                                            linked.Token)
                                        .ConfigureAwait(false);

                                    accounting.AddWritten(written);
                                    store.MarkChunkCompleted(file.Name, chunkId);
                                }
                                finally
                                {
                                    gate.Release();
                                }
                            },
                            linked.Token));
                    }
                }
                catch
                {
                    linked.Cancel();
                    throw;
                }

                try
                {
                    // Stopping a chunk cancels "linked", but the others have to
                    // finish before the stream this block owns is disposed.
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
                catch
                {
                    linked.Cancel();
                    throw;
                }
            }

            string finalMd5 = ComputeFileMd5(path, cancellationToken);
            if (!string.Equals(finalMd5, file.Md5, StringComparison.OrdinalIgnoreCase))
            {
                throw new FileContentMismatchException(
                    "最终文件 MD5 校验不匹配（" + file.Name + "）。");
            }
        }

        /// <summary>
        /// Downloads one physical chunk. A transient failure (network, timeout,
        /// HTTP 5xx/429) is retried in place with exponential backoff, so the
        /// other chunks of the file keep running.
        /// </summary>
        private async Task<long> DownloadChunkAsync(
            string chunkId,
            string url,
            List<ChunkBlock> blocks,
            FileStream stream,
            object writeLock,
            string aesKey,
            int compressMethod,
            DownloadOptions options,
            CancellationToken cancellationToken)
        {
            int maxAttempts = Math.Max(1, options.RetryCount);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    byte[] raw = await GetBytesAsync(url, ChunkRequestTimeout, cancellationToken)
                        .ConfigureAwait(false);
                    byte[] data = NeteasePayloadCodec.Decode(raw, aesKey, compressMethod);

                    long written = 0;
                    foreach (ChunkBlock block in blocks)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (block.ChunkOffset < 0
                            || block.Size <= 0
                            || block.ChunkOffset + block.Size > data.Length)
                        {
                            throw new GameDownloadException(
                                "切片超出物理分块范围。",
                                null,
                                false);
                        }

                        var slice = new byte[block.Size];
                        Buffer.BlockCopy(data, (int)block.ChunkOffset, slice, 0, (int)block.Size);

                        string actualMd5 = ComputeMd5(slice);
                        if (!string.Equals(actualMd5, block.Md5, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new GameDownloadException("切片 MD5 校验失败。");
                        }

                        lock (writeLock)
                        {
                            stream.Seek(block.TargetOffset, SeekOrigin.Begin);
                            stream.Write(slice, 0, slice.Length);
                        }

                        written += slice.Length;
                    }

                    return written;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (!IsRetryable(ex) || attempt >= maxAttempts)
                    {
                        throw BuildTransferFailure("分块 " + chunkId, attempt, maxAttempts, ex);
                    }

                    await DelayAsync(options.GetRetryDelayMs(attempt), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        // ----------------- Classic (v1) package ----------------- //

        /// <summary>
        /// Reads the v1 download description of a game
        /// (/app/v1/file_distribution/download_app). Used for games that do not
        /// expose the v2 chunked manifest, e.g. app 1 (Minecraft Java).
        /// </summary>
        public async Task<ClassicPackage> GetClassicPackageAsync(
            int appId,
            IProgress<DownloadProgressReport> progress,
            CancellationToken cancellationToken)
        {
            Report(progress, "正在获取下载信息...");

            string url = Host + "/app/v1/file_distribution/download_app?app_id="
                + appId.ToString(CultureInfo.InvariantCulture) + "&version=1";

            JObject json = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
            var data = json["data"] as JObject;
            var main = data == null ? null : data["main_content"] as JObject;
            if (main == null)
            {
                throw new GameDownloadException("无法获取下载信息：" + DescribeError(json));
            }

            var package = new ClassicPackage
            {
                AppId = appId,
                AppContentId = ReadInt(main, "app_content_id", 0),
                VersionCode = ReadString(main, "version_code"),
                DownloadMode = ReadInt(main, "download_mode", 0),
                IsEncrypted = ReadBool(main, "is_encrypted"),
                StartupPath = ReadString(main, "startup_path"),
                MacStartupPath = ReadString(main, "mac_startup_path"),
                GameProcessSubPath = ReadString(main, "game_process_sub_path"),
                WorkingDirectory = ReadString(main, "working_directory")
            };

            if (package.IsEncrypted)
            {
                throw new GameDownloadException("该游戏的安装文件已加密，暂不支持下载。");
            }

            var directories = main["directories"] as JArray;
            if (directories != null)
            {
                foreach (JToken token in directories)
                {
                    var entry = token as JObject;
                    string directory = entry == null
                        ? (token.Type == JTokenType.Null ? null : token.ToString())
                        : ReadString(entry, "path");
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        package.Directories.Add(directory.Trim());
                    }
                }
            }

            var script = main["install_script"] as JObject;
            if (script != null)
            {
                package.InstallScript.IsRequired = ReadBool(script, "is_required");
                ParseClassicProcesses(script["run_process"] as JArray, package.InstallScript.InstallProcesses);
                ParseClassicProcesses(script["run_process_on_uninstall"] as JArray, package.InstallScript.UninstallProcesses);

                var registryEntries = script["registry"] as JArray;
                if (registryEntries != null)
                {
                    foreach (JToken token in registryEntries)
                    {
                        var entry = token as JObject;
                        if (entry == null)
                        {
                            continue;
                        }

                        var registryEntry = new ClassicRegistryEntry { Folder = ReadString(entry, "folder") };
                        var keys = entry["keys"] as JArray;
                        if (keys != null)
                        {
                            foreach (JToken keyToken in keys)
                            {
                                var key = keyToken as JObject;
                                if (key == null)
                                {
                                    continue;
                                }

                                registryEntry.Keys.Add(new ClassicRegistryKey
                                {
                                    Name = ReadString(key, "name"),
                                    Type = ReadString(key, "type"),
                                    Key = ReadString(key, "key")
                                });
                            }
                        }

                        package.InstallScript.RegistryEntries.Add(registryEntry);
                    }
                }
            }

            var files = main["files"] as JArray;
            if (files != null)
            {
                foreach (JToken token in files)
                {
                    var file = token as JObject;
                    if (file == null)
                    {
                        continue;
                    }

                    string path = ReadString(file, "path");
                    string fileUrl = ReadString(file, "url");
                    long size = ReadLong(file, "size");
                    if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(fileUrl) || size <= 0)
                    {
                        continue;
                    }

                    package.Files.Add(new ClassicFile
                    {
                        Path = path,
                        Url = fileUrl,
                        Size = size,
                        Md5 = ReadString(file, "md5")
                    });
                    package.TotalBytes += size;
                }
            }

            if (package.Files.Count == 0)
            {
                throw new GameDownloadException("该游戏没有可下载的文件。");
            }

            Report(progress, "下载信息解析完成，共 " + package.Files.Count + " 个文件。");
            return package;
        }

        /// <summary>Downloads every direct file of a classic package.</summary>
        public async Task<DownloadResult> DownloadClassicAsync(
            ClassicPackage package,
            string targetDirectory,
            DownloadOptions options,
            IProgress<DownloadProgressReport> progress,
            Action<DownloadFileUpdate> fileUpdate,
            CancellationToken cancellationToken)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                throw new ArgumentException("下载目录不能为空。", nameof(targetDirectory));
            }

            if (options == null)
            {
                options = new DownloadOptions();
            }

            Directory.CreateDirectory(targetDirectory);
            string root = Path.GetFullPath(targetDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            ApplyConnectionLimit(options);

            var reporter = new ProgressReporter(progress, package.TotalBytes, package.Files.Count);
            var result = new DownloadResult
            {
                Directory = targetDirectory,
                TotalFiles = package.Files.Count,
                TotalBytes = package.TotalBytes
            };

            var resultLock = new object();
            var queue = new ConcurrentQueue<ClassicFile>(package.Files);
            int workerCount = Math.Max(1, Math.Min(options.MaxParallelFiles, package.Files.Count));
            var workers = new List<Task>(workerCount);

            for (int i = 0; i < workerCount; i++)
            {
                workers.Add(Task.Run(
                    async () =>
                    {
                        ClassicFile file;
                        while (queue.TryDequeue(out file))
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            reporter.SetCurrentFile(file.Path);
                            fileUpdate?.Invoke(new DownloadFileUpdate
                            {
                                Name = file.Path,
                                Size = file.Size,
                                DownloadedBytes = 0,
                                Status = "下载中"
                            });

                            try
                            {
                                string path = ResolvePath(root, file.Path);
                                bool skipped = await DownloadClassicFileAsync(
                                        file,
                                        path,
                                        reporter,
                                        fileUpdate,
                                        options,
                                        cancellationToken)
                                    .ConfigureAwait(false);

                                lock (resultLock)
                                {
                                    if (skipped)
                                    {
                                        result.SkippedFiles++;
                                    }
                                    else
                                    {
                                        result.CompletedFiles++;
                                    }
                                }

                                fileUpdate?.Invoke(new DownloadFileUpdate
                                {
                                    Name = file.Path,
                                    Size = file.Size,
                                    DownloadedBytes = file.Size,
                                    Status = skipped ? "已存在" : "已完成"
                                });

                                reporter.MarkFileDone();
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                lock (resultLock)
                                {
                                    result.FailedFiles++;
                                    result.FailedNames.Add(file.Path);
                                    result.LastError = ex.Message;
                                }

                                fileUpdate?.Invoke(new DownloadFileUpdate
                                {
                                    Name = file.Path,
                                    Size = file.Size,
                                    Status = "失败"
                                });
                            }
                        }
                    },
                    cancellationToken));
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
            reporter.Complete();
            return result;
        }

        private async Task<bool> DownloadClassicFileAsync(
            ClassicFile file,
            string path,
            ProgressReporter reporter,
            Action<DownloadFileUpdate> fileUpdate,
            DownloadOptions options,
            CancellationToken cancellationToken)
        {
            // Already complete? Verify and skip.
            if (File.Exists(path)
                && new FileInfo(path).Length == file.Size
                && string.Equals(ComputeFileMd5(path, cancellationToken), file.Md5, StringComparison.OrdinalIgnoreCase))
            {
                reporter.AddSkippedBytes(file.Size);
                return true;
            }

            var fileProgress = new FileProgressReporter(file.Path, file.Size, fileUpdate);
            var accounting = new FileByteAccounting(reporter, fileProgress);
            string partPath = path + ".part";
            int maxAttempts = Math.Max(1, options.RetryCount);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadClassicAttemptAsync(
                            file,
                            path,
                            partPath,
                            accounting,
                            cancellationToken)
                        .ConfigureAwait(false);

                    return false;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A content mismatch is not worth repeating chunk by chunk,
                    // but re-fetching the whole file may still succeed.
                    bool canRetry = IsRetryable(ex) || ex is FileContentMismatchException;
                    if (!canRetry || attempt >= maxAttempts)
                    {
                        throw BuildTransferFailure("文件 " + file.Path, attempt, maxAttempts, ex);
                    }

                    // A content mismatch deletes the .part file, so the bytes
                    // counted for it have to be taken back before retrying.
                    if (ex is FileContentMismatchException)
                    {
                        accounting.Reset();
                    }

                    NotifyClassicRetry(fileUpdate, file, attempt, maxAttempts);
                    await DelayAsync(options.GetRetryDelayMs(attempt), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        /// <summary>One attempt of a direct-link file transfer (resumes from .part).</summary>
        private async Task DownloadClassicAttemptAsync(
            ClassicFile file,
            string path,
            string partPath,
            FileByteAccounting accounting,
            CancellationToken cancellationToken)
        {
            long offset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            if (offset > file.Size)
            {
                File.Delete(partPath);
                offset = 0;
            }

            using (await Throttle.AcquireAsync(cancellationToken).ConfigureAwait(false))
            using (var request = new HttpRequestMessage(HttpMethod.Get, file.Url))
            {
                if (offset > 0)
                {
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
                }

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        int status = (int)response.StatusCode;
                        throw new GameDownloadException(
                            "下载请求失败（HTTP " + status + "）：" + file.Path,
                            null,
                            IsTransientStatus(status));
                    }

                    // Resume only when the server actually honoured the range;
                    // otherwise the file is rewritten from the first byte.
                    bool resume = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                    accounting.BeginAttempt(resume ? offset : 0);

                    using (var stream = new FileStream(
                        partPath,
                        resume ? FileMode.Append : FileMode.Create,
                        FileAccess.Write,
                        FileShare.None))
                    using (Stream network = await response.Content
                        .ReadAsStreamAsync()
                        .ConfigureAwait(false))
                    {
                        byte[] buffer = new byte[256 * 1024];
                        int read;
                        while ((read = await network
                            .ReadAsync(buffer, 0, buffer.Length, cancellationToken)
                            .ConfigureAwait(false)) > 0)
                        {
                            await stream
                                .WriteAsync(buffer, 0, read, cancellationToken)
                                .ConfigureAwait(false);

                            accounting.AddWritten(read);
                        }
                    }
                }
            }

            string actualMd5 = ComputeFileMd5(partPath, cancellationToken);
            if (!string.Equals(actualMd5, file.Md5, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(partPath);
                }
                catch
                {
                    // Ignore cleanup failures.
                }

                throw new FileContentMismatchException(
                    "文件 MD5 校验不匹配（" + file.Path + "）。");
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(partPath, path);
        }

        private static void NotifyClassicRetry(
            Action<DownloadFileUpdate> fileUpdate,
            ClassicFile file,
            int attempt,
            int maxAttempts)
        {
            if (fileUpdate == null)
            {
                return;
            }

            fileUpdate(new DownloadFileUpdate
            {
                Name = file.Path,
                Size = file.Size,
                DownloadedBytes = -1,
                Status = "重试中",
                RetryAttempt = attempt,
                RetryAttempts = maxAttempts,
                RetryText = "第 " + attempt + "/" + maxAttempts + " 次尝试"
            });
        }
        // ----------------- Integrity check ----------------- //

        /// <summary>
        /// Verifies the installed files against a manifest (existence + MD5).
        /// Runs before launching a chunked (v2) game unless the user skipped the
        /// integrity check in the settings.
        /// </summary>
        public async Task<IntegrityVerificationResult> VerifyFilesAsync(
            GameManifest manifest,
            string root,
            IProgress<int> progress,
            CancellationToken cancellationToken)
        {
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }

            List<ManifestFile> files = manifest.Files
                .Where(file => !file.IsDirectory && !string.IsNullOrEmpty(file.Name))
                .ToList();

            var result = new IntegrityVerificationResult { TotalFiles = files.Count };
            if (files.Count == 0)
            {
                if (progress != null)
                {
                    progress.Report(100);
                }

                return result;
            }

            string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;
            int processed = 0;
            var gate = new object();
            const int maxProblems = 200;
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancellationToken
            };

            await Task.Run(
                () => Parallel.ForEach(files, options, file =>
                {
                    options.CancellationToken.ThrowIfCancellationRequested();

                    string path = ResolveVerificationPath(normalizedRoot, file.Name);
                    bool missing = path == null || !File.Exists(path);
                    string actualMd5 = null;
                    bool corrupted = false;
                    if (!missing && !string.IsNullOrEmpty(file.Md5))
                    {
                        actualMd5 = ComputeFileMd5(path, options.CancellationToken);
                        corrupted = !string.Equals(actualMd5, file.Md5, StringComparison.OrdinalIgnoreCase);
                    }

                    if (missing || corrupted)
                    {
                        lock (gate)
                        {
                            if (missing)
                            {
                                result.MissingFiles++;
                            }
                            else
                            {
                                result.CorruptedFiles++;
                            }

                            if (result.FirstProblem == null)
                            {
                                result.FirstProblem = file.Name + (missing ? "（缺失）" : "（MD5 不匹配）");
                            }

                            if (result.Problems.Count < maxProblems)
                            {
                                result.Problems.Add(
                                    missing
                                        ? "缺失  " + file.Name
                                        : "校验不符  " + file.Name + "  " + actualMd5
                                          + "  (期望 " + file.Md5 + ")");
                            }

                            if (result.ProblemNames.Count < maxProblems)
                            {
                                result.ProblemNames.Add(file.Name);
                            }
                        }
                    }

                    int done = Interlocked.Increment(ref processed);
                    if (progress != null && (done % 64 == 0 || done == files.Count))
                    {
                        progress.Report((int)(done * 100L / files.Count));
                    }
                }),
                cancellationToken).ConfigureAwait(false);

            if (progress != null)
            {
                progress.Report(100);
            }

            return result;
        }

        private static string ResolveVerificationPath(string rootWithSeparator, string relativeName)
        {
            try
            {
                string normalized = relativeName
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .TrimStart(Path.DirectorySeparatorChar);

                string full = Path.GetFullPath(Path.Combine(rootWithSeparator, normalized));
                return full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
                    ? full
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ----------------- Installer handling ----------------- //

        /// <summary>
        /// Runs the install script of an installer-type package (download_mode 1).
        /// The install path is written to the registry value named "install"
        /// BEFORE the installer starts, then the process named "install" is run
        /// with its command. Finally the registry value / path are verified.
        /// </summary>
        public async Task<ClassicInstallResult> RunInstallerAsync(
            ClassicPackage package,
            string downloadDirectory,
            string installDirectory,
            IProgress<DownloadProgressReport> progress,
            CancellationToken cancellationToken)
        {
            if (package == null || !package.IsInstaller)
            {
                return null;
            }

            ClassicInstallScript script = package.InstallScript;
            if (script == null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(installDirectory))
            {
                installDirectory = downloadDirectory;
            }

            Directory.CreateDirectory(installDirectory);

            string installRegistryFolder = null;
            string installValueName = null;

            // 1. Point the installer at our directory before it starts: the
            //    registry entry whose name is "install" stores the install path.
            foreach (ClassicRegistryEntry entry in script.RegistryEntries)
            {
                foreach (ClassicRegistryKey key in entry.Keys)
                {
                    if (string.Equals(key.Name, "install", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(key.Key))
                    {
                        WriteRegistryValue(entry.Folder, key.Key, installDirectory);
                        installRegistryFolder = entry.Folder;
                        installValueName = key.Key;
                    }
                }
            }

            // 2. Run the install step(s) named "install".
            List<ClassicProcess> steps = script.InstallProcesses
                .Where(step => string.Equals(step.Name, "install", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (steps.Count == 0)
            {
                steps = script.InstallProcesses.ToList();
            }

            foreach (ClassicProcess step in steps)
            {
                string file = Path.Combine(downloadDirectory, step.File);
                if (!File.Exists(file))
                {
                    throw new GameDownloadException("安装程序不存在：" + step.File);
                }

                Report(progress, "正在安装游戏...");

                int exitCode = await RunProcessAsync(file, step.Command, downloadDirectory, cancellationToken)
                    .ConfigureAwait(false);

                // 0 = success, 3010 = success but a reboot is required.
                if (exitCode != 0 && exitCode != 3010)
                {
                    throw new GameDownloadException("安装程序返回错误代码 " + exitCode + "。");
                }
            }

            // 3. Verify the registry value and read the startup path.
            string installedDirectory = null;
            string startupPath = null;

            if (!string.IsNullOrEmpty(installRegistryFolder) && !string.IsNullOrEmpty(installValueName))
            {
                installedDirectory = ReadRegistryValue(installRegistryFolder, installValueName);
            }

            foreach (ClassicRegistryEntry entry in script.RegistryEntries)
            {
                foreach (ClassicRegistryKey key in entry.Keys)
                {
                    string value = ReadRegistryValue(entry.Folder, key.Key);
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }

                    if (string.Equals(key.Name, "install", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(installedDirectory))
                        {
                            installedDirectory = value;
                            installRegistryFolder = entry.Folder;
                            installValueName = key.Key;
                        }
                    }
                    else if (string.Equals(key.Name, "start", StringComparison.OrdinalIgnoreCase))
                    {
                        startupPath = value;
                    }
                }
            }

            if (string.IsNullOrEmpty(installedDirectory) || !PathExists(installedDirectory))
            {
                if (Directory.Exists(installDirectory))
                {
                    installedDirectory = installDirectory;
                }
            }

            // The game only counts as installed when the "install" registry value
            // exists and the path it stores exists.
            if (!string.IsNullOrEmpty(installRegistryFolder) && !string.IsNullOrEmpty(installValueName))
            {
                string registryPath = ReadRegistryValue(installRegistryFolder, installValueName);
                if (string.IsNullOrEmpty(registryPath) || !PathExists(registryPath))
                {
                    throw new GameDownloadException(
                        "安装程序没有完成安装：注册表中 " + installRegistryFolder + " 的 "
                        + installValueName + " 值不存在或路径不存在。");
                }

                installedDirectory = registryPath.Trim().Trim('"');
            }

            if (string.IsNullOrEmpty(startupPath))
            {
                startupPath = package.StartupPath;
            }

            return new ClassicInstallResult
            {
                InstallDirectory = installedDirectory,
                StartupPath = startupPath,
                WorkingDirectory = package.WorkingDirectory,
                RegistryFolder = installRegistryFolder,
                InstallValueName = installValueName
            };
        }

        /// <summary>
        /// Runs the uninstall process named "uninstall" and reports whether it
        /// worked: the "install" registry value must be gone, or its path must no
        /// longer exist.
        /// </summary>
        public async Task<bool> RunUninstallerAsync(InstalledGame game, CancellationToken cancellationToken)
        {
            if (game == null)
            {
                return true;
            }

            string folder = game.Folder;
            if (!string.IsNullOrEmpty(game.UninstallFile) && !string.IsNullOrEmpty(folder))
            {
                string file = Path.IsPathRooted(game.UninstallFile)
                    ? game.UninstallFile
                    : Path.Combine(folder, game.UninstallFile);

                if (File.Exists(file))
                {
                    try
                    {
                        await RunProcessAsync(file, game.UninstallCommand, folder, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // The registry check below decides whether it worked.
                    }
                }
            }

            if (string.IsNullOrEmpty(game.RegistryFolder) || string.IsNullOrEmpty(game.InstallValueName))
            {
                return true;
            }

            string installPath = ReadRegistryValue(game.RegistryFolder, game.InstallValueName);
            if (installPath == null)
            {
                // The uninstaller removed the value: uninstall succeeded.
                return true;
            }

            // The value still exists: it only counts as removed when its path is gone.
            return !PathExists(installPath);
        }
        private static async Task<int> RunProcessAsync(
            string fileName,
            string arguments,
            string workingDirectory,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo(fileName, NormalizeCommand(fileName, arguments))
            {
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                    ? Path.GetDirectoryName(fileName)
                    : workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
            {
                var completion = new TaskCompletionSource<int>();
                process.Exited += (sender, args) =>
                {
                    try
                    {
                        completion.TrySetResult(process.ExitCode);
                    }
                    catch (Exception)
                    {
                        completion.TrySetResult(-1);
                    }
                };

                if (!process.Start())
                {
                    throw new GameDownloadException("无法启动安装程序。");
                }

                using (cancellationToken.Register(() =>
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.Kill();
                        }
                    }
                    catch (Exception)
                    {
                        // The process may already be gone.
                    }

                    completion.TrySetCanceled();
                }))
                {
                    return await completion.Task.ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Some manifests repeat the executable inside the command itself
        /// ("app.exe /silent"), so a leading copy of the process name is dropped
        /// before the argument string is passed to the installer.
        /// </summary>
        private static string NormalizeCommand(string fileName, string command)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return string.Empty;
            }

            string trimmed = command.Trim();
            string expected = Path.GetFileName(fileName) ?? string.Empty;

            int space = trimmed.IndexOf(' ');
            string first = space < 0 ? trimmed : trimmed.Substring(0, space);
            first = first.Trim('"', '\'');

            if (string.IsNullOrEmpty(expected))
            {
                return trimmed;
            }

            bool sameName;
            try
            {
                sameName = string.Equals(first, expected, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(
                               Path.GetFileName(first),
                               expected,
                               StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                sameName = false;
            }

            if (!sameName)
            {
                return trimmed;
            }

            return space < 0 ? string.Empty : trimmed.Substring(space + 1).TrimStart();
        }

        /// <summary>True when the registry path still exists (environment variables expanded).</summary>
        private static bool PathExists(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables((path ?? string.Empty).Trim().Trim('"'));
            if (expanded.Length == 0)
            {
                return false;
            }

            return Directory.Exists(expanded) || File.Exists(expanded);
        }

        private static string ReadRegistryValue(string folder, string valueName)
        {
            if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(valueName))
            {
                return null;
            }

            RegistryKey root;
            string subKey;
            if (!TryGetRegistryRoot(folder, out root, out subKey))
            {
                return null;
            }

            try
            {
                using (RegistryKey key = root.OpenSubKey(subKey))
                {
                    if (key == null)
                    {
                        return null;
                    }

                    object value = key.GetValue(valueName);
                    return value == null ? null : value.ToString();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WriteRegistryValue(string folder, string valueName, string value)
        {
            if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(valueName))
            {
                return;
            }

            RegistryKey root;
            string subKey;
            if (!TryGetRegistryRoot(folder, out root, out subKey))
            {
                return;
            }

            using (RegistryKey key = root.CreateSubKey(subKey))
            {
                if (key == null)
                {
                    throw new GameDownloadException("无法写入注册表：" + folder);
                }

                key.SetValue(valueName, value ?? string.Empty, RegistryValueKind.String);
            }
        }

        private static bool TryGetRegistryRoot(string folder, out RegistryKey root, out string subKey)
        {
            root = null;
            subKey = null;

            string[] parts = folder.Split(
                new[] { '\\' },
                StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                return false;
            }

            int start;
            switch (parts[0].ToUpperInvariant())
            {
                case "HKEY_CURRENT_USER":
                case "HKCU":
                    root = Registry.CurrentUser;
                    start = 1;
                    break;
                case "HKEY_LOCAL_MACHINE":
                case "HKLM":
                    root = Registry.LocalMachine;
                    start = 1;
                    break;
                case "HKEY_CLASSES_ROOT":
                case "HKCR":
                    root = Registry.ClassesRoot;
                    start = 1;
                    break;
                default:
                    root = Registry.CurrentUser;
                    start = 0;
                    break;
            }

            subKey = string.Join("\\", parts.Skip(start));
            return !string.IsNullOrEmpty(subKey);
        }
        private static void ParseClassicProcesses(JArray array, List<ClassicProcess> target)
        {
            if (array == null)
            {
                return;
            }

            foreach (JToken token in array)
            {
                var json = token as JObject;
                if (json == null)
                {
                    continue;
                }

                string file = ReadString(json, "process");
                if (string.IsNullOrEmpty(file))
                {
                    continue;
                }

                target.Add(new ClassicProcess
                {
                    Name = ReadString(json, "name"),
                    File = file,
                    Command = ReadString(json, "command")
                });
            }
        }
        /// <summary>
        /// Keeps the overall and per-file progress correct when a file is
        /// retried. Chunks that landed in an earlier attempt are already in the
        /// resume journal and were already counted, so only the difference
        /// between "bytes now on disk" and "bytes already reported" is added.
        /// </summary>
        private sealed class FileByteAccounting
        {
            private readonly ProgressReporter _overall;
            private readonly FileProgressReporter _file;
            private readonly object _gate = new object();

            private long _journalBytes;
            private long _written;
            private long _reported;

            public FileByteAccounting(ProgressReporter overall, FileProgressReporter file)
            {
                _overall = overall;
                _file = file;
            }

            /// <summary>Starts a new attempt: <paramref name="journalBytes"/> are already on disk.</summary>
            public void BeginAttempt(long journalBytes)
            {
                lock (_gate)
                {
                    _journalBytes = Math.Max(0, journalBytes);
                    _written = 0;
                    ReportLocked(_journalBytes);
                }
            }

            public void AddWritten(long bytes)
            {
                if (bytes <= 0)
                {
                    return;
                }

                lock (_gate)
                {
                    _written += bytes;
                    ReportLocked(_journalBytes + _written);
                }
            }

            /// <summary>
            /// The file has to be downloaded again from scratch (MD5 mismatch):
            /// undo the bytes counted for it so the totals stay honest.
            /// </summary>
            public void Reset()
            {
                lock (_gate)
                {
                    long reported = _reported;
                    _journalBytes = 0;
                    _written = 0;
                    _reported = 0;

                    if (reported > 0)
                    {
                        _overall.AddBytes(-reported);
                        _file.Add(-reported);
                    }
                }
            }

            /// <summary>Pushes the delta between what is on disk and what was reported.</summary>
            private void ReportLocked(long onDiskBytes)
            {
                long delta = onDiskBytes - _reported;
                if (delta == 0)
                {
                    return;
                }

                _reported = onDiskBytes;
                _overall.AddBytes(delta);
                _file.Add(delta);
            }
        }

        /// <summary>Throttled per-file progress, so the file list can show percentages.</summary>
        private sealed class FileProgressReporter
        {
            private readonly string _name;
            private readonly long _size;
            private readonly Action<DownloadFileUpdate> _callback;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private long _bytes;
            private long _lastReportMilliseconds = -1000;

            public FileProgressReporter(string name, long size, Action<DownloadFileUpdate> callback)
            {
                _name = name;
                _size = size;
                _callback = callback;
            }

            public void AddSkipped(long bytes)
            {
                Interlocked.Add(ref _bytes, bytes);
                Report(true);
            }

            public void Add(long bytes)
            {
                if (bytes == 0)
                {
                    return;
                }

                long total = Interlocked.Add(ref _bytes, bytes);
                if (total < 0)
                {
                    Interlocked.Exchange(ref _bytes, 0);
                    total = 0;
                }

                if (bytes < 0)
                {
                    // A restart must be visible at once, not after the throttle.
                    Report(true);
                    return;
                }

                Report(false);
            }

            private void Report(bool force)
            {
                long now = _clock.ElapsedMilliseconds;
                long previous = Interlocked.Read(ref _lastReportMilliseconds);
                if (!force && now - previous < 400)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _lastReportMilliseconds, now, previous) != previous)
                {
                    return;
                }

                Emit();
            }

            private void Emit()
            {
                if (_callback == null)
                {
                    return;
                }

                _callback(new DownloadFileUpdate
                {
                    Name = _name,
                    Size = _size,
                    DownloadedBytes = Interlocked.Read(ref _bytes),
                    Status = "下载中"
                });
            }
        }
        // ----------------- Helpers ----------------- //

        private static string BuildConfigUrl(GameBuildInfo build)
        {
            return Host + ManifestPath
                   + "?app_content_id=" + build.MainContentId.ToString(CultureInfo.InvariantCulture)
                   + "&app_version=" + ManifestAppVersion
                   + "&downloader_version=" + DownloaderVersion
                   + "&is_ssd=1"
                   + "&device_id=" + Uri.EscapeDataString(DeviceIdentity.DeviceId)
                   + "&target_version=" + Uri.EscapeDataString(build.VersionCode);
        }

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            // The distribution endpoints use a certificate the .NET trust store
            // does not always accept; the official downloader ignores validation.
            handler.ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => true;

            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(100) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            return client;
        }

        private static async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken)
        {
            return await GetBytesAsync(url, TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Fetches one URL while respecting the shared connection limit. HTTP
        /// failures are tagged as transient or permanent so the retry loops
        /// only repeat requests that can actually succeed on a second try.
        /// </summary>
        private static async Task<byte[]> GetBytesAsync(
            string url,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            using (await Throttle.AcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    deadline.CancelAfter(timeout);

                    try
                    {
                        using (var response = await Client
                            .GetAsync(url, HttpCompletionOption.ResponseContentRead, deadline.Token)
                            .ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                            {
                                int status = (int)response.StatusCode;
                                throw new GameDownloadException(
                                    "下载请求失败（HTTP " + status + "）：" + url,
                                    null,
                                    IsTransientStatus(status));
                            }

                            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new GameDownloadException("下载请求超时：" + url);
                    }
                }
            }
        }

        /// <summary>
        /// Server errors, rate limiting and request timeouts may succeed on a
        /// retry; other client errors (404, 403, ...) will not.
        /// </summary>
        private static bool IsTransientStatus(int status)
        {
            return status >= 500
                   || status == 408
                   || status == 425
                   || status == 429;
        }

        /// <summary>Applies the connection cap configured for this download run.</summary>
        private static void ApplyConnectionLimit(DownloadOptions options)
        {
            if (options != null)
            {
                Throttle.Limit = options.MaxConnections;
            }
        }

        /// <summary>
        /// Small side requests (index, manifest, config) are usually cheap and
        /// idempotent, so they get their own short retry chain.
        /// </summary>
        private static async Task<byte[]> GetBytesAsyncWithRetry(
            string url,
            DownloadOptions options,
            CancellationToken cancellationToken)
        {
            int maxAttempts = Math.Max(1, options.RetryCount);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await GetBytesAsync(url, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (!IsRetryable(ex) || attempt >= maxAttempts)
                    {
                        throw BuildTransferFailure("请求 " + url, attempt, maxAttempts, ex);
                    }

                    await DelayAsync(options.GetRetryDelayMs(attempt), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        /// <summary>True when repeating the same request can still succeed.</summary>
        private static bool IsRetryable(Exception exception)
        {
            if (exception == null)
            {
                return false;
            }

            var download = exception as GameDownloadException;
            if (download != null)
            {
                return download.IsTransient;
            }

            // Anything not classified explicitly (socket errors, DNS hiccups,
            // IO failures) is worth another try.
            return !(exception is ObjectDisposedException);
        }

        private static GameDownloadException BuildTransferFailure(
            string subject,
            int attempts,
            int maxAttempts,
            Exception inner)
        {
            string reason = inner == null ? string.Empty : inner.Message;
            string scope = attempts <= 1
                ? subject + " 下载失败：" + reason
                : subject + " 重试 " + attempts + "/" + maxAttempts + " 次后仍然失败：" + reason;

            return new GameDownloadException(scope, inner, false);
        }

        /// <summary>Tells the download center that a file is about to be retried.</summary>
        private static void NotifyRetry(
            Action<DownloadFileUpdate> fileUpdate,
            ManifestFile file,
            int attempt,
            int maxAttempts)
        {
            if (fileUpdate == null)
            {
                return;
            }

            fileUpdate(new DownloadFileUpdate
            {
                Name = file.Name,
                Size = file.StageSize,
                DownloadedBytes = -1,
                Status = "重试中",
                RetryAttempt = attempt,
                RetryAttempts = maxAttempts,
                RetryText = "第 " + attempt + "/" + maxAttempts + " 次尝试"
            });
        }

        private static Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
        {
            return milliseconds <= 0
                ? Task.FromResult(true)
                : Task.Delay(milliseconds, cancellationToken);
        }

        /// <summary>
        /// Limits how many HTTP requests may run at once. The limit can change
        /// at runtime (the settings page exposes it), so waiters are rechecked
        /// rather than parked on a fixed-size semaphore.
        /// </summary>
        private sealed class ConnectionThrottle
        {
            private readonly object _gate = new object();
            private readonly LinkedList<Waiter> _waiters = new LinkedList<Waiter>();

            private int _limit = SettingsStore.DefaultMaxConnections;
            private int _inFlight;

            public int Limit
            {
                get
                {
                    lock (_gate)
                    {
                        return _limit;
                    }
                }

                set
                {
                    lock (_gate)
                    {
                        _limit = Math.Max(1, Math.Min(64, value));
                        GrantWaitersLocked();
                    }
                }
            }

            public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var waiter = new Waiter();
                    CancellationTokenRegistration registration = default(CancellationTokenRegistration);

                    lock (_gate)
                    {
                        if (_inFlight < _limit)
                        {
                            _inFlight++;
                            return new Lease(this);
                        }

                        _waiters.AddLast(waiter);
                    }

                    try
                    {
                        registration = cancellationToken.Register(state => Cancel(state), waiter);
                        await waiter.Task.ConfigureAwait(false);
                    }
                    finally
                    {
                        registration.Dispose();
                    }

                    // The slot was handed over and the token fired in the same
                    // instant; whichever touched the waiter first owns it.
                    lock (_gate)
                    {
                        if (!waiter.Cancelled)
                        {
                            waiter.Consumed = true;
                            return new Lease(this);
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            private void Cancel(object state)
            {
                var waiter = (Waiter)state;
                lock (_gate)
                {
                    if (waiter.Cancelled || waiter.Consumed)
                    {
                        // Consumed: the caller owns the slot and releases it.
                        // Cancelled: handled already.
                        return;
                    }

                    waiter.Cancelled = true;

                    // Still queued: dropping it from the queue is enough.
                    if (_waiters.Remove(waiter))
                    {
                        waiter.Complete(false);
                        return;
                    }

                    // Granted but not picked up yet: give the slot back.
                    if (_inFlight > 0)
                    {
                        _inFlight--;
                    }

                    waiter.Complete(false);
                    GrantWaitersLocked();
                }
            }

            private void Release()
            {
                lock (_gate)
                {
                    if (_inFlight > 0)
                    {
                        _inFlight--;
                    }

                    GrantWaitersLocked();
                }
            }

            private void GrantWaitersLocked()
            {
                while (_waiters.First != null && _inFlight < _limit)
                {
                    Waiter waiter = _waiters.First.Value;
                    _waiters.RemoveFirst();
                    _inFlight++;
                    waiter.Complete(true);
                }
            }

            private sealed class Waiter
            {
                private readonly TaskCompletionSource<bool> _source =
                    new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                /// <summary>Set when the slot has been handed back or given away.</summary>
                public bool Cancelled { get; set; }

                /// <summary>Set once the caller has taken ownership of the slot.</summary>
                public bool Consumed { get; set; }

                public Task Task
                {
                    get { return _source.Task; }
                }

                public void Complete(bool granted)
                {
                    if (granted)
                    {
                        _source.TrySetResult(true);
                    }
                    else
                    {
                        _source.TrySetCanceled();
                    }
                }
            }

            private sealed class Lease : IDisposable
            {
                private ConnectionThrottle _owner;

                public Lease(ConnectionThrottle owner)
                {
                    _owner = owner;
                }

                public void Dispose()
                {
                    ConnectionThrottle owner = Interlocked.Exchange(ref _owner, null);
                    if (owner != null)
                    {
                        owner.Release();
                    }
                }
            }
        }

        private static async Task<JObject> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            byte[] body = await GetBytesAsync(url, cancellationToken).ConfigureAwait(false);
            string text = System.Text.Encoding.UTF8.GetString(body);

            try
            {
                return JObject.Parse(text);
            }
            catch (JsonException)
            {
                throw new GameDownloadException("服务器返回了无法解析的 JSON：" + url);
            }
        }

        private static string ResolvePath(string rootWithSeparator, string relativeName)
        {
            string normalized = relativeName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);

            string full = Path.GetFullPath(Path.Combine(rootWithSeparator, normalized));
            if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new GameDownloadException("清单中的文件路径不合法：" + relativeName);
            }

            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            return full;
        }

        private static void EnsureFileSize(string path, long size)
        {
            if (File.Exists(path) && new FileInfo(path).Length == size)
            {
                return;
            }

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.SetLength(size);
            }
        }

        private static long SumBlockSize(Dictionary<string, List<ChunkBlock>> blocks, string chunkId)
        {
            List<ChunkBlock> list;
            if (!blocks.TryGetValue(chunkId, out list))
            {
                return 0;
            }

            long total = 0;
            foreach (ChunkBlock block in list)
            {
                total += block.Size;
            }

            return total;
        }

        private static string ComputeFileMd5(
            string path,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            using (var md5 = MD5.Create())
            using (var stream = new FileStream(
                       path,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.Read,
                       1024 * 1024))
            {
                byte[] buffer = new byte[1024 * 1024];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    md5.TransformBlock(buffer, 0, read, null, 0);
                }

                md5.TransformFinalBlock(buffer, 0, 0);
                return ToHex(md5.Hash);
            }
        }

        private static string ComputeMd5(byte[] data)
        {
            using (var md5 = MD5.Create())
            {
                return ToHex(md5.ComputeHash(data));
            }
        }

        private static string ToHex(byte[] hash)
        {
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string ReadString(JObject json, string name)
        {
            if (json == null)
            {
                return null;
            }

            JToken token = json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return null;
            }

            return token.ToString();
        }

        private static int ReadInt(JObject json, string name, int fallback)
        {
            JToken token = json == null ? null : json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }

            int value;
            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value
                : fallback;
        }

        private static bool ReadBool(JObject json, string name)
        {
            JToken token = json == null ? null : json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return false;
            }

            if (token.Type == JTokenType.Boolean)
            {
                return token.Value<bool>();
            }

            int value;
            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                   && value != 0;
        }

        private static long ReadLong(JObject json, string name)
        {
            JToken token = json == null ? null : json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return 0;
            }

            long value;
            return long.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value
                : 0;
        }

        private static string DescribeError(JObject json)
        {
            if (json == null)
            {
                return "未知错误。";
            }

            string message = ReadString(json, "msg");
            if (string.IsNullOrEmpty(message))
            {
                message = ReadString(json, "message");
            }

            if (string.IsNullOrEmpty(message))
            {
                message = ReadString(json, "reason");
            }

            return string.IsNullOrEmpty(message) ? "未知错误。" : message;
        }

        private static void Report(IProgress<DownloadProgressReport> progress, string phase)
        {
            if (progress == null)
            {
                return;
            }

            progress.Report(new DownloadProgressReport { Phase = phase });
        }

        // ----------------- Progress plumbing ----------------- //

        private sealed class ProgressReporter
        {
            private readonly IProgress<DownloadProgressReport> _progress;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly long _totalBytes;
            private readonly int _totalFiles;
            private readonly object _gate = new object();

            private long _downloadedBytes;
            private long _lastReportMilliseconds = -1000;
            private int _completedFiles;
            private string _currentFile;

            public ProgressReporter(
                IProgress<DownloadProgressReport> progress,
                long totalBytes,
                int totalFiles)
            {
                _progress = progress;
                _totalBytes = totalBytes;
                _totalFiles = totalFiles;
            }

            public void AddBytes(long bytes)
            {
                if (bytes == 0)
                {
                    return;
                }

                // Negative deltas only come from a file being restarted after an
                // MD5 mismatch; they keep the overall counter honest.
                long total = Interlocked.Add(ref _downloadedBytes, bytes);
                if (total < 0)
                {
                    Interlocked.Exchange(ref _downloadedBytes, 0);
                }

                MaybeReport();
            }

            public void AddSkippedBytes(long bytes)
            {
                AddBytes(bytes);
            }

            public void SetCurrentFile(string name)
            {
                lock (_gate)
                {
                    _currentFile = name;
                }

                ReportNow();
            }

            public void MarkFileDone()
            {
                Interlocked.Increment(ref _completedFiles);
                ReportNow();
            }

            public void Complete()
            {
                ReportNow();
            }

            private void MaybeReport()
            {
                long now = _clock.ElapsedMilliseconds;
                if (now - Interlocked.Read(ref _lastReportMilliseconds) < 150)
                {
                    return;
                }

                Interlocked.Exchange(ref _lastReportMilliseconds, now);
                ReportCore();
            }

            private void ReportNow()
            {
                Interlocked.Exchange(ref _lastReportMilliseconds, _clock.ElapsedMilliseconds);
                ReportCore();
            }

            private void ReportCore()
            {
                if (_progress == null)
                {
                    return;
                }

                var report = new DownloadProgressReport
                {
                    TotalBytes = _totalBytes,
                    DownloadedBytes = Interlocked.Read(ref _downloadedBytes),
                    TotalFiles = _totalFiles,
                    CompletedFiles = _completedFiles,
                    FailedFiles = 0,
                    Phase = "下载中"
                };

                lock (_gate)
                {
                    report.CurrentFile = _currentFile;
                }

                _progress.Report(report);
            }
        }

        // ----------------- Resume journal ----------------- //

        private sealed class DownloadProgressStore
        {
            private readonly string _path;
            private readonly object _gate = new object();
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private long _lastSaveMilliseconds;
            private Dictionary<string, List<string>> _data;

            public DownloadProgressStore(string path)
            {
                _path = path;
                _data = Load(path);
            }

            public HashSet<string> GetCompletedChunks(string fileName)
            {
                lock (_gate)
                {
                    List<string> chunks;
                    if (_data.TryGetValue(fileName, out chunks))
                    {
                        return new HashSet<string>(chunks, StringComparer.Ordinal);
                    }

                    return new HashSet<string>(StringComparer.Ordinal);
                }
            }

            public void MarkChunkCompleted(string fileName, string chunkId)
            {
                lock (_gate)
                {
                    List<string> chunks;
                    if (!_data.TryGetValue(fileName, out chunks))
                    {
                        chunks = new List<string>();
                        _data[fileName] = chunks;
                    }

                    if (!chunks.Contains(chunkId))
                    {
                        chunks.Add(chunkId);
                    }

                    if (_clock.ElapsedMilliseconds - _lastSaveMilliseconds >= 2000)
                    {
                        SaveLocked();
                    }
                }
            }

            public void RemoveFile(string fileName)
            {
                lock (_gate)
                {
                    if (_data.Remove(fileName))
                    {
                        SaveLocked();
                    }
                }
            }

            public void Flush()
            {
                lock (_gate)
                {
                    if (_data.Count > 0)
                    {
                        SaveLocked();
                    }
                }
            }

            public void ClearAll()
            {
                lock (_gate)
                {
                    _data.Clear();
                    try
                    {
                        if (File.Exists(_path))
                        {
                            File.Delete(_path);
                        }
                    }
                    catch
                    {
                        // The journal is best-effort.
                    }
                }
            }

            private void SaveLocked()
            {
                _lastSaveMilliseconds = _clock.ElapsedMilliseconds;
                try
                {
                    string directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, JsonConvert.SerializeObject(_data));
                    if (File.Exists(_path))
                    {
                        File.Replace(temp, _path, null);
                    }
                    else
                    {
                        File.Move(temp, _path);
                    }
                }
                catch
                {
                    // Progress persistence must never break the download.
                }
            }

            private static Dictionary<string, List<string>> Load(string path)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        return new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    }

                    var data = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(
                        File.ReadAllText(path));

                    return data ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
                }
                catch
                {
                    return new Dictionary<string, List<string>>(StringComparer.Ordinal);
                }
            }
        }
    }
}
