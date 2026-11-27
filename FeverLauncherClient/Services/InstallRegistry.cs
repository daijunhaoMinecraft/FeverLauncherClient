using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Common;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>One game recorded as downloaded by this launcher.</summary>
    public sealed class InstalledGame
    {
        public int AppId { get; set; }

        public string Name { get; set; }

        /// <summary>Internal app name (e.g. MC / MCBedrock).</summary>
        public string AppName { get; set; }

        public string Folder { get; set; }

        public string Version { get; set; }

        /// <summary>Executable relative to Folder (or absolute), when known.</summary>
        public string StartupPath { get; set; }

        /// <summary>Command line the store launcher passes to StartupPath.</summary>
        public string StartupParams { get; set; }

        public string WorkingDirectory { get; set; }

        public string UninstallFile { get; set; }

        public string UninstallCommand { get; set; }

        /// <summary>Registry folder + value names written by an installer-type game.</summary>
        public string RegistryFolder { get; set; }

        public string InstallValueName { get; set; }

        public string StartupValueName { get; set; }

        /// <summary>True when the game was bound from an existing official install.</summary>
        public bool IsImported { get; set; }

        public int DownloadMode { get; set; }

        public DateTime CompletedAt { get; set; }
    }

    /// <summary>
    /// Keeps track of which games were downloaded by the launcher so the home page
    /// can tell "owned but not installed" from "ready to launch".
    /// </summary>
    public sealed class InstallRegistry : ObservableObject
    {
        private static readonly Lazy<InstallRegistry> LazyInstance =
            new Lazy<InstallRegistry>(() => new InstallRegistry());

        private readonly object _gate = new object();
        private readonly Dictionary<int, InstalledGame> _games = new Dictionary<int, InstalledGame>();

        private InstallRegistry()
        {
            Load();
        }

        public static InstallRegistry Instance
        {
            get { return LazyInstance.Value; }
        }

        public event EventHandler Changed;

        /// <summary>
        /// Installed state comes from the installer's registry value named
        /// "install": the value must still exist and the path it stores must
        /// exist. Games without registry information (direct file downloads)
        /// fall back to the recorded folder.
        /// </summary>
        public bool IsInstalled(int appId)
        {
            InstalledGame game;
            lock (_gate)
            {
                if (!_games.TryGetValue(appId, out game))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(game.RegistryFolder) && !string.IsNullOrEmpty(game.InstallValueName))
            {
                string installPath = ReadRegistryValue(game.RegistryFolder, game.InstallValueName);
                if (string.IsNullOrEmpty(installPath))
                {
                    return false;
                }

                return PathExists(installPath);
            }

            return !string.IsNullOrEmpty(game.Folder) && Directory.Exists(game.Folder);
        }

        /// <summary>Reads the registry path a game was installed to, when known.</summary>
        public string GetInstallPath(InstalledGame game)
        {
            if (game != null
                && !string.IsNullOrEmpty(game.RegistryFolder)
                && !string.IsNullOrEmpty(game.InstallValueName))
            {
                string installPath = ReadRegistryValue(game.RegistryFolder, game.InstallValueName);
                if (!string.IsNullOrEmpty(installPath))
                {
                    return installPath;
                }
            }

            return game == null ? null : game.Folder;
        }

        private static bool PathExists(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables((path ?? string.Empty).Trim().Trim('"'));
            if (expanded.Length == 0)
            {
                return false;
            }

            return Directory.Exists(expanded) || File.Exists(expanded);
        }

        /// <summary>Reads a registry value written by an installer (folder + value name).</summary>
        internal static string ReadRegistryValue(string folder, string valueName)
        {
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

        private static bool TryGetRegistryRoot(string folder, out RegistryKey root, out string subKey)
        {
            root = null;
            subKey = null;

            string[] parts = (folder ?? string.Empty).Split(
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

        public InstalledGame Get(int appId)
        {
            lock (_gate)
            {
                InstalledGame game;
                return _games.TryGetValue(appId, out game) ? game : null;
            }
        }

        public IReadOnlyList<InstalledGame> Games
        {
            get
            {
                lock (_gate)
                {
                    return _games.Values.ToList();
                }
            }
        }

        public void Set(InstalledGame game)
        {
            if (game == null || game.AppId <= 0)
            {
                return;
            }

            if (game.CompletedAt == default(DateTime))
            {
                game.CompletedAt = DateTime.Now;
            }

            lock (_gate)
            {
                _games[game.AppId] = game;
            }

            Save();
            RaiseChanged();
        }

        public void Remove(int appId)
        {
            bool removed;
            lock (_gate)
            {
                removed = _games.Remove(appId);
            }

            if (removed)
            {
                Save();
                RaiseChanged();
            }
        }

        private void RaiseChanged()
        {
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private static string RegistryPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName,
                    "installed.json");
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(RegistryPath))
                {
                    return;
                }

                JObject json = JObject.Parse(File.ReadAllText(RegistryPath));
                var games = json["games"] as JArray;
                if (games == null)
                {
                    return;
                }

                foreach (JToken token in games)
                {
                    var entry = token as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    var game = new InstalledGame
                    {
                        AppId = entry["app_id"] == null ? 0 : entry["app_id"].Value<int>(),
                        Name = entry["name"]?.ToString(),
                        AppName = entry["app_name"]?.ToString(),
                        Folder = entry["folder"]?.ToString(),
                        Version = entry["version"]?.ToString(),
                        StartupPath = entry["startup_path"]?.ToString(),
                        StartupParams = entry["startup_params"]?.ToString(),
                        WorkingDirectory = entry["working_directory"]?.ToString(),
                        UninstallFile = entry["uninstall_file"]?.ToString(),
                        UninstallCommand = entry["uninstall_command"]?.ToString(),
                        RegistryFolder = entry["registry_folder"]?.ToString(),
                        InstallValueName = entry["install_value"]?.ToString(),
                        StartupValueName = entry["startup_value"]?.ToString(),
                        IsImported = entry["imported"] != null && entry["imported"].Value<bool>(),
                        DownloadMode = entry["download_mode"] == null ? 0 : entry["download_mode"].Value<int>()
                    };

                    if (entry["completed_at"] != null)
                    {
                        DateTime completedAt;
                        DateTime.TryParse(entry["completed_at"].ToString(), out completedAt);
                        game.CompletedAt = completedAt;
                    }

                    if (game.AppId > 0 && !string.IsNullOrEmpty(game.Folder))
                    {
                        _games[game.AppId] = game;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[InstallRegistry] 读取记录失败: " + ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(RegistryPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                JArray games;
                lock (_gate)
                {
                    games = new JArray(_games.Values.Select(game => new JObject
                    {
                        ["app_id"] = game.AppId,
                        ["name"] = game.Name,
                        ["app_name"] = game.AppName,
                        ["folder"] = game.Folder,
                        ["version"] = game.Version,
                        ["startup_path"] = game.StartupPath,
                        ["startup_params"] = game.StartupParams,
                        ["working_directory"] = game.WorkingDirectory,
                        ["uninstall_file"] = game.UninstallFile,
                        ["uninstall_command"] = game.UninstallCommand,
                        ["registry_folder"] = game.RegistryFolder,
                        ["install_value"] = game.InstallValueName,
                        ["startup_value"] = game.StartupValueName,
                        ["imported"] = game.IsImported,
                        ["download_mode"] = game.DownloadMode,
                        ["completed_at"] = game.CompletedAt.ToString("o")
                    }));
                }

                var json = new JObject { ["games"] = games };
                File.WriteAllText(RegistryPath, json.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[InstallRegistry] 保存记录失败: " + ex.Message);
            }
        }
    }
}
