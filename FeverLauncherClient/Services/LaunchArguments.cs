using System;
using System.Globalization;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Command line of the launcher, used by the generated desktop shortcuts:
    ///
    ///   FeverLauncherClient.exe --launch 81 --headless
    ///   FeverLauncherClient.exe --launch 81 --auto-close
    ///
    /// --launch &lt;app id&gt;  starts that game automatically.
    /// --headless          runs without the launcher UI (launch + login only).
    /// --auto-close        closes the launcher window once the game started.
    /// </summary>
    public sealed class LaunchArguments
    {
        public int AppId { get; private set; }

        public bool Headless { get; private set; }

        public bool AutoClose { get; private set; }

        /// <summary>True when a game id was passed on the command line.</summary>
        public bool HasGame
        {
            get { return AppId > 0; }
        }

        public static LaunchArguments Parse(string[] args)
        {
            var parsed = new LaunchArguments();

            if (args == null)
            {
                return parsed;
            }

            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i] == null ? string.Empty : args[i].Trim();
                if (argument.Length == 0)
                {
                    continue;
                }

                string name = argument;
                string value = null;

                int separator = argument.IndexOf('=');
                if (separator > 0)
                {
                    name = argument.Substring(0, separator);
                    value = argument.Substring(separator + 1);
                }

                if (Is(name, "--headless") || Is(name, "-headless") || Is(name, "/headless"))
                {
                    parsed.Headless = true;
                    continue;
                }

                if (Is(name, "--auto-close") || Is(name, "-autoclose") || Is(name, "/autoclose"))
                {
                    parsed.AutoClose = true;
                    continue;
                }

                if (Is(name, "--launch") || Is(name, "--game") || Is(name, "-launch"))
                {
                    if (value == null
                        && i + 1 < args.Length
                        && args[i + 1] != null
                        && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        value = args[++i];
                    }

                    int appId;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out appId)
                        && appId > 0)
                    {
                        parsed.AppId = appId;
                    }
                }
            }

            // Headless without a game makes no sense; fall back to the normal UI.
            if (!parsed.HasGame)
            {
                parsed.Headless = false;
                parsed.AutoClose = false;
            }

            return parsed;
        }

        private static bool Is(string value, string expected)
        {
            return string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
