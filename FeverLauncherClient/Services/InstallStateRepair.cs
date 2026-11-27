using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FeverLauncherClient.Models;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Older install records only stored the download folder, so a game that was
    /// installed to a custom path looked "not installed" on the home page. This
    /// repairs those records from the game's install script: the registry value
    /// named "install" stores the install path, and a game counts as installed
    /// only when that value exists and the path it stores exists.
    /// </summary>
    public sealed class InstallStateRepair
    {
        private static readonly Lazy<InstallStateRepair> LazyInstance =
            new Lazy<InstallStateRepair>(() => new InstallStateRepair());

        private readonly GameDownloadService _service;

        private InstallStateRepair()
        {
            _service = GameDownloadService.Instance;
        }

        public static InstallStateRepair Instance
        {
            get { return LazyInstance.Value; }
        }

        /// <summary>Repairs every recorded game in the background.</summary>
        public async Task RunAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            InstallRegistry registry = InstallRegistry.Instance;

            foreach (InstalledGame game in registry.Games.ToList())
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                try
                {
                    await RepairAsync(game, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[InstallStateRepair] app " + game.AppId + ": " + ex.Message);
                }
            }
        }

        private async Task RepairAsync(InstalledGame game, CancellationToken cancellationToken)
        {
            bool hasRegistryInfo = !string.IsNullOrEmpty(game.RegistryFolder)
                                   && !string.IsNullOrEmpty(game.InstallValueName);

            if (hasRegistryInfo)
            {
                // Already registry based: only refresh the folder it points at.
                string before = game.Folder;
                RefreshFromRegistry(game);
                if (!string.Equals(before, game.Folder, StringComparison.OrdinalIgnoreCase))
                {
                    Apply(game);
                }

                return;
            }

            bool folderExists = !string.IsNullOrEmpty(game.Folder) && Directory.Exists(game.Folder);
            if (folderExists && game.DownloadMode != 1)
            {
                // Direct file download: there is no registry entry to check.
                return;
            }

            // The install script is the only place that maps the app to its
            // registry folder / value names.
            ClassicPackage package = await _service
                .GetClassicPackageAsync(game.AppId, null, cancellationToken)
                .ConfigureAwait(false);

            ClassicRegistryEntry installEntry = null;
            ClassicRegistryKey installKey = null;
            ClassicRegistryKey startKey = null;

            foreach (ClassicRegistryEntry entry in package.InstallScript.RegistryEntries)
            {
                foreach (ClassicRegistryKey key in entry.Keys)
                {
                    if (string.Equals(key.Name, "install", StringComparison.OrdinalIgnoreCase))
                    {
                        installEntry = entry;
                        installKey = key;
                    }
                    else if (string.Equals(key.Name, "start", StringComparison.OrdinalIgnoreCase))
                    {
                        startKey = key;
                    }
                }
            }

            if (installEntry == null || installKey == null || string.IsNullOrEmpty(installKey.Key))
            {
                return;
            }

            game.RegistryFolder = installEntry.Folder;
            game.InstallValueName = installKey.Key;
            game.StartupValueName = startKey == null ? null : startKey.Key;
            game.DownloadMode = package.DownloadMode;

            if (string.IsNullOrEmpty(game.WorkingDirectory))
            {
                game.WorkingDirectory = package.WorkingDirectory;
            }

            if (string.IsNullOrEmpty(game.StartupPath))
            {
                game.StartupPath = package.StartupPath;
            }

            if (string.IsNullOrEmpty(game.UninstallFile)
                && package.InstallScript.UninstallProcesses.Count > 0)
            {
                ClassicProcess uninstall = package.InstallScript.UninstallProcesses.FirstOrDefault(
                    step => !string.IsNullOrEmpty(step.Name)
                            && step.Name.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0);

                if (uninstall == null)
                {
                    uninstall = package.InstallScript.UninstallProcesses[0];
                }

                game.UninstallFile = uninstall.File;
                game.UninstallCommand = uninstall.Command;
            }

            RefreshFromRegistry(game);

            // Persist the mapping so later checks never need the network again.
            Apply(game);
        }

        /// <summary>Saves on the UI thread so the home page refreshes immediately.</summary>
        private static void Apply(InstalledGame game)
        {
            InstallRegistry registry = InstallRegistry.Instance;
            if (Application.Current == null)
            {
                registry.Set(game);
                return;
            }

            var ignored = Application.Current.Dispatcher.BeginInvoke(new Action(() => registry.Set(game)));
        }

        private static void RefreshFromRegistry(InstalledGame game)
        {
            string installPath = InstallRegistry.ReadRegistryValue(game.RegistryFolder, game.InstallValueName);
            if (string.IsNullOrEmpty(installPath))
            {
                return;
            }

            string expanded = PathExists(installPath) ? Expand(installPath) : null;
            if (!string.IsNullOrEmpty(expanded))
            {
                game.Folder = expanded;
            }

            if (!string.IsNullOrEmpty(game.StartupValueName))
            {
                string startValue = InstallRegistry.ReadRegistryValue(game.RegistryFolder, game.StartupValueName);
                if (!string.IsNullOrEmpty(startValue))
                {
                    game.StartupPath = startValue.Trim().Trim('"');
                }
            }
        }

        private static bool PathExists(string path)
        {
            return !string.IsNullOrEmpty(Expand(path));
        }

        private static string Expand(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables((path ?? string.Empty).Trim().Trim('"'));
            if (expanded.Length == 0)
            {
                return null;
            }

            return Directory.Exists(expanded) || File.Exists(expanded) ? expanded : null;
        }
    }
}
