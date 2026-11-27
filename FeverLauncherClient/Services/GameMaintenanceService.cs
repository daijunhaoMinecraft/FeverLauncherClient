using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Models;
using Microsoft.Win32;

namespace FeverLauncherClient.Services
{
    /// <summary>Result of an uninstall / import operation.</summary>
    public sealed class MaintenanceResult
    {
        public bool Succeeded { get; set; }

        public string Message { get; set; }
    }

    /// <summary>
    /// Game maintenance outside of the download flow: importing games installed by
    /// the official FeverGames store, verifying installed files and uninstalling.
    /// </summary>
    public sealed class GameMaintenanceService
    {
        private const string StoreGameRegistryPath = @"SOFTWARE\FeverGames\FeverGamesInstaller\game";

        private static readonly Lazy<GameMaintenanceService> LazyInstance =
            new Lazy<GameMaintenanceService>(() => new GameMaintenanceService());

        public static GameMaintenanceService Instance
        {
            get { return LazyInstance.Value; }
        }

        // ----------------- Import ----------------- //

        /// <summary>
        /// Finds games installed by the official store: it records the install
        /// directory, startup path and version under
        /// HKCU\SOFTWARE\FeverGames\FeverGamesInstaller\game\&lt;app id&gt;.
        /// </summary>
        public IReadOnlyList<ImportCandidate> DetectImportCandidates()
        {
            var candidates = new List<ImportCandidate>();

            try
            {
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(StoreGameRegistryPath))
                {
                    if (root == null)
                    {
                        return candidates;
                    }

                    foreach (string name in root.GetSubKeyNames())
                    {
                        int appId;
                        if (!int.TryParse(name, out appId) || appId <= 0)
                        {
                            continue;
                        }

                        using (RegistryKey gameKey = root.OpenSubKey(name))
                        {
                            if (gameKey == null)
                            {
                                continue;
                            }

                            string installPath = ReadValue(gameKey, "InstallPath");
                            if (string.IsNullOrEmpty(installPath))
                            {
                                installPath = ReadValue(gameKey, "LastInstallPath");
                            }

                            if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath))
                            {
                                continue;
                            }

                            InstalledGame existing = InstallRegistry.Instance.Get(appId);
                            if (existing != null && Directory.Exists(InstallRegistry.Instance.GetInstallPath(existing)))
                            {
                                continue;
                            }

                            string displayName = ReadValue(gameKey, "DisplayName");
                            if (string.IsNullOrEmpty(displayName))
                            {
                                displayName = "游戏 " + appId;
                            }

                            candidates.Add(new ImportCandidate
                            {
                                AppId = appId,
                                DisplayName = displayName.Trim(),
                                InstallPath = installPath.Trim(),
                                StartupPath = ReadValue(gameKey, "StartupPath"),
                                StartupParams = ReadValue(gameKey, "StartupParams"),
                                VersionCode = ReadValue(gameKey, "VersionCode")
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[GameMaintenance] 扫描官方安装记录失败: " + ex.Message);
            }

            return candidates
                .OrderBy(candidate => candidate.AppId)
                .ToList();
        }

        /// <summary>Registers the selected official installations as installed games.</summary>
        public int ImportGames(IEnumerable<ImportCandidate> candidates)
        {
            if (candidates == null)
            {
                return 0;
            }

            int imported = 0;
            foreach (ImportCandidate candidate in candidates)
            {
                if (candidate == null
                    || candidate.AppId <= 0
                    || string.IsNullOrEmpty(candidate.InstallPath)
                    || !Directory.Exists(candidate.InstallPath))
                {
                    continue;
                }

                InstallRegistry.Instance.Set(new InstalledGame
                {
                    AppId = candidate.AppId,
                    Name = candidate.DisplayName,
                    Folder = candidate.InstallPath,
                    Version = candidate.VersionCode,
                    StartupPath = candidate.StartupPath,
                    StartupParams = candidate.StartupParams,
                    WorkingDirectory = candidate.InstallPath,
                    IsImported = true,
                    // Installed by the official installer; the launcher discovers
                    // its real package type from the server by app id.
                    DownloadMode = 0,
                    CompletedAt = DateTime.Now
                });

                imported++;
            }

            return imported;
        }

        // ----------------- Verify ----------------- //

        /// <summary>Checks the installed files of one game against its manifest.</summary>
        public async Task<IntegrityVerificationResult> VerifyAsync(
            int appId,
            IProgress<int> progress,
            CancellationToken cancellationToken)
        {
            InstalledGame record = InstallRegistry.Instance.Get(appId);
            if (record == null)
            {
                throw new GameLaunchException("没有找到该游戏的安装记录。");
            }

            string folder = InstallRegistry.Instance.GetInstallPath(record);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                throw new GameLaunchException("游戏安装目录不存在：" + (folder ?? "(未知)"));
            }

            GameDownloadService service = GameDownloadService.Instance;
            GameBuildInfo build = await service
                .GetBuildInfoAsync(appId, record.Version, cancellationToken)
                .ConfigureAwait(false);

            bool chunked = !string.IsNullOrEmpty(build.VersionCode)
                           && build.VersionCode.StartsWith("v3_", StringComparison.OrdinalIgnoreCase);

            if (!chunked)
            {
                // Classic installer packages do not expose a per-file manifest.
                return new IntegrityVerificationResult
                {
                    IsSupported = false,
                    TotalFiles = 0
                };
            }

            GameManifest manifest = await service
                .GetManifestAsync(build, null, cancellationToken)
                .ConfigureAwait(false);

            return await service
                .VerifyFilesAsync(manifest, folder, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        // ----------------- Uninstall ----------------- //

        /// <summary>Runs the game uninstaller and removes its files and record.</summary>
        public async Task<MaintenanceResult> UninstallAsync(int appId, CancellationToken cancellationToken)
        {
            InstalledGame record = InstallRegistry.Instance.Get(appId);
            if (record == null)
            {
                return new MaintenanceResult
                {
                    Succeeded = false,
                    Message = "没有找到该游戏的安装记录。"
                };
            }

            try
            {
                if (!string.IsNullOrEmpty(record.UninstallFile)
                    || !string.IsNullOrEmpty(record.RegistryFolder))
                {
                    bool uninstalled = await GameDownloadService.Instance
                        .RunUninstallerAsync(record, cancellationToken)
                        .ConfigureAwait(false);

                    if (!uninstalled)
                    {
                        return new MaintenanceResult
                        {
                            Succeeded = false,
                            Message = "卸载程序没有完成卸载，游戏文件仍在：" + record.Folder
                        };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new MaintenanceResult
                {
                    Succeeded = false,
                    Message = "卸载失败：" + ex.Message
                };
            }

            string installFolder = InstallRegistry.Instance.GetInstallPath(record);

            // Imported games may ship their own uninstaller without a registry script.
            if (record.IsImported && string.IsNullOrEmpty(record.UninstallFile) && !string.IsNullOrEmpty(installFolder))
            {
                string uninstaller = Path.Combine(installFolder, "uninstall.exe");
                if (File.Exists(uninstaller))
                {
                    try
                    {
                        using (Process process = Process.Start(new ProcessStartInfo(uninstaller)
                        {
                            WorkingDirectory = installFolder,
                            UseShellExecute = false
                        }))
                        {
                            if (process != null)
                            {
                                process.WaitForExit(120000);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[GameMaintenance] 运行卸载程序失败: " + ex.Message);
                    }
                }
            }

            DeleteDirectory(installFolder);
            DeleteDirectory(record.Folder);

            // Installer games keep their downloaded package in a sibling folder.
            if (!string.IsNullOrEmpty(record.Name))
            {
                DeleteDirectory(Path.Combine(
                    SettingsStore.Instance.DownloadDirectory,
                    SafeFolderName(record.Name) + "_" + appId));
            }

            InstallRegistry.Instance.Remove(appId);

            return new MaintenanceResult
            {
                Succeeded = true,
                Message = "已卸载 " + (string.IsNullOrEmpty(record.Name) ? "游戏" : record.Name) + "。"
            };
        }

        // ----------------- Helpers ----------------- //

        private static string ReadValue(RegistryKey key, string name)
        {
            object value = key.GetValue(name);
            return value == null ? null : value.ToString();
        }

        private static void DeleteDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return;
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Directory.Delete(path, true);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 4)
                    {
                        Debug.WriteLine("[GameMaintenance] 删除目录失败 " + path + ": " + ex.Message);
                        return;
                    }

                    Thread.Sleep(250);
                }
            }
        }

        private static string SafeFolderName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            return builder.ToString();
        }
    }
}
