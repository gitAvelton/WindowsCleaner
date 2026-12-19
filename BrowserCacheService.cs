using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WindowsCleaner
{
    /// <summary>
    /// Ermittelt die Cache-Ordner der unterstützten Browser. Es werden nur
    /// Cache-Ordner rekursiv geleert – nie Cookies, Passwörter oder Profile.
    /// </summary>
    public static class BrowserCacheService
    {
        public static IReadOnlyList<string> Names { get; } =
            new[] { "Edge", "Chrome", "Firefox", "Vivaldi", "Opera", "Brave" };

        public static IReadOnlyList<string> GetCachePaths(string browserName)
        {
            try
            {
                return browserName switch
                {
                    "Edge" => GetChromiumCachePaths(@"Microsoft\Edge\User Data"),
                    "Chrome" => GetChromiumCachePaths(@"Google\Chrome\User Data"),
                    "Vivaldi" => GetChromiumCachePaths(@"Vivaldi\User Data"),
                    "Brave" => GetChromiumCachePaths(@"BraveSoftware\Brave-Browser\User Data"),
                    "Opera" => GetDirectCachePaths(@"Opera Software\Opera Stable"),
                    "Firefox" => GetFirefoxCachePaths(),
                    _ => Array.Empty<string>()
                };
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static string LocalAppDataPath(string relativePath) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), relativePath);

        /// <summary>Chromium-Browser: Cache-Ordner aller Profile unter „User Data“.</summary>
        private static IReadOnlyList<string> GetChromiumCachePaths(string relativeUserDataPath)
        {
            string root = LocalAppDataPath(relativeUserDataPath);
            if (!Directory.Exists(root))
                return Array.Empty<string>();

            var paths = new List<string>();
            IEnumerable<string> profileDirs;
            try
            {
                profileDirs = Directory.EnumerateDirectories(root)
                    .OrderByDescending(p => string.Equals(Path.GetFileName(p), "Default", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return Array.Empty<string>();
            }

            foreach (string profileDir in profileDirs)
            {
                string dirName = Path.GetFileName(profileDir);
                if (string.Equals(dirName, "System Profile", StringComparison.OrdinalIgnoreCase))
                    continue;

                string cachePath = Path.Combine(profileDir, "Cache");
                if (Directory.Exists(cachePath))
                    paths.Add(cachePath);
            }

            return paths;
        }

        private static IReadOnlyList<string> GetDirectCachePaths(string relativeProfilePath)
        {
            string cachePath = LocalAppDataPath(Path.Combine(relativeProfilePath, "Cache"));
            return Directory.Exists(cachePath) ? new[] { cachePath } : Array.Empty<string>();
        }

        /// <summary>Firefox: „cache2“-Ordner aller lokaler Profile.</summary>
        private static IReadOnlyList<string> GetFirefoxCachePaths()
        {
            string profilesRoot = LocalAppDataPath(@"Mozilla\Firefox\Profiles");
            if (!Directory.Exists(profilesRoot))
                return Array.Empty<string>();

            var paths = new List<string>();
            try
            {
                foreach (string profileDir in Directory.EnumerateDirectories(profilesRoot).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string cachePath = Path.Combine(profileDir, "cache2");
                    if (Directory.Exists(cachePath))
                        paths.Add(cachePath);
                }
            }
            catch
            {
                return paths;
            }

            return paths;
        }
    }
}
